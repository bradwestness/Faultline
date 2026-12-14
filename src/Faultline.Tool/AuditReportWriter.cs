using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Faultline.Tool;

[ExcludeFromCodeCoverage]
[JsonSourceGenerationOptions(GenerationMode = JsonSourceGenerationMode.Serialization)]
[JsonSerializable(typeof(AuditReport))]
internal sealed partial class AuditJsonContext : JsonSerializerContext;

internal static class AuditReportWriter
{
    public static AuditReport BuildReport(
        string targetPath,
        int filesScanned,
        ImmutableArray<AuditFinding> findings,
        ImmutableArray<VendorAssemblyHint> vendorHints,
        bool passed,
        AuditBaselineSummary? baseline)
    {
        var errors = 0;
        var warnings = 0;
        var notes = 0;
        foreach (var finding in findings)
        {
            switch (finding.Severity)
            {
                case "error":
                    errors++;
                    break;
                case "warning":
                    warnings++;
                    break;
                default:
                    notes++;
                    break;
            }
        }

        return new AuditReport(targetPath, filesScanned, findings, vendorHints, passed, errors, warnings, notes, baseline);
    }

    public static void Write(AuditReport report, string format, bool warnOnly, TextWriter output)
    {
        if (string.Equals(format, "json", StringComparison.OrdinalIgnoreCase))
        {
            output.WriteLine(JsonSerializer.Serialize(report, AuditJsonContext.Default.AuditReport));
            return;
        }

        WriteTextReport(report, warnOnly, output);
    }

    private static void WriteTextReport(AuditReport report, bool warnOnly, TextWriter output)
    {
        output.WriteLine($"Faultline Audit: scanned {report.FilesScanned} file(s) in '{report.Target}'");
        if (report.Baseline is { } baseline)
        {
            output.WriteLine(
                $"Baseline diff: {baseline.NewCount} new, {baseline.BaselinedCount} baselined, {baseline.ResolvedCount} resolved.");
        }

        if (report.Findings.IsEmpty)
        {
            output.WriteLine("PASS: No non-deterministic escapes or AOT/runtime-async hazards detected.");
        }
        else
        {
            foreach (var finding in report.Findings)
            {
                output.WriteLine($"  [{finding.RuleId}] {finding.FilePath}:{finding.Line} — {finding.Message}");
            }

            var verdict = warnOnly ? "WARN" : "FAIL";
            output.WriteLine($"{verdict}: {report.Findings.Length} non-deterministic escape(s) found.");
        }

        WriteVendorHints(report.VendorAssemblyHints, output);
    }

    private static void WriteVendorHints(ImmutableArray<VendorAssemblyHint> vendorHints, TextWriter output)
    {
        if (vendorHints.IsDefaultOrEmpty)
        {
            return;
        }

        output.WriteLine($"Vendor / Referenced Assembly Hints ({vendorHints.Length} assembly/assemblies with wall-time or seeded-Random calls):");
        foreach (var hint in vendorHints)
        {
            if (hint.WallTimeCallCount > 0)
            {
                output.WriteLine($"  {hint.FileName} — {hint.WallTimeCallCount} wall-time call site(s) ({string.Join(", ", hint.DistinctApis)})");
                output.WriteLine($"    Hint: add '{hint.AssemblyName}' to <FaultlineRewriteAssemblies> if simulated code depends on its time/expiration behavior.");
            }
            else
            {
                output.WriteLine($"  {hint.FileName} — {hint.SeededRandomCallCount} seeded 'new Random(int)' call site(s)");
            }

            if (hint.SeededRandomCallCount > 0)
            {
                output.WriteLine($"    Hint: found {hint.SeededRandomCallCount} seeded 'new Random(int)' call(s); set <FaultlineRewriteSeededRandom>true</FaultlineRewriteSeededRandom> (and include '{hint.AssemblyName}' in <FaultlineRewriteAssemblies>) if it caches Random instances across simulation runs.");
            }
        }
    }
}
