using AsmResolver.DotNet;
using AsmResolver.DotNet.Code.Cil;
using AsmResolver.PE.DotNet.Cil;

namespace Faultline.Rewriter;

/// <summary>
/// Options controlling optional IL transformations performed by <see cref="AssemblyRewriter"/>.
/// </summary>
public sealed record RewriteOptions
{
    /// <summary>
    /// When <see langword="true"/>, injects <c>Faultline.Sim.Yield()</c> before calls to
    /// <c>Interlocked</c>, <c>Volatile</c>, <c>Monitor</c>, and <c>System.Threading.Lock</c>
    /// (as well as C# <c>volatile</c> field accesses) across all types in the rewritten assembly,
    /// while suppressing synchronous preemption inside active <c>lock</c>/<c>Monitor</c>/<c>Lock</c>
    /// critical sections to prevent single-thread reentrancy artifacts.
    /// </summary>
    public bool InjectPreemptionPoints { get; init; }

    /// <summary>
    /// Optional list of type names or wildcard prefixes (e.g. <c>MyApp.StateMachine</c>,
    /// <c>MyApp.LockFree.*</c>) in which to inject synchronous preemption points.
    /// When non-empty, preemption points are injected only in matching types.
    /// </summary>
    public IReadOnlyCollection<string>? PreemptionTypes { get; init; }

    /// <summary>
    /// When <see langword="true"/>, also rewrites <c>new Random(int)</c> calls to
    /// <c>SimRandomHooks.CreateRandom(int)</c> so libraries that cache seeded <see cref="Random"/>
    /// instances in <c>static</c> or <c>[ThreadStatic]</c> fields reset deterministically on every
    /// simulation run.
    /// </summary>
    public bool RewriteSeededRandom { get; init; }

    /// <summary>
    /// Optional list of type names or wildcard prefixes (e.g. <c>SystemUsageMonitor</c>,
    /// <c>MyVendor.Telemetry.*</c>) to exclude completely from IL rewriting and preemption injection.
    /// Useful for ambient background monitors that block on <c>Thread.Sleep</c> inside <c>Task.Run</c>.
    /// </summary>
    public IReadOnlyCollection<string>? ExcludeTypes { get; init; }

    internal bool HasPreemptionEnabled
        => InjectPreemptionPoints || PreemptionTypes is { Count: > 0 };
}

internal sealed record PreemptionHooks(
    IMethodDefOrRef Yield,
    IMethodDefOrRef EnterSyncLock,
    IMethodDefOrRef ExitSyncLock);

internal static class PreemptionInjector
{
    private const string SimTypeFullName = "Faultline.Sim";
    private const string YieldMethodName = "Yield";
    private const string EnterSyncLockMethodName = "EnterSyncLock";
    private const string ExitSyncLockMethodName = "ExitSyncLock";

    public static PreemptionHooks ResolveHooks(ModuleDefinition faultlineModule, ReferenceImporter importer)
    {
        var simType = faultlineModule.TopLevelTypes.FirstOrDefault(t => t.FullName == SimTypeFullName)
            ?? throw new InvalidOperationException($"Type '{SimTypeFullName}' not found in Faultline assembly.");

        return new PreemptionHooks(
            ResolveVoidParameterlessMethod(simType, YieldMethodName, importer),
            ResolveVoidParameterlessMethod(simType, EnterSyncLockMethodName, importer),
            ResolveVoidParameterlessMethod(simType, ExitSyncLockMethodName, importer));
    }

    public static bool ShouldInjectInType(TypeDefinition type, RewriteOptions options)
    {
        if (!options.HasPreemptionEnabled)
        {
            return false;
        }

        if (options.PreemptionTypes is not { Count: > 0 } filters)
        {
            return options.InjectPreemptionPoints;
        }

        return MatchesAnyFilter(type, filters);
    }

    public static bool MatchesAnyFilter(TypeDefinition type, IReadOnlyCollection<string> filters)
    {
        var fullName = type.FullName;
        var outerFullName = StripNestedSuffix(fullName);
        var simpleName = type.Name?.Value ?? string.Empty;
        var outerSimpleName = ExtractSimpleName(outerFullName);

        var fullNameNoArity = StripGenericArity(fullName);
        var outerFullNameNoArity = StripGenericArity(outerFullName);
        var simpleNameNoArity = StripGenericArity(simpleName);
        var outerSimpleNameNoArity = StripGenericArity(outerSimpleName);

        foreach (var rawFilter in filters)
        {
            if (string.IsNullOrWhiteSpace(rawFilter))
            {
                continue;
            }

            var filter = rawFilter.Trim();
            if (MatchesFilter(filter, fullName, outerFullName, simpleName, outerSimpleName)
                || MatchesFilter(filter, fullNameNoArity, outerFullNameNoArity, simpleNameNoArity, outerSimpleNameNoArity))
            {
                return true;
            }
        }

        return false;
    }

    public static (int InjectedYields, bool Modified) InjectIntoMethodBody(
        CilMethodBody body,
        PreemptionHooks hooks,
        bool injectYields)
    {
        var instructions = body.Instructions;
        if (!HasAnyTargetInstruction(instructions, injectYields))
        {
            return (0, false);
        }

        instructions.ExpandMacros();

        var protectedInstructions = injectYields
            ? FindLockProtectedInstructions(body)
            : null;

        var injectedYields = 0;
        var modified = false;
        for (var i = 0; i < instructions.Count; i++)
        {
            var current = instructions[i];
            var isLockEnter = IsSyncLockEnterCall(current);
            var isLockExit = !isLockEnter && IsSyncLockExitCall(current);

            if (injectYields
                && (protectedInstructions is null || !protectedInstructions.Contains(current))
                && IsYieldCandidate(current))
            {
                SpliceYieldBefore(instructions, ref i, current.OpCode == CilOpCodes.Volatile, hooks.Yield);
                current = instructions[i];
                injectedYields++;
                modified = true;
            }

            if (isLockEnter)
            {
                StripTailcallPrefix(instructions, i);
                instructions.Insert(i + 1, new CilInstruction(CilOpCodes.Call, hooks.EnterSyncLock));
                i++;
                modified = true;
            }
            else if (isLockExit)
            {
                StripTailcallPrefix(instructions, i);
                instructions.Insert(i + 1, new CilInstruction(CilOpCodes.Call, hooks.ExitSyncLock));
                i++;
                modified = true;
                if (injectYields)
                {
                    instructions.Insert(i + 1, new CilInstruction(CilOpCodes.Call, hooks.Yield));
                    i++;
                    injectedYields++;
                }
            }
            else if (injectYields
                && (protectedInstructions is null || !protectedInstructions.Contains(current))
                && IsPostReleaseYieldTarget(current))
            {
                StripTailcallPrefix(instructions, i);
                instructions.Insert(i + 1, new CilInstruction(CilOpCodes.Call, hooks.Yield));
                i++;
                injectedYields++;
                modified = true;
            }
        }

        if (!modified)
        {
            return (0, false);
        }

        instructions.OptimizeMacros();
        instructions.CalculateOffsets();
        body.ComputeMaxStack();
        return (injectedYields, true);
    }

    private static IMethodDefOrRef ResolveVoidParameterlessMethod(
        TypeDefinition simType,
        string methodName,
        ReferenceImporter importer)
    {
        var method = simType.Methods.FirstOrDefault(
            m => m.Name == methodName && m.Signature is { ParameterTypes.Count: 0 } && m.GenericParameters.Count == 0)
            ?? throw new InvalidOperationException($"Method '{SimTypeFullName}.{methodName}()' not found in Faultline assembly.");

        return importer.ImportMethod(method);
    }

    private static bool MatchesFilter(
        string filter,
        string fullName,
        string outerFullName,
        string simpleName,
        string outerSimpleName)
    {
        if (filter.EndsWith('*'))
        {
            var prefix = filter[..^1];
            return fullName.StartsWith(prefix, StringComparison.Ordinal)
                || outerFullName.StartsWith(prefix, StringComparison.Ordinal);
        }

        if (filter.Contains('.'))
        {
            return string.Equals(fullName, filter, StringComparison.Ordinal)
                || string.Equals(outerFullName, filter, StringComparison.Ordinal);
        }

        return string.Equals(simpleName, filter, StringComparison.Ordinal)
            || string.Equals(outerSimpleName, filter, StringComparison.Ordinal);
    }

    private static bool HasAnyTargetInstruction(CilInstructionCollection instructions, bool injectYields)
    {
        for (var i = 0; i < instructions.Count; i++)
        {
            var instr = instructions[i];
            if (IsSyncLockEnterCall(instr) || IsSyncLockExitCall(instr))
            {
                return true;
            }

            if (injectYields && (IsYieldCandidate(instr) || IsPostReleaseYieldTarget(instr)))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsYieldCandidate(CilInstruction instruction)
        => instruction.OpCode == CilOpCodes.Volatile || IsPreemptionTargetCall(instruction);

    private static void SpliceYieldBefore(
        CilInstructionCollection instructions,
        ref int index,
        bool isVolatilePrefix,
        IMethodDefOrRef yieldMethodRef)
    {
        // Avoid splitting a CIL prefix (e.g., constrained., tail.) from its call instruction.
        var spliceIndex = index;
        if (!isVolatilePrefix)
        {
            while (spliceIndex > 0 && IsPrefixOpCode(instructions[spliceIndex - 1].OpCode))
            {
                spliceIndex--;
            }
        }

        // Mutate in-place so existing branch targets and exception handler boundaries land on Sim.Yield().
        var original = instructions[spliceIndex];
        var moved = new CilInstruction(original.OpCode, original.Operand);
        original.OpCode = CilOpCodes.Call;
        original.Operand = yieldMethodRef;
        instructions.Insert(spliceIndex + 1, moved);
        index++;
    }

    private static HashSet<CilInstruction>? FindLockProtectedInstructions(CilMethodBody body)
    {
        if (body.ExceptionHandlers.Count == 0)
        {
            return null;
        }

        var instructions = body.Instructions;
        instructions.CalculateOffsets();

        var indexByOffset = new Dictionary<int, int>(instructions.Count);
        for (var i = 0; i < instructions.Count; i++)
        {
            indexByOffset[instructions[i].Offset] = i;
        }

        HashSet<CilInstruction>? protectedSet = null;
        foreach (var handler in body.ExceptionHandlers)
        {
            if (handler.HandlerType != CilExceptionHandlerType.Finally)
            {
                continue;
            }

            var handlerStart = ResolveLabelIndex(handler.HandlerStart, indexByOffset, instructions.Count);
            var handlerEnd = ResolveLabelIndex(handler.HandlerEnd, indexByOffset, instructions.Count);
            if (!RangeContainsSyncLockExit(instructions, handlerStart, handlerEnd))
            {
                continue;
            }

            protectedSet ??= new HashSet<CilInstruction>(ReferenceEqualityComparer.Instance);
            AddInstructionRange(protectedSet, instructions, handlerStart, handlerEnd);

            var tryStart = ResolveLabelIndex(handler.TryStart, indexByOffset, instructions.Count);
            var tryEnd = ResolveLabelIndex(handler.TryEnd, indexByOffset, instructions.Count);

            // For `lock (object)`, Roslyn emits `Monitor.Enter(obj, ref lockTaken)` at the start of `.try`.
            // Keep `Sim.Yield()` before that Enter call so tasks still interleave at lock acquisition,
            // and protect everything after it inside the try body.
            // For `lock (System.Threading.Lock)`, `Lock.EnterScope()` sits before `.try`, so the entire
            // try body is already inside the critical section.
            var protectedStart = FindFirstSyncLockEnterIndex(instructions, tryStart, tryEnd) is { } enterIdx
                ? enterIdx + 1
                : tryStart;
            AddInstructionRange(protectedSet, instructions, protectedStart, tryEnd);
        }

        return protectedSet;
    }

    private static int ResolveLabelIndex(
        ICilLabel? label,
        Dictionary<int, int> indexByOffset,
        int defaultEnd)
    {
        if (label is not null && indexByOffset.TryGetValue(label.Offset, out var index))
        {
            return index;
        }

        return defaultEnd;
    }

    private static bool RangeContainsSyncLockExit(CilInstructionCollection instructions, int start, int end)
    {
        for (var i = start; i < end && i < instructions.Count; i++)
        {
            if (IsSyncLockExitCall(instructions[i]))
            {
                return true;
            }
        }

        return false;
    }

    private static int? FindFirstSyncLockEnterIndex(CilInstructionCollection instructions, int start, int end)
    {
        for (var i = start; i < end && i < instructions.Count; i++)
        {
            if (IsSyncLockEnterCall(instructions[i]))
            {
                return i;
            }
        }

        return null;
    }

    private static void AddInstructionRange(
        HashSet<CilInstruction> set,
        CilInstructionCollection instructions,
        int start,
        int end)
    {
        for (var i = start; i < end && i < instructions.Count; i++)
        {
            set.Add(instructions[i]);
        }
    }

    private static bool IsPreemptionTargetCall(CilInstruction instruction)
    {
        if (!TryGetCalledMethod(instruction, out var declaringType, out var methodName))
        {
            return false;
        }

        var genericIdx = declaringType.IndexOf('<');
        var rawDeclaringType = genericIdx >= 0 ? declaringType[..genericIdx] : declaringType;

        return rawDeclaringType switch
        {
            "System.Threading.Interlocked" => true,
            "System.Threading.Volatile" => true,
            "System.Threading.Monitor" => methodName is "Enter" or "TryEnter" or "Wait" or "Pulse" or "PulseAll",
            "System.Threading.Lock" => methodName is "Enter" or "TryEnter" or "EnterScope",
            "System.Threading.ReaderWriterLockSlim" => methodName is "EnterReadLock" or "TryEnterReadLock" or "EnterWriteLock" or "TryEnterWriteLock" or "EnterUpgradeableReadLock" or "TryEnterUpgradeableReadLock",
            "System.Collections.Concurrent.ConcurrentDictionary`2" => methodName is "TryGetValue" or "TryAdd" or "TryRemove" or "TryUpdate" or "GetOrAdd" or "AddOrUpdate" or "get_Item" or "set_Item" or "ContainsKey" or "Clear",
            "System.Collections.Concurrent.ConcurrentQueue`1" => methodName is "Enqueue" or "TryDequeue" or "TryPeek" or "Clear",
            "System.Collections.Concurrent.ConcurrentStack`1" => methodName is "Push" or "PushRange" or "TryPop" or "TryPopRange" or "TryPeek" or "Clear",
            "System.Collections.Concurrent.ConcurrentBag`1" => methodName is "Add" or "TryTake" or "TryPeek" or "Clear",
            _ => false,
        };
    }

    private static bool IsSyncLockEnterCall(CilInstruction instruction)
    {
        if (!TryGetCalledMethod(instruction, out var declaringType, out var methodName))
        {
            return false;
        }

        return declaringType switch
        {
            "System.Threading.Monitor" => methodName == "Enter",
            "System.Threading.Lock" => methodName is "Enter" or "EnterScope",
            "System.Threading.ReaderWriterLockSlim" => methodName is "EnterReadLock" or "EnterWriteLock" or "EnterUpgradeableReadLock",
            _ => false,
        };
    }

    private static bool IsSyncLockExitCall(CilInstruction instruction)
    {
        if (!TryGetCalledMethod(instruction, out var declaringType, out var methodName))
        {
            return false;
        }

        return declaringType switch
        {
            "System.Threading.Monitor" => methodName == "Exit",
            "System.Threading.Lock" => methodName == "Exit",
            "System.Threading.Lock+Scope" or "System.Threading.Lock/Scope" => methodName == "Dispose",
            "System.Threading.ReaderWriterLockSlim" => methodName is "ExitReadLock" or "ExitWriteLock" or "ExitUpgradeableReadLock",
            _ => false,
        };
    }

    private static bool IsPostReleaseYieldTarget(CilInstruction instruction)
    {
        if (!TryGetCalledMethod(instruction, out var declaringType, out var methodName))
        {
            return false;
        }

        return (methodName == "Release" && declaringType is "System.Threading.SemaphoreSlim" or "Faultline.Interception.SimTimeHooks")
            || declaringType == "System.Threading.Interlocked";
    }

    private static bool TryGetCalledMethod(CilInstruction instruction, out string declaringType, out string methodName)
    {
        if (instruction.OpCode != CilOpCodes.Call && instruction.OpCode != CilOpCodes.Callvirt)
        {
            declaringType = string.Empty;
            methodName = string.Empty;
            return false;
        }

        var methodRef = instruction.Operand switch
        {
            MethodSpecification { Method: { } genericBase } => genericBase,
            IMethodDefOrRef direct => direct,
            _ => null,
        };

        if (methodRef?.DeclaringType is null || methodRef.Name is null)
        {
            declaringType = string.Empty;
            methodName = string.Empty;
            return false;
        }

        declaringType = methodRef.DeclaringType.FullName;
        methodName = methodRef.Name.Value;
        return true;
    }

    private static void StripTailcallPrefix(CilInstructionCollection instructions, int callIndex)
    {
        for (var p = callIndex - 1; p >= 0 && IsPrefixOpCode(instructions[p].OpCode); p--)
        {
            if (instructions[p].OpCode == CilOpCodes.Tailcall)
            {
                instructions[p].OpCode = CilOpCodes.Nop;
            }
        }
    }

    private static bool IsPrefixOpCode(CilOpCode opCode)
        => opCode == CilOpCodes.Constrained || opCode == CilOpCodes.Tailcall
            || opCode == CilOpCodes.Readonly || opCode == CilOpCodes.Unaligned || opCode == CilOpCodes.Volatile;

    private static string StripNestedSuffix(string fullName)
        => fullName.IndexOf('+') is var plus && plus >= 0 ? fullName[..plus] : fullName;

    private static string ExtractSimpleName(string fullName)
        => fullName.LastIndexOf('.') is var dot && dot >= 0 ? fullName[(dot + 1)..] : fullName;

    private static string StripGenericArity(string name)
        => name.IndexOf('`') is var tick && tick >= 0 ? name[..tick] : name;
}
