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
    /// across all types in the rewritten assembly.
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

    internal bool HasPreemptionEnabled
        => InjectPreemptionPoints || PreemptionTypes is { Count: > 0 };
}

internal static class PreemptionInjector
{
    private const string SimTypeFullName = "Faultline.Sim";
    private const string YieldMethodName = "Yield";

    public static IMethodDefOrRef ResolveYieldMethod(ModuleDefinition faultlineModule, ReferenceImporter importer)
    {
        var simType = faultlineModule.TopLevelTypes.FirstOrDefault(t => t.FullName == SimTypeFullName)
            ?? throw new InvalidOperationException($"Type '{SimTypeFullName}' not found in Faultline assembly.");

        var yieldMethod = simType.Methods.FirstOrDefault(
            m => m.Name == YieldMethodName && m.Signature is { ParameterTypes.Count: 0 } && m.GenericParameters.Count == 0)
            ?? throw new InvalidOperationException($"Method '{SimTypeFullName}.{YieldMethodName}()' not found in Faultline assembly.");

        return importer.ImportMethod(yieldMethod);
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

        var fullName = type.FullName;
        var outerFullName = StripNestedSuffix(fullName);
        var simpleName = type.Name?.Value ?? string.Empty;
        var outerSimpleName = ExtractSimpleName(outerFullName);

        foreach (var rawFilter in filters)
        {
            if (string.IsNullOrWhiteSpace(rawFilter))
            {
                continue;
            }

            var filter = rawFilter.Trim();
            if (filter.EndsWith('*'))
            {
                var prefix = filter[..^1];
                if (fullName.StartsWith(prefix, StringComparison.Ordinal)
                    || outerFullName.StartsWith(prefix, StringComparison.Ordinal))
                {
                    return true;
                }
            }
            else if (filter.Contains('.'))
            {
                if (string.Equals(fullName, filter, StringComparison.Ordinal)
                    || string.Equals(outerFullName, filter, StringComparison.Ordinal))
                {
                    return true;
                }
            }
            else if (string.Equals(simpleName, filter, StringComparison.Ordinal)
                || string.Equals(outerSimpleName, filter, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    public static int InjectIntoMethodBody(CilMethodBody body, IMethodDefOrRef yieldMethodRef)
    {
        var instructions = body.Instructions;
        var matchCount = 0;

        for (var i = 0; i < instructions.Count; i++)
        {
            if (instructions[i].OpCode == CilOpCodes.Volatile || IsPreemptionTargetCall(instructions[i]))
            {
                matchCount++;
            }
        }

        if (matchCount == 0)
        {
            return 0;
        }

        instructions.ExpandMacros();

        var injected = 0;
        for (var i = 0; i < instructions.Count; i++)
        {
            // Inject before C# volatile field accesses (volatile. ldfld / stfld / ldsfld / stsfld)
            // as well as Interlocked, Volatile.*, Monitor.*, and System.Threading.Lock.* calls.
            var isVolatilePrefix = instructions[i].OpCode == CilOpCodes.Volatile;
            if (!isVolatilePrefix && !IsPreemptionTargetCall(instructions[i]))
            {
                continue;
            }

            // Avoid splitting a CIL prefix (e.g., constrained., tail.) from its call instruction.
            var spliceIndex = i;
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

            injected++;
            i++;
        }

        instructions.OptimizeMacros();
        instructions.CalculateOffsets();
        body.ComputeMaxStack();
        return injected;
    }

    private static bool IsPreemptionTargetCall(CilInstruction instruction)
    {
        if (instruction.OpCode != CilOpCodes.Call && instruction.OpCode != CilOpCodes.Callvirt)
        {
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
            return false;
        }

        var declaringType = methodRef.DeclaringType.FullName;
        var methodName = methodRef.Name.Value;

        return declaringType switch
        {
            "System.Threading.Interlocked" => true,
            "System.Threading.Volatile" => true,
            "System.Threading.Monitor" => methodName is "Enter" or "TryEnter" or "Wait" or "Pulse" or "PulseAll",
            "System.Threading.Lock" => methodName is "Enter" or "TryEnter" or "EnterScope",
            _ => false,
        };
    }

    private static bool IsPrefixOpCode(CilOpCode opCode)
        => opCode == CilOpCodes.Constrained
            || opCode == CilOpCodes.Tailcall
            || opCode == CilOpCodes.Readonly
            || opCode == CilOpCodes.Unaligned
            || opCode == CilOpCodes.Volatile;

    private static string StripNestedSuffix(string fullName)
    {
        var plus = fullName.IndexOf('+');
        return plus >= 0 ? fullName[..plus] : fullName;
    }

    private static string ExtractSimpleName(string fullName)
    {
        var dot = fullName.LastIndexOf('.');
        return dot >= 0 ? fullName[(dot + 1)..] : fullName;
    }
}
