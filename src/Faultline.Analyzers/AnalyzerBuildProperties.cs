using System;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Faultline.Analyzers;

internal static class AnalyzerBuildProperties
{
    private const string AnalyzersEnabledProperty = "build_property.FaultlineAnalyzersEnabled";
    private const string RewriterInstalledProperty = "build_property.FaultlineRewriterInstalled";
    private const string RewriteEnabledProperty = "build_property.FaultlineRewriteEnabled";
    private const string RewriteAssembliesProperty = "build_property.FaultlineRewriteAssemblies";
    private const string PublishAotProperty = "build_property.PublishAot";
    private const string PublishTrimmedProperty = "build_property.PublishTrimmed";

    public static bool IsDisabled(AnalyzerConfigOptions globalOptions)
    {
        return IsFalse(globalOptions, AnalyzersEnabledProperty);
    }

    public static bool IsPublishAot(AnalyzerConfigOptions globalOptions)
    {
        return IsTrue(globalOptions, PublishAotProperty);
    }

    public static bool IsPublishTrimmed(AnalyzerConfigOptions globalOptions)
    {
        return IsTrue(globalOptions, PublishTrimmedProperty);
    }

    public static bool IsRewritingActive(AnalyzerConfigOptions globalOptions)
    {
        return !IsFalse(globalOptions, RewriteEnabledProperty)
            && IsTrue(globalOptions, RewriterInstalledProperty);
    }

    public static bool IsAssemblyRewritten(string? assemblyName, AnalyzerConfigOptions globalOptions)
    {
        if (string.IsNullOrWhiteSpace(assemblyName))
        {
            return false;
        }

        if (IsFalse(globalOptions, RewriteEnabledProperty))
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

    private static bool IsTrue(AnalyzerConfigOptions globalOptions, string key)
    {
        return globalOptions.TryGetValue(key, out var value)
            && string.Equals(value.Trim(), "true", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsFalse(AnalyzerConfigOptions globalOptions, string key)
    {
        return globalOptions.TryGetValue(key, out var value)
            && string.Equals(value.Trim(), "false", StringComparison.OrdinalIgnoreCase);
    }
}
