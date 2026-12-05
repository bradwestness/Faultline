using System;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Faultline.Analyzers;

internal static class AnalyzerBuildProperties
{
    private const string AnalyzersEnabledProperty = "build_property.FaultlineAnalyzersEnabled";
    private const string RewriteEnabledProperty = "build_property.FaultlineRewriteEnabled";
    private const string RewriteAssembliesProperty = "build_property.FaultlineRewriteAssemblies";

    public static bool IsDisabled(AnalyzerConfigOptions globalOptions)
    {
        return globalOptions.TryGetValue(AnalyzersEnabledProperty, out var value)
            && string.Equals(value.Trim(), "false", StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsAssemblyRewritten(string? assemblyName, AnalyzerConfigOptions globalOptions)
    {
        if (string.IsNullOrWhiteSpace(assemblyName))
        {
            return false;
        }

        if (globalOptions.TryGetValue(RewriteEnabledProperty, out var enabledValue)
            && string.Equals(enabledValue.Trim(), "false", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (!globalOptions.TryGetValue(RewriteAssembliesProperty, out var assembliesValue)
            || string.IsNullOrWhiteSpace(assembliesValue))
        {
            return false;
        }

        foreach (var rawEntry in assembliesValue.Split([';', ','], StringSplitOptions.RemoveEmptyEntries))
        {
            var entry = rawEntry.Trim();
            if (entry.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
            {
                entry = entry.Substring(0, entry.Length - 4);
            }

            if (string.Equals(entry, assemblyName, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }
}
