using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using AsmResolver.DotNet;
using AsmResolver.DotNet.Signatures;
using Faultline.Rewriter;

namespace Faultline.Tests;

/// <summary>
/// Mechanically verifies every rule in <see cref="DefaultRewriteRules.All"/> against real .NET BCL
/// metadata and <c>Faultline.dll</c> to guarantee zero signature typos, zero incompatible return types,
/// and complete overload coverage on critical async/time primitives across both net10.0 and net11.0.
/// </summary>
public sealed class RewriteRuleVerificationTests
{
    [Fact]
    public void AllDefaultRewriteRules_MatchRealBclMethodsAndCompatibleFaultlineTargets()
    {
        var faultlineModule = ModuleDefinition.FromFile(typeof(SimWorld).Assembly.Location);
        var bclTypes = LoadBclTypeDefinitions();

        var seenKeys = new HashSet<string>(StringComparer.Ordinal);
        var failures = new List<string>();

        foreach (var rule in DefaultRewriteRules.All.Append(DefaultRewriteRules.SeededRandomRule))
        {
            var key = $"{rule.SourceType}.{rule.SourceMethod}({string.Join(", ", rule.SourceParameterTypes)})[g={rule.GenericParameterCount},ctor={rule.IsConstructor}]";
            if (!seenKeys.Add(key))
            {
                failures.Add($"Duplicate rewrite rule: {key}");
                continue;
            }

            // 1. Verify source BCL type & exact overload exist.
            if (!bclTypes.TryGetValue(rule.SourceType, out var sourceType))
            {
                failures.Add($"Source BCL type not found: '{rule.SourceType}' (for {key})");
                continue;
            }

            var expectedMethodGenericCount = rule.IsGenericDeclaringType
                ? rule.GenericParameterCount - (rule.DeclaringGenericParameterCount > 0 ? rule.DeclaringGenericParameterCount : rule.GenericParameterCount)
                : rule.GenericParameterCount;

            var sourceMethod = FindBclMethod(sourceType, rule.SourceMethod, rule.SourceParameterTypes, expectedMethodGenericCount, rule.IsConstructor);
            if (sourceMethod is null)
            {
                failures.Add($"Source BCL overload not found: {key}");
                continue;
            }

            if (rule.IsInstanceMethod != (!rule.IsConstructor && !sourceMethod.IsStatic))
            {
                failures.Add($"Instance/static mismatch for {key}: rule.IsInstanceMethod={rule.IsInstanceMethod}, bcl.IsStatic={sourceMethod.IsStatic}");
            }

            // 2. Verify target Faultline hook exists, is public static, and matches parameters + return type.
            var targetType = faultlineModule.TopLevelTypes.FirstOrDefault(t => t.FullName == rule.TargetType);
            if (targetType is null)
            {
                failures.Add($"Target Faultline type not found: '{rule.TargetType}' (for {key})");
                continue;
            }

            var expectedTargetParams = BuildExpectedTargetParams(rule);
            var targetMethod = FindTargetMethod(targetType, rule.TargetMethod, expectedTargetParams, rule.GenericParameterCount);
            if (targetMethod is null)
            {
                failures.Add($"Target hook not found: {rule.TargetType}.{rule.TargetMethod}({string.Join(", ", expectedTargetParams)})[g={rule.GenericParameterCount}] for {key}");
                continue;
            }

            if (!targetMethod.IsPublic || !targetMethod.IsStatic)
            {
                failures.Add($"Target hook must be public static: {rule.TargetType}.{rule.TargetMethod} for {key}");
            }

            var expectedReturn = rule.IsConstructor
                ? FormatExpectedCtorReturnType(rule)
                : FormatExpectedReturnType(sourceMethod.Signature!.ReturnType, rule);

            var actualReturn = DefaultRewriteRules.FormatTypeSignature(targetMethod.Signature!.ReturnType);
            if (!string.Equals(expectedReturn, actualReturn, StringComparison.Ordinal))
            {
                failures.Add($"Return type mismatch for {key}: BCL returns '{expectedReturn}', hook returns '{actualReturn}'");
            }
        }

        Assert.True(failures.Count == 0, "Rewrite rule verification failed:\n" + string.Join("\n", failures));
    }

    [Fact]
    public void CriticalAsyncAndTimeBclMethods_HaveCompletePublicOverloadCoverage()
    {
        var bclTypes = LoadBclTypeDefinitions();
        var ruleSet = DefaultRewriteRules.All
            .Select(r => BuildCoverageKey(r.SourceType, r.SourceMethod, r.SourceParameterTypes, r.IsConstructor))
            .ToHashSet(StringComparer.Ordinal);

        (string TypeName, string MethodName)[] requiredComplete =
        [
            ("System.Threading.Tasks.Task", "Delay"),
            ("System.Threading.Tasks.Task", "WaitAsync"),
            ("System.Threading.Tasks.Task`1", "WaitAsync"),
            ("System.Threading.Tasks.Task", "WhenEach"),
            ("System.Threading.SemaphoreSlim", "WaitAsync"),
            ("System.Threading.SemaphoreSlim", "Release"),
            ("System.Threading.CancellationTokenSource", "CancelAfter"),
            ("System.Threading.CancellationTokenSource", "CancelAsync"),
            ("System.Threading.Channels.ChannelReader`1", "ReadAllAsync"),
            ("System.Threading.Tasks.TaskAsyncEnumerableExtensions", "ConfigureAwait"),
        ];

        var missing = new List<string>();
        foreach (var (typeName, methodName) in requiredComplete)
        {
            Assert.True(bclTypes.TryGetValue(typeName, out var typeDef), $"BCL type '{typeName}' not found.");
            foreach (var method in typeDef.Methods.Where(m => m.IsPublic && m.Name == methodName && m.Signature is not null))
            {
                var paramTypes = method.Signature!.ParameterTypes
                    .Select(DefaultRewriteRules.FormatTypeSignature)
                    .ToImmutableArray();
                var key = BuildCoverageKey(typeName, methodName, paramTypes, isConstructor: false);
                if (!ruleSet.Contains(key))
                {
                    missing.Add($"{typeName}.{methodName}({string.Join(", ", paramTypes)})");
                }
            }
        }

        Assert.True(missing.Count == 0, "Uncovered public BCL overloads detected:\n" + string.Join("\n", missing));
    }

    private static string BuildCoverageKey(string typeName, string methodName, ImmutableArray<string> paramTypes, bool isConstructor)
        => $"{typeName}|{methodName}|{string.Join("|", paramTypes)}|{isConstructor}";

    private static Dictionary<string, TypeDefinition> LoadBclTypeDefinitions()
    {
        var tpa = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries);

        var types = new Dictionary<string, TypeDefinition>(StringComparer.Ordinal);
        foreach (var path in tpa)
        {
            var fileName = Path.GetFileName(path);
            if (!fileName.StartsWith("System.", StringComparison.OrdinalIgnoreCase)
                && !fileName.Equals("mscorlib.dll", StringComparison.OrdinalIgnoreCase)
                && !fileName.Equals("netstandard.dll", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            ModuleDefinition module;
            try
            {
                module = ModuleDefinition.FromFile(path);
            }
            catch (BadImageFormatException)
            {
                continue;
            }

            foreach (var type in module.GetAllTypes())
            {
                if (!type.IsPublic && !type.IsNestedPublic)
                {
                    continue;
                }

                types.TryAdd(type.FullName, type);
            }
        }

        return types;
    }

    private static MethodDefinition? FindBclMethod(
        TypeDefinition type,
        string methodName,
        ImmutableArray<string> expectedParams,
        int methodGenericCount,
        bool isConstructor)
    {
        foreach (var method in type.Methods)
        {
            if (method.IsConstructor != isConstructor || method.Name != methodName || method.Signature is null)
            {
                continue;
            }

            if (method.GenericParameters.Count != methodGenericCount)
            {
                continue;
            }

            if (method.Signature.ParameterTypes.Count != expectedParams.Length)
            {
                continue;
            }

            var match = true;
            for (var i = 0; i < expectedParams.Length; i++)
            {
                if (DefaultRewriteRules.FormatTypeSignature(method.Signature.ParameterTypes[i]) != expectedParams[i])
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

    private static MethodDefinition? FindTargetMethod(
        TypeDefinition type,
        string methodName,
        ImmutableArray<string> expectedParams,
        int genericCount)
    {
        foreach (var method in type.Methods)
        {
            if (method.Name != methodName || method.Signature is null)
            {
                continue;
            }

            if (method.GenericParameters.Count != genericCount || method.Signature.ParameterTypes.Count != expectedParams.Length)
            {
                continue;
            }

            var match = true;
            for (var i = 0; i < expectedParams.Length; i++)
            {
                if (DefaultRewriteRules.FormatTypeSignature(method.Signature.ParameterTypes[i]) != expectedParams[i])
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

    private static ImmutableArray<string> BuildExpectedTargetParams(RewriteRule rule)
    {
        if (!rule.IsInstanceMethod)
        {
            return rule.SourceParameterTypes;
        }

        var declCount = rule.DeclaringGenericParameterCount > 0
            ? rule.DeclaringGenericParameterCount
            : rule.GenericParameterCount;

        var receiverBase = rule.IsGenericDeclaringType
            ? $"{rule.SourceType}<{string.Join(",", Enumerable.Range(0, declCount).Select(i => $"!!{i}"))}>"
            : rule.SourceType;
        var receiver = rule.IsValueTypeReceiver ? $"{receiverBase}&" : receiverBase;

        var mappedParams = rule.IsGenericDeclaringType
            ? rule.SourceParameterTypes.Select(p => MapGenericParams(p, declCount))
            : rule.SourceParameterTypes;

        return [receiver, .. mappedParams];
    }

    private static string FormatExpectedCtorReturnType(RewriteRule rule)
    {
        if (!rule.IsGenericDeclaringType)
        {
            return rule.SourceType;
        }

        var declCount = rule.DeclaringGenericParameterCount > 0
            ? rule.DeclaringGenericParameterCount
            : rule.GenericParameterCount;
        return $"{rule.SourceType}<{string.Join(",", Enumerable.Range(0, declCount).Select(i => $"!!{i}"))}>";
    }

    private static string FormatExpectedReturnType(TypeSignature returnType, RewriteRule rule)
    {
        var formatted = DefaultRewriteRules.FormatTypeSignature(returnType);
        if (!rule.IsGenericDeclaringType)
        {
            return formatted;
        }

        var declCount = rule.DeclaringGenericParameterCount > 0
            ? rule.DeclaringGenericParameterCount
            : rule.GenericParameterCount;
        return MapGenericParams(formatted, declCount);
    }

    private static string MapGenericParams(string typeSig, int declaringGenericCount)
    {
        if (!typeSig.Contains('!', StringComparison.Ordinal))
        {
            return typeSig;
        }

        var sb = new StringBuilder(typeSig.Length + 4);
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

                var index = int.Parse(typeSig.AsSpan(start, i - start), CultureInfo.InvariantCulture);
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
}
