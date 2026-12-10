using System.Collections.Immutable;
using AsmResolver.DotNet;
using AsmResolver.DotNet.Code.Cil;
using AsmResolver.DotNet.Signatures;
using AsmResolver.PE.DotNet.Cil;

namespace Faultline.Rewriter;

public sealed record RewriteResult(
    string AssemblyPath,
    bool Skipped,
    int RewrittenCallCount,
    string? SkipReason = null,
    int InjectedPreemptionCount = 0);

/// <summary>
/// Rewrites compiled .NET assemblies using AsmResolver to redirect non-deterministic BCL calls
/// (time, randomness, task scheduling) into Faultline's deterministic simulation hooks.
/// </summary>
public sealed class AssemblyRewriter
{
    private const string RewrittenAttributeFullName = "Faultline.Interception.FaultlineRewrittenAttribute";

    private static readonly ImmutableArray<string> DefaultExcludedPrefixes =
    [
        "System.",
        "Microsoft.",
        "Faultline",
        "AsmResolver",
        "xunit",
        "testhost",
        "mscorlib",
        "netstandard",
    ];

    private readonly IReadOnlyList<RewriteRule> _rules;

    public AssemblyRewriter(IReadOnlyList<RewriteRule>? rules = null)
    {
        _rules = rules ?? DefaultRewriteRules.All;
    }

    public RewriteResult RewriteFile(string assemblyPath, string faultlineAssemblyPath, RewriteOptions? options = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(assemblyPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(faultlineAssemblyPath);

        if (!File.Exists(assemblyPath))
        {
            throw new FileNotFoundException("Target assembly not found.", assemblyPath);
        }

        if (!File.Exists(faultlineAssemblyPath))
        {
            throw new FileNotFoundException("Faultline runtime assembly not found.", faultlineAssemblyPath);
        }

        var module = ModuleDefinition.FromFile(assemblyPath);
        if (IsAlreadyRewritten(module))
        {
            return new RewriteResult(assemblyPath, Skipped: true, RewrittenCallCount: 0, SkipReason: "Already rewritten");
        }

        var faultlineModule = ModuleDefinition.FromFile(faultlineAssemblyPath);
        var importer = module.DefaultImporter;
        var resolvedRules = ResolveRuleTargets(faultlineModule, importer, options);
        var tcsOptionsSanitizer = TaskCompletionSourceSubclassSanitizer.ResolveSanitizer(faultlineModule, importer);
        var preemptionHooks = options is { HasPreemptionEnabled: true }
            ? PreemptionInjector.ResolveHooks(faultlineModule, importer)
            : null;

        var rewriteCount = 0;
        var preemptionCount = 0;
        var modified = false;
        foreach (var type in module.GetAllTypes())
        {
            if (options is { ExcludeTypes.Count: > 0 } && PreemptionInjector.MatchesAnyFilter(type, options.ExcludeTypes))
            {
                continue;
            }

            var injectPreemptions = preemptionHooks is not null && options is not null && PreemptionInjector.ShouldInjectInType(type, options);
            foreach (var method in type.Methods)
            {
                if (method.CilMethodBody is not { } body)
                {
                    continue;
                }

                var methodRewrites = RewriteMethodBody(body, resolvedRules)
                    + TaskCompletionSourceSubclassSanitizer.SanitizeMethodBody(body, tcsOptionsSanitizer);
                rewriteCount += methodRewrites;
                if (methodRewrites > 0)
                {
                    modified = true;
                }

                if (preemptionHooks is not null)
                {
                    var (methodPreemptions, methodModified) = PreemptionInjector.InjectIntoMethodBody(body, preemptionHooks, injectPreemptions);
                    preemptionCount += methodPreemptions;
                    if (methodModified)
                    {
                        modified = true;
                    }
                }
            }
        }

        if (!modified)
        {
            return new RewriteResult(assemblyPath, Skipped: false, RewrittenCallCount: 0);
        }

        AddRewrittenMarkerAttribute(module, faultlineModule, importer);

        var tempPath = assemblyPath + ".faultline.tmp";
        module.Write(tempPath);
        File.Move(tempPath, assemblyPath, overwrite: true);

        return new RewriteResult(assemblyPath, Skipped: false, RewrittenCallCount: rewriteCount, InjectedPreemptionCount: preemptionCount);
    }

    public IReadOnlyList<RewriteResult> RewriteDirectory(
        string directoryPath,
        string faultlineAssemblyPath,
        IReadOnlyCollection<string>? includeAssemblies = null,
        RewriteOptions? options = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directoryPath);
        var results = new List<RewriteResult>();

        var includeSet = includeAssemblies is { Count: > 0 }
            ? new HashSet<string>(includeAssemblies, StringComparer.OrdinalIgnoreCase)
            : null;

        foreach (var dllPath in Directory.EnumerateFiles(directoryPath, "*.dll", SearchOption.TopDirectoryOnly))
        {
            var fileName = Path.GetFileName(dllPath);
            var assemblyName = Path.GetFileNameWithoutExtension(dllPath);

            if (includeSet is not null)
            {
                if (!includeSet.Contains(fileName) && !includeSet.Contains(assemblyName))
                {
                    continue;
                }
            }
            else if (IsExcludedByDefault(assemblyName))
            {
                continue;
            }

            results.Add(RewriteFile(dllPath, faultlineAssemblyPath, options));
        }

        return results;
    }

    private static bool IsExcludedByDefault(string assemblyName)
    {
        foreach (var prefix in DefaultExcludedPrefixes)
        {
            if (assemblyName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsAlreadyRewritten(ModuleDefinition module)
    {
        if (module.Assembly is null)
        {
            return false;
        }

        return module.Assembly.CustomAttributes.Any(
            attr => attr.Constructor?.DeclaringType?.FullName == RewrittenAttributeFullName);
    }

    private static void AddRewrittenMarkerAttribute(
        ModuleDefinition targetModule,
        ModuleDefinition faultlineModule,
        ReferenceImporter importer)
    {
        if (targetModule.Assembly is null)
        {
            return;
        }

        var attrType = faultlineModule.TopLevelTypes.FirstOrDefault(t => t.FullName == RewrittenAttributeFullName)
            ?? throw new InvalidOperationException($"Could not find {RewrittenAttributeFullName} in Faultline assembly.");

        var ctor = attrType.Methods.First(m => m.IsConstructor && m.Parameters.Count == 0);
        var importedCtor = (ICustomAttributeType)importer.ImportMethod(ctor);
        targetModule.Assembly.CustomAttributes.Add(new CustomAttribute(importedCtor, new CustomAttributeSignature()));
    }

    private Dictionary<RuleKey, ResolvedTarget> ResolveRuleTargets(
        ModuleDefinition faultlineModule,
        ReferenceImporter importer,
        RewriteOptions? options)
    {
        var map = new Dictionary<RuleKey, ResolvedTarget>();
        IEnumerable<RewriteRule> activeRules = options is { RewriteSeededRandom: true }
            ? _rules.Append(DefaultRewriteRules.SeededRandomRule)
            : _rules;

        foreach (var rule in activeRules)
        {
            var targetType = faultlineModule.TopLevelTypes.FirstOrDefault(t => t.FullName == rule.TargetType)
                ?? throw new InvalidOperationException($"Target hook type '{rule.TargetType}' not found in Faultline assembly.");

            ImmutableArray<string> expectedTargetParams = rule.IsInstanceMethod
                ? [FormatReceiverType(rule), .. FormatTargetParams(rule)]
                : rule.SourceParameterTypes;

            var targetMethod = FindMatchingMethod(targetType, rule.TargetMethod, expectedTargetParams, rule.GenericParameterCount)
                ?? throw new InvalidOperationException(
                    $"Target hook method '{rule.TargetType}.{rule.TargetMethod}({string.Join(", ", expectedTargetParams)})' not found in Faultline assembly.");

            var key = new RuleKey(
                rule.SourceType,
                rule.SourceMethod,
                string.Join("|", rule.SourceParameterTypes),
                rule.GenericParameterCount,
                rule.IsConstructor);

            map[key] = new ResolvedTarget(importer.ImportMethod(targetMethod), rule.CallvirtOnly);
        }

        return map;
    }

    private static MethodDefinition? FindMatchingMethod(
        TypeDefinition type,
        string methodName,
        ImmutableArray<string> expectedParamTypes,
        int genericParamCount)
    {
        foreach (var method in type.Methods)
        {
            if (method.Name != methodName || method.Signature is null)
            {
                continue;
            }

            if (method.GenericParameters.Count != genericParamCount)
            {
                continue;
            }

            if (method.Signature.ParameterTypes.Count != expectedParamTypes.Length)
            {
                continue;
            }

            var match = true;
            for (var i = 0; i < expectedParamTypes.Length; i++)
            {
                if (DefaultRewriteRules.FormatTypeSignature(method.Signature.ParameterTypes[i]) != expectedParamTypes[i])
                {
                    match = false;
                    break;
                }
            }

            if (match)
            {
                return method;
            }
        }

        return null;
    }

    private static int RewriteMethodBody(CilMethodBody body, Dictionary<RuleKey, ResolvedTarget> rules)
    {
        var count = 0;

        foreach (var instruction in body.Instructions)
        {
            if (TryRewriteInstruction(instruction, rules))
            {
                count++;
            }
        }

        return count;
    }

    private static bool TryRewriteInstruction(CilInstruction instruction, Dictionary<RuleKey, ResolvedTarget> rules)
    {
        var isNewObj = instruction.OpCode == CilOpCodes.Newobj;
        var isCall = instruction.OpCode == CilOpCodes.Call || instruction.OpCode == CilOpCodes.Callvirt;
        if (!isCall && !isNewObj)
        {
            return false;
        }

        if (instruction.Operand is MethodSpecification { Method: { } genericBase } methodSpec)
        {
            if (genericBase.DeclaringType is TypeSpecification { Signature: GenericInstanceTypeSignature genericSpecDecl }
                && TryBuildGenericDeclaringKey(genericBase, genericSpecDecl, methodSpec.Signature?.TypeArguments.Count ?? 0, isConstructor: false, out var combinedKey)
                && rules.TryGetValue(combinedKey, out var combinedTarget)
                && IsOpCodeAllowed(instruction.OpCode, combinedTarget.CallvirtOnly))
            {
                RewriteToCall(instruction);
                var combinedArgs = genericSpecDecl.TypeArguments
                    .Concat(methodSpec.Signature?.TypeArguments ?? [])
                    .ToArray();
                instruction.Operand = new MethodSpecification(
                    combinedTarget.Method,
                    new GenericInstanceMethodSignature(combinedArgs));
                return true;
            }

            if (!TryMatch(genericBase, isConstructor: false, instruction.OpCode, rules, out var replacement))
            {
                return false;
            }

            RewriteToCall(instruction);
            instruction.Operand = new MethodSpecification(replacement, methodSpec.Signature);
            return true;
        }

        if (instruction.Operand is not IMethodDefOrRef methodRef)
        {
            return false;
        }

        if (methodRef.DeclaringType is TypeSpecification { Signature: GenericInstanceTypeSignature genericDecl }
            && TryBuildGenericDeclaringKey(methodRef, genericDecl, methodGenericArity: 0, isConstructor: isNewObj, out var genericKey)
            && rules.TryGetValue(genericKey, out var genericTarget)
            && IsOpCodeAllowed(instruction.OpCode, genericTarget.CallvirtOnly))
        {
            RewriteToCall(instruction);
            instruction.Operand = new MethodSpecification(
                genericTarget.Method,
                new GenericInstanceMethodSignature(genericDecl.TypeArguments));
            return true;
        }

        if (TryMatch(methodRef, isNewObj, instruction.OpCode, rules, out var directReplacement))
        {
            RewriteToCall(instruction);
            instruction.Operand = directReplacement;
            return true;
        }

        return false;
    }

    private static bool TryMatch(
        IMethodDefOrRef methodRef,
        bool isConstructor,
        CilOpCode opCode,
        Dictionary<RuleKey, ResolvedTarget> rules,
        out IMethodDefOrRef replacement)
    {
        if (TryBuildKey(methodRef, isConstructor, out var key)
            && rules.TryGetValue(key, out var target)
            && IsOpCodeAllowed(opCode, target.CallvirtOnly))
        {
            replacement = target.Method;
            return true;
        }

        replacement = methodRef;
        return false;
    }

    private static bool IsOpCodeAllowed(CilOpCode opCode, bool callvirtOnly)
        => !callvirtOnly || opCode == CilOpCodes.Callvirt;

    private static void RewriteToCall(CilInstruction instruction)
    {
        if (instruction.OpCode == CilOpCodes.Newobj || instruction.OpCode == CilOpCodes.Callvirt)
        {
            instruction.OpCode = CilOpCodes.Call;
        }
    }

    private static string FormatReceiverType(RewriteRule rule)
    {
        var declCount = rule.DeclaringGenericParameterCount > 0
            ? rule.DeclaringGenericParameterCount
            : rule.GenericParameterCount;
        var baseType = rule.IsGenericDeclaringType
            ? $"{rule.SourceType}<{string.Join(",", Enumerable.Range(0, declCount).Select(i => $"!!{i}"))}>"
            : rule.SourceType;

        return rule.IsValueTypeReceiver ? $"{baseType}&" : baseType;
    }

    private static IEnumerable<string> FormatTargetParams(RewriteRule rule)
    {
        if (!rule.IsGenericDeclaringType)
        {
            return rule.SourceParameterTypes;
        }

        var declCount = rule.DeclaringGenericParameterCount > 0
            ? rule.DeclaringGenericParameterCount
            : rule.GenericParameterCount;
        return rule.SourceParameterTypes.Select(p => MapGenericParamsForStaticHook(p, declCount));
    }

    private static string MapGenericParamsForStaticHook(string typeSig, int declaringGenericCount)
    {
        if (!typeSig.Contains('!', StringComparison.Ordinal))
        {
            return typeSig;
        }

        var sb = new System.Text.StringBuilder(typeSig.Length + 4);
        var i = 0;
        while (i < typeSig.Length)
        {
            if (typeSig[i] == '!')
            {
                var isMethodParam = i + 1 < typeSig.Length && typeSig[i + 1] == '!';
                i += isMethodParam ? 2 : 1;
                var start = i;
                while (i < typeSig.Length && char.IsAsciiDigit(typeSig[i]))
                {
                    i++;
                }

                var index = int.Parse(typeSig.AsSpan(start, i - start), System.Globalization.CultureInfo.InvariantCulture);
                sb.Append("!!");
                sb.Append(isMethodParam ? index + declaringGenericCount : index);
            }
            else
            {
                sb.Append(typeSig[i]);
                i++;
            }
        }

        return sb.ToString();
    }

    private static bool TryBuildGenericDeclaringKey(
        IMethodDefOrRef methodRef,
        GenericInstanceTypeSignature genericDecl,
        int methodGenericArity,
        bool isConstructor,
        out RuleKey key)
    {
        if (methodRef.Name is null || methodRef.Signature is null || genericDecl.GenericType is null)
        {
            key = default;
            return false;
        }

        var paramKey = string.Join("|", methodRef.Signature.ParameterTypes.Select(DefaultRewriteRules.FormatTypeSignature));
        key = new RuleKey(
            genericDecl.GenericType.FullName,
            methodRef.Name.Value,
            paramKey,
            genericDecl.TypeArguments.Count + methodGenericArity,
            IsConstructor: isConstructor);
        return true;
    }

    private static bool TryBuildKey(IMethodDefOrRef methodRef, bool isConstructor, out RuleKey key)
    {
        if (methodRef.DeclaringType is null || methodRef.Name is null || methodRef.Signature is null)
        {
            key = default;
            return false;
        }

        var paramKey = string.Join("|", methodRef.Signature.ParameterTypes.Select(DefaultRewriteRules.FormatTypeSignature));
        key = new RuleKey(
            methodRef.DeclaringType.FullName,
            methodRef.Name.Value,
            paramKey,
            methodRef.Signature.GenericParameterCount,
            isConstructor);
        return true;
    }

    private readonly record struct ResolvedTarget(IMethodDefOrRef Method, bool CallvirtOnly);

    private readonly record struct RuleKey(
        string DeclaringType,
        string MethodName,
        string ParamKey,
        int GenericParameterCount,
        bool IsConstructor);
}
