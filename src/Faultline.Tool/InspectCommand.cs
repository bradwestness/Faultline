using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.Json.Serialization;
using AsmResolver.DotNet;
using AsmResolver.DotNet.Signatures;
using AsmResolver.PE.DotNet.Cil;
using Faultline.Rewriter;

namespace Faultline.Tool;

public sealed record InspectMatch(string Caller, RewriteRule Rule);

public sealed record InspectCallSite(string Caller, string Source, string Target);

public sealed record InspectReport(
    string Assembly,
    int InterceptableCount,
    string Mode,
    bool HasMixedAsyncModes,
    int RuntimeAsyncMethodCount,
    int StateMachineMethodCount,
    int CustomAsyncMethodBuilderCount,
    bool IsAotCompatible,
    bool IsTrimmable,
    ImmutableArray<InspectCallSite> Matches,
    ImmutableArray<UncoveredCallSite> Uncovered = default);

[ExcludeFromCodeCoverage]
[JsonSourceGenerationOptions(GenerationMode = JsonSourceGenerationMode.Serialization)]
[JsonSerializable(typeof(InspectReport))]
internal sealed partial class InspectJsonContext : JsonSerializerContext;

public sealed record VendorAssemblyHint(
    string AssemblyName,
    string FileName,
    int WallTimeCallCount,
    ImmutableArray<string> DistinctApis,
    int SeededRandomCallCount = 0);

public static class InspectCommand
{
    private const string RewrittenAttributeFullName = "Faultline.Interception.FaultlineRewrittenAttribute";

    private static readonly ImmutableArray<string> ExcludedPrefixes =
    [
        "System.",
        "Microsoft.Build",
        "Microsoft.CodeAnalysis",
        "Microsoft.CSharp",
        "Microsoft.DiaSymReader",
        "Microsoft.NET.",
        "Microsoft.TestPlatform",
        "Microsoft.VisualBasic",
        "Microsoft.VisualStudio",
        "Microsoft.Win32.",
        "Faultline",
        "AsmResolver",
        "xunit",
        "testhost",
        "mscorlib",
        "netstandard",
    ];

    public static int Execute(
        string assemblyPath,
        TextWriter output,
        TextWriter error,
        bool includeUncovered = false,
        string format = "text")
    {
        if (!FaultlineCli.TryValidateFormat(format, error))
        {
            return 2;
        }

        if (!File.Exists(assemblyPath))
        {
            error.WriteLine($"Assembly not found: '{assemblyPath}'.");
            return 2;
        }

        var matches = ScanAssembly(assemblyPath, out _);
        var modeReport = RuntimeAsyncModeInspector.InspectFile(assemblyPath);
        var uncovered = includeUncovered ? UncoveredEscapeScanner.Scan(assemblyPath) : [];

        if (string.Equals(format, "json", StringComparison.OrdinalIgnoreCase))
        {
            var report = new InspectReport(
                Path.GetFileName(assemblyPath),
                matches.Count,
                modeReport.Mode.ToString(),
                modeReport.HasMixedAsyncModes,
                modeReport.RuntimeAsyncMethodCount,
                modeReport.StateMachineMethodCount,
                modeReport.CustomAsyncMethodBuilderCount,
                modeReport.IsAotCompatible,
                modeReport.IsTrimmable,
                matches.Select(m => new InspectCallSite(
                    m.Caller,
                    $"{m.Rule.SourceType}.{m.Rule.SourceMethod}",
                    $"{m.Rule.TargetType}.{m.Rule.TargetMethod}")).ToImmutableArray(),
                uncovered);
            output.WriteLine(JsonSerializer.Serialize(report, InspectJsonContext.Default.InspectReport));
            return 0;
        }

        output.WriteLine($"Faultline Inspect: {Path.GetFileName(assemblyPath)} ({matches.Count} interceptable call site(s))");
        var mixedTag = modeReport.HasMixedAsyncModes ? " [mixed-mode]" : string.Empty;
        output.WriteLine(
            $"  Async mode: {modeReport.Mode}{mixedTag} (runtime-async={modeReport.RuntimeAsyncMethodCount}, state-machine={modeReport.StateMachineMethodCount}, custom-builders={modeReport.CustomAsyncMethodBuilderCount}) | AOT/Trim: IsAotCompatible={modeReport.IsAotCompatible}, IsTrimmable={modeReport.IsTrimmable}");
        foreach (var match in matches)
        {
            output.WriteLine($"  {match.Caller} -> {match.Rule.SourceType}.{match.Rule.SourceMethod} => {match.Rule.TargetType}.{match.Rule.TargetMethod}");
        }

        if (includeUncovered)
        {
            var totalSites = uncovered.Sum(u => u.CallCount);
            output.WriteLine($"Uncovered escape-candidate BCL calls: {totalSites} call site(s) across {uncovered.Length} signature(s)");
            foreach (var item in uncovered)
            {
                output.WriteLine($"  [{item.CallCount}] {item.Signature}  (e.g. {string.Join(", ", item.SampleCallers)})");
            }
        }

        return 0;
    }

    public static ImmutableArray<VendorAssemblyHint> ScanVendorAssemblies(string directoryPath)
    {
        var ruleMap = BuildRuleMap(includeOptInRules: true);
        var hints = new List<VendorAssemblyHint>();

        foreach (var dllPath in Directory.EnumerateFiles(directoryPath, "*.dll", SearchOption.TopDirectoryOnly)
            .OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
        {
            var fileName = Path.GetFileName(dllPath);
            var assemblyName = Path.GetFileNameWithoutExtension(dllPath);
            if (IsExcludedByDefault(assemblyName))
            {
                continue;
            }

            List<InspectMatch> matches;
            bool alreadyRewritten;
            try
            {
                matches = ScanAssemblyCore(dllPath, ruleMap, out alreadyRewritten);
            }
            catch (BadImageFormatException)
            {
                continue;
            }

            if (alreadyRewritten)
            {
                continue;
            }

            var wallTimeMatches = matches.Where(m => IsWallTimeRule(m.Rule)).ToList();
            var seededRandomCount = matches.Count(m => m.Rule == DefaultRewriteRules.SeededRandomRule);
            if (wallTimeMatches.Count == 0 && seededRandomCount == 0)
            {
                continue;
            }

            var distinctApis = wallTimeMatches
                .Select(m => $"{m.Rule.SourceType}.{m.Rule.SourceMethod}")
                .Distinct(StringComparer.Ordinal)
                .OrderBy(s => s, StringComparer.Ordinal)
                .ToImmutableArray();

            hints.Add(new VendorAssemblyHint(assemblyName, fileName, wallTimeMatches.Count, distinctApis, seededRandomCount));
        }

        return [.. hints];
    }

    internal static List<InspectMatch> ScanAssembly(string assemblyPath, out bool alreadyRewritten)
        => ScanAssemblyCore(assemblyPath, BuildRuleMap(includeOptInRules: false), out alreadyRewritten);

    private static List<InspectMatch> ScanAssemblyCore(
        string assemblyPath,
        Dictionary<string, RewriteRule> ruleMap,
        out bool alreadyRewritten)
    {
        var module = ModuleDefinition.FromFile(assemblyPath);
        alreadyRewritten = module.Assembly?.CustomAttributes.Any(
            attr => attr.Constructor?.DeclaringType?.FullName == RewrittenAttributeFullName) == true;

        var matches = new List<InspectMatch>();
        foreach (var type in module.GetAllTypes())
        {
            foreach (var method in type.Methods)
            {
                if (method.CilMethodBody is not { } body)
                {
                    continue;
                }

                foreach (var instruction in body.Instructions)
                {
                    if (TryMatch(instruction, ruleMap, out var rule) && rule is not null)
                    {
                        matches.Add(new InspectMatch($"{type.FullName}.{method.Name}", rule));
                    }
                }
            }
        }

        return matches;
    }

    private static bool IsWallTimeRule(RewriteRule rule)
        => rule.TargetType is "Faultline.Interception.SimTimeHooks"
            or "Faultline.Interception.SimStopwatchHooks"
            or "Faultline.Interception.SimTimerHooks";

    private static bool IsExcludedByDefault(string assemblyName)
    {
        foreach (var prefix in ExcludedPrefixes)
        {
            if (assemblyName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    internal static Dictionary<string, RewriteRule> BuildRuleMap(bool includeOptInRules)
    {
        var map = new Dictionary<string, RewriteRule>(StringComparer.Ordinal);
        IEnumerable<RewriteRule> rules = includeOptInRules
            ? DefaultRewriteRules.All.Append(DefaultRewriteRules.SeededRandomRule)
            : DefaultRewriteRules.All;

        foreach (var rule in rules)
        {
            var key = BuildKey(rule.SourceType, rule.SourceMethod, string.Join("|", rule.SourceParameterTypes), rule.GenericParameterCount, rule.IsConstructor);
            map[key] = rule;
        }

        return map;
    }

    internal static bool TryMatch(CilInstruction instruction, Dictionary<string, RewriteRule> rules, out RewriteRule? matched)
    {
        matched = null;
        var isNewObj = instruction.OpCode == CilOpCodes.Newobj;
        var isCall = instruction.OpCode == CilOpCodes.Call || instruction.OpCode == CilOpCodes.Callvirt;
        if (!isCall && !isNewObj)
        {
            return false;
        }

        var methodGenericArity = 0;
        IMethodDefOrRef? methodRef;
        if (instruction.Operand is MethodSpecification { Method: { } genericBase } spec)
        {
            methodRef = genericBase;
            methodGenericArity = spec.Signature?.TypeArguments.Count ?? 0;
        }
        else if (instruction.Operand is IMethodDefOrRef directRef)
        {
            methodRef = directRef;
        }
        else
        {
            return false;
        }

        if (methodRef.DeclaringType is null || methodRef.Name is null || methodRef.Signature is null)
        {
            return false;
        }

        var paramKey = string.Join("|", methodRef.Signature.ParameterTypes.Select(DefaultRewriteRules.FormatTypeSignature));

        string key;
        if (methodRef.DeclaringType is TypeSpecification { Signature: GenericInstanceTypeSignature genericDecl } && genericDecl.GenericType is not null)
        {
            key = BuildKey(genericDecl.GenericType.FullName, methodRef.Name.Value, paramKey, genericDecl.TypeArguments.Count + methodGenericArity, isCtor: isNewObj);
        }
        else
        {
            key = BuildKey(methodRef.DeclaringType.FullName, methodRef.Name.Value, paramKey, methodRef.Signature.GenericParameterCount, isNewObj);
        }

        if (!rules.TryGetValue(key, out var candidate))
        {
            return false;
        }

        if (candidate.CallvirtOnly && instruction.OpCode != CilOpCodes.Callvirt)
        {
            return false;
        }

        matched = candidate;
        return true;
    }

    private static string BuildKey(string type, string method, string paramKey, int genericCount, bool isCtor)
        => $"{type}|{method}|{paramKey}|{genericCount}|{isCtor}";
}
