using System.Collections.Immutable;
using System.Globalization;
using Faultline.Analyzers;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Faultline.Tool;

internal static class AuditAnalyzerRunner
{
    private static readonly ImmutableArray<DiagnosticAnalyzer> Analyzers =
    [
        new NonDeterminismAnalyzer(),
        new RuntimeAsyncHazardAnalyzer(),
        new AotTrimCompatibilityAnalyzer(),
    ];

    public static ImmutableArray<DiagnosticDescriptor> AllDescriptors
        => [.. Analyzers.SelectMany(a => a.SupportedDiagnostics)];

    public static ImmutableArray<AuditFinding> AnalyzeFiles(IReadOnlyList<string> files)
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

        var withAnalyzers = compilation.WithAnalyzers(Analyzers);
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
                diagnostic.GetMessage(CultureInfo.InvariantCulture),
                AuditSarif.MapSeverityToSarifLevel(diagnostic.Severity),
                span.StartLinePosition.Character + 1));
        }

        findings.Sort(static (a, b) =>
        {
            var cmp = StringComparer.Ordinal.Compare(a.FilePath, b.FilePath);
            if (cmp != 0)
            {
                return cmp;
            }

            cmp = a.Line.CompareTo(b.Line);
            return cmp != 0 ? cmp : StringComparer.Ordinal.Compare(a.RuleId, b.RuleId);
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
