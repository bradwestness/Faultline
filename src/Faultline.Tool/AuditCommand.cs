using System.Collections.Immutable;
using System.Text.Json;

namespace Faultline.Tool;

public sealed record AuditFinding(
    string RuleId,
    string FilePath,
    int Line,
    string Message,
    string Severity = "warning",
    int Column = 1);

public sealed record AuditReport(
    string Target,
    int FilesScanned,
    ImmutableArray<AuditFinding> Findings,
    ImmutableArray<VendorAssemblyHint> VendorAssemblyHints = default,
    bool Passed = false,
    int Errors = 0,
    int Warnings = 0,
    int Notes = 0,
    AuditBaselineSummary? Baseline = null);

public sealed record AuditOptions(
    string TargetPath,
    string Format = "text",
    string? AssembliesDirectory = null,
    string? SarifPath = null,
    string? BaselinePath = null,
    ImmutableArray<string> RulesFilter = default,
    bool WarnOnly = false,
    string? BaseDirectory = null);

public static class AuditCommand
{
    public static int Execute(
        string targetPath,
        string format,
        TextWriter output,
        TextWriter error,
        string? assembliesDirectory = null)
        => Execute(new AuditOptions(targetPath, format, assembliesDirectory), output, error);

    public static int Execute(AuditOptions options, TextWriter output, TextWriter error)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (!FaultlineCli.TryValidateFormat(options.Format, error))
        {
            return 2;
        }

        var files = CollectSourceFiles(options.TargetPath);
        if (files.Count == 0)
        {
            error.WriteLine($"No C# source files found at '{options.TargetPath}'.");
            return 2;
        }

        if (!TryLoadVendorHints(options.AssembliesDirectory, error, out var vendorHints))
        {
            return 2;
        }

        if (!TryLoadBaseline(options.BaselinePath, error, out var baselineIndex))
        {
            return 2;
        }

        var baseDirectory = string.IsNullOrWhiteSpace(options.BaseDirectory)
            ? SarifUriMapper.ResolveBaseDirectory(options.TargetPath)
            : Path.GetFullPath(options.BaseDirectory);
        var rawFindings = FilterByRules(AuditAnalyzerRunner.AnalyzeFiles(files), options.RulesFilter);

        AuditBaselineSummary? baselineSummary = null;
        var activeFindings = rawFindings;
        if (baselineIndex is not null)
        {
            (activeFindings, baselineSummary) = AuditSarif.ApplyBaseline(rawFindings, baselineIndex, baseDirectory);
        }

        if (!string.IsNullOrWhiteSpace(options.SarifPath))
        {
            AuditSarif.WriteSarif(options.SarifPath, activeFindings, AuditAnalyzerRunner.AllDescriptors, baseDirectory);
        }

        var passed = options.WarnOnly || activeFindings.IsEmpty;
        var report = AuditReportWriter.BuildReport(options.TargetPath, files.Count, activeFindings, vendorHints, passed, baselineSummary);
        AuditReportWriter.Write(report, options.Format, options.WarnOnly, output);
        return passed ? 0 : 1;
    }

    private static bool TryLoadVendorHints(
        string? assembliesDirectory,
        TextWriter error,
        out ImmutableArray<VendorAssemblyHint> vendorHints)
    {
        vendorHints = [];
        if (assembliesDirectory is null)
        {
            return true;
        }

        if (!Directory.Exists(assembliesDirectory))
        {
            error.WriteLine($"Assemblies directory not found: '{assembliesDirectory}'.");
            return false;
        }

        vendorHints = InspectCommand.ScanVendorAssemblies(assembliesDirectory);
        return true;
    }

    private static bool TryLoadBaseline(string? baselinePath, TextWriter error, out BaselineIndex? baseline)
    {
        baseline = null;
        if (string.IsNullOrWhiteSpace(baselinePath))
        {
            return true;
        }

        if (!File.Exists(baselinePath))
        {
            error.WriteLine($"Baseline SARIF file not found: '{baselinePath}'.");
            return false;
        }

        try
        {
            baseline = AuditSarif.LoadBaseline(baselinePath);
            return true;
        }
        catch (JsonException ex)
        {
            error.WriteLine($"Invalid baseline SARIF file '{baselinePath}': {ex.Message}");
            return false;
        }
    }

    private static ImmutableArray<AuditFinding> FilterByRules(
        ImmutableArray<AuditFinding> findings,
        ImmutableArray<string> rulesFilter)
    {
        if (rulesFilter.IsDefaultOrEmpty)
        {
            return findings;
        }

        var filtered = ImmutableArray.CreateBuilder<AuditFinding>();
        foreach (var finding in findings)
        {
            foreach (var rule in rulesFilter)
            {
                if (finding.RuleId.StartsWith(rule, StringComparison.OrdinalIgnoreCase))
                {
                    filtered.Add(finding);
                    break;
                }
            }
        }

        return filtered.ToImmutable();
    }

    private static List<string> CollectSourceFiles(string targetPath)
    {
        if (File.Exists(targetPath))
        {
            return [targetPath];
        }

        if (!Directory.Exists(targetPath))
        {
            return [];
        }

        return Directory.EnumerateFiles(targetPath, "*.cs", SearchOption.AllDirectories)
            .Where(path => !IsBuildArtifactPath(path))
            .OrderBy(path => path, StringComparer.Ordinal)
            .ToList();
    }

    private static bool IsBuildArtifactPath(string path)
    {
        var normalized = path.Replace('\\', '/');
        return normalized.Contains("/obj/", StringComparison.OrdinalIgnoreCase)
            || normalized.Contains("/bin/", StringComparison.OrdinalIgnoreCase);
    }
}
