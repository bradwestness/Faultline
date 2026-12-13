using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Faultline.Analyzers;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Faultline.Tool;

public sealed record AuditFinding(string RuleId, string FilePath, int Line, string Message);

public sealed record AuditReport(
    string Target,
    int FilesScanned,
    ImmutableArray<AuditFinding> Findings,
    ImmutableArray<VendorAssemblyHint> VendorAssemblyHints = default);

[ExcludeFromCodeCoverage]
[JsonSourceGenerationOptions(GenerationMode = JsonSourceGenerationMode.Serialization)]
[JsonSerializable(typeof(AuditReport))]
internal sealed partial class AuditJsonContext : JsonSerializerContext;

public static class AuditCommand
{
    public static int Execute(
        string targetPath,
        string format,
        TextWriter output,
        TextWriter error,
        string? assembliesDirectory = null)
    {
        var files = CollectSourceFiles(targetPath);
        if (files.Count == 0)
        {
            error.WriteLine($"No C# source files found at '{targetPath}'.");
            return 2;
        }

        var vendorHints = ImmutableArray<VendorAssemblyHint>.Empty;
        if (assembliesDirectory is not null)
        {
            if (!Directory.Exists(assembliesDirectory))
            {
                error.WriteLine($"Assemblies directory not found: '{assembliesDirectory}'.");
                return 2;
            }

            vendorHints = InspectCommand.ScanVendorAssemblies(assembliesDirectory);
        }

        var findings = AnalyzeFiles(files);
        if (string.Equals(format, "json", StringComparison.OrdinalIgnoreCase))
        {
            var report = new AuditReport(targetPath, files.Count, findings, vendorHints);
            output.WriteLine(JsonSerializer.Serialize(report, AuditJsonContext.Default.AuditReport));
        }
        else
        {
            WriteTextReport(targetPath, files.Count, findings, vendorHints, output);
        }

        return findings.IsEmpty ? 0 : 1;
    }

    private static void WriteTextReport(
        string targetPath,
        int fileCount,
        ImmutableArray<AuditFinding> findings,
        ImmutableArray<VendorAssemblyHint> vendorHints,
        TextWriter output)
    {
        output.WriteLine($"Faultline Audit: scanned {fileCount} file(s) in '{targetPath}'");
        if (findings.IsEmpty)
        {
            output.WriteLine("PASS: No non-deterministic escapes or AOT/runtime-async hazards detected.");
        }
        else
        {
            foreach (var finding in findings)
            {
                output.WriteLine($"  [{finding.RuleId}] {finding.FilePath}:{finding.Line} — {finding.Message}");
            }

            output.WriteLine($"FAIL: {findings.Length} non-deterministic escape(s) found.");
        }

        if (!vendorHints.IsEmpty)
        {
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

    private static ImmutableArray<AuditFinding> AnalyzeFiles(List<string> files)
    {
        var trees = new SyntaxTree[files.Count];
        for (var i = 0; i < files.Count; i++)
        {
            trees[i] = CSharpSyntaxTree.ParseText(File.ReadAllText(files[i]), path: files[i]);
        }

        var compilation = CSharpCompilation.Create(
            "FaultlineAuditTarget",
            trees,
            LoadBclReferences(),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        var withAnalyzers = compilation.WithAnalyzers(
        [
            new NonDeterminismAnalyzer(),
            new RuntimeAsyncHazardAnalyzer(),
            new AotTrimCompatibilityAnalyzer(),
        ]);
        var diagnostics = withAnalyzers.GetAnalyzerDiagnosticsAsync().GetAwaiter().GetResult();
        return ToFindings(diagnostics);
    }

    private static ImmutableArray<AuditFinding> ToFindings(ImmutableArray<Diagnostic> diagnostics)
    {
        var findings = new List<AuditFinding>(diagnostics.Length);
        foreach (var diagnostic in diagnostics)
        {
            var span = diagnostic.Location.GetLineSpan();
            findings.Add(new AuditFinding(
                diagnostic.Id,
                span.Path,
                span.StartLinePosition.Line + 1,
                diagnostic.GetMessage(CultureInfo.InvariantCulture)));
        }

        findings.Sort(static (a, b) =>
        {
            var cmp = StringComparer.Ordinal.Compare(a.FilePath, b.FilePath);
            return cmp != 0 ? cmp : a.Line.CompareTo(b.Line);
        });

        return [.. findings];
    }

    private static MetadataReference[] LoadBclReferences()
    {
        var tpa = (AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") as string ?? string.Empty)
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries);

        var references = new List<MetadataReference>();
        foreach (var path in tpa)
        {
            var name = Path.GetFileName(path);
            if (name.StartsWith("System.", StringComparison.OrdinalIgnoreCase)
                || name.Equals("mscorlib.dll", StringComparison.OrdinalIgnoreCase)
                || name.Equals("netstandard.dll", StringComparison.OrdinalIgnoreCase))
            {
                references.Add(MetadataReference.CreateFromFile(path));
            }
        }

        return [.. references];
    }
}
