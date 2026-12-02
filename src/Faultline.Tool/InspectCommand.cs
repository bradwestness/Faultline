using AsmResolver.DotNet;
using AsmResolver.PE.DotNet.Cil;
using Faultline.Rewriter;

namespace Faultline.Tool;

public static class InspectCommand
{
    public static int Execute(string assemblyPath, TextWriter output, TextWriter error)
    {
        if (!File.Exists(assemblyPath))
        {
            error.WriteLine($"Assembly not found: '{assemblyPath}'.");
            return 2;
        }

        var module = ModuleDefinition.FromFile(assemblyPath);
        var ruleMap = BuildRuleMap();
        var matches = new List<string>();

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
                        matches.Add($"  {type.FullName}.{method.Name} -> {rule.SourceType}.{rule.SourceMethod} => {rule.TargetType}.{rule.TargetMethod}");
                    }
                }
            }
        }

        output.WriteLine($"Faultline Inspect: {Path.GetFileName(assemblyPath)} ({matches.Count} interceptable call site(s))");
        foreach (var line in matches)
        {
            output.WriteLine(line);
        }

        return 0;
    }

    private static Dictionary<string, RewriteRule> BuildRuleMap()
    {
        var map = new Dictionary<string, RewriteRule>(StringComparer.Ordinal);
        foreach (var rule in DefaultRewriteRules.All)
        {
            var key = BuildKey(rule.SourceType, rule.SourceMethod, string.Join("|", rule.SourceParameterTypes), rule.GenericParameterCount, rule.IsConstructor);
            map[key] = rule;
        }

        return map;
    }

    private static bool TryMatch(CilInstruction instruction, Dictionary<string, RewriteRule> rules, out RewriteRule? matched)
    {
        var isNewObj = instruction.OpCode == CilOpCodes.Newobj;
        var isCall = instruction.OpCode == CilOpCodes.Call || instruction.OpCode == CilOpCodes.Callvirt;
        if (!isCall && !isNewObj)
        {
            matched = null;
            return false;
        }

        IMethodDefOrRef? methodRef = instruction.Operand switch
        {
            MethodSpecification spec => spec.Method,
            IMethodDefOrRef m => m,
            _ => null,
        };

        if (methodRef?.DeclaringType is null || methodRef.Name is null || methodRef.Signature is null)
        {
            matched = null;
            return false;
        }

        var paramKey = string.Join("|", methodRef.Signature.ParameterTypes.Select(DefaultRewriteRules.FormatTypeSignature));
        var key = BuildKey(methodRef.DeclaringType.FullName, methodRef.Name.Value, paramKey, methodRef.Signature.GenericParameterCount, isNewObj);
        return rules.TryGetValue(key, out matched);
    }

    private static string BuildKey(string type, string method, string paramKey, int genericCount, bool isCtor)
        => $"{type}|{method}|{paramKey}|{genericCount}|{isCtor}";
}
