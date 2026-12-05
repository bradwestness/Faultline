using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Faultline.Analyzers;

/// <summary>
/// Roslyn analyzer flagging <c>TaskCompletionSource</c> / <c>TaskCompletionSource&lt;T&gt;</c>
/// constructed with <see cref="TaskCreationOptions.RunContinuationsAsynchronously"/> inside
/// unrewritten <c>.NET 11</c> <c>runtime-async=on</c> test assemblies referencing Faultline.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class RuntimeAsyncHazardAnalyzer : DiagnosticAnalyzer
{
    public const string RunContinuationsAsynchronouslyId = "FL0008";

    private const string Category = "Faultline.Determinism";
    private const int RunContinuationsAsynchronouslyFlag = 64;

    private static readonly DiagnosticDescriptor RunContinuationsAsynchronouslyRule = new(
        RunContinuationsAsynchronouslyId,
        title: "Avoid RunContinuationsAsynchronously in unrewritten runtime-async test code",
        messageFormat: "Constructing '{0}' with 'TaskCreationOptions.RunContinuationsAsynchronously' in an unrewritten 'runtime-async=on' assembly can bounce continuations onto the OS ThreadPool and trigger false quiescence under Faultline; omit the flag in test helpers or use 'SimSchedulerHooks.CreateTaskCompletionSource'",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Info,
        isEnabledByDefault: true);

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } =
        ImmutableArray.Create(RunContinuationsAsynchronouslyRule);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();

        context.RegisterCompilationStartAction(compilationContext =>
        {
            if (AnalyzerBuildProperties.IsDisabled(compilationContext.Options.AnalyzerConfigOptionsProvider.GlobalOptions))
            {
                return;
            }

            var compilation = compilationContext.Compilation;
            if (!IsRuntimeAsyncEnabled(compilation))
            {
                return;
            }

            // Only flag compilations that reference Faultline directly (i.e. unrewritten test/harness
            // assemblies). Rewritten production libraries never reference Faultline and have
            // TaskCompletionSource constructors rewritten automatically by Faultline.Rewriter.
            if (string.Equals(compilation.AssemblyName, "Faultline", StringComparison.Ordinal)
                || compilation.GetTypeByMetadataName("Faultline.SimWorld") is null)
            {
                return;
            }

            var tcsType = compilation.GetTypeByMetadataName("System.Threading.Tasks.TaskCompletionSource");
            var tcsGenericType = compilation.GetTypeByMetadataName("System.Threading.Tasks.TaskCompletionSource`1");
            var optionsType = compilation.GetTypeByMetadataName("System.Threading.Tasks.TaskCreationOptions");
            if (optionsType is null || (tcsType is null && tcsGenericType is null))
            {
                return;
            }

            compilationContext.RegisterOperationAction(
                opContext => AnalyzeObjectCreation(opContext, tcsType, tcsGenericType, optionsType),
                OperationKind.ObjectCreation);
        });
    }

    private static bool IsRuntimeAsyncEnabled(Compilation compilation)
    {
        foreach (var tree in compilation.SyntaxTrees)
        {
            if (tree.Options is CSharpParseOptions parseOptions
                && parseOptions.Features.TryGetValue("runtime-async", out var value)
                && string.Equals(value, "on", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static void AnalyzeObjectCreation(
        OperationAnalysisContext context,
        INamedTypeSymbol? tcsType,
        INamedTypeSymbol? tcsGenericType,
        INamedTypeSymbol optionsType)
    {
        var creation = (IObjectCreationOperation)context.Operation;
        var originalType = creation.Type?.OriginalDefinition;
        if (originalType is null
            || (!SymbolEqualityComparer.Default.Equals(originalType, tcsType)
                && !SymbolEqualityComparer.Default.Equals(originalType, tcsGenericType)))
        {
            return;
        }

        foreach (var argument in creation.Arguments)
        {
            if (!SymbolEqualityComparer.Default.Equals(argument.Parameter?.Type, optionsType))
            {
                continue;
            }

            var constant = argument.Value.ConstantValue;
            if (constant.HasValue
                && constant.Value is int intValue
                && (intValue & RunContinuationsAsynchronouslyFlag) != 0)
            {
                var displayName = creation.Type?.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)
                    ?? "TaskCompletionSource";
                context.ReportDiagnostic(
                    Diagnostic.Create(RunContinuationsAsynchronouslyRule, creation.Syntax.GetLocation(), displayName));
                return;
            }
        }
    }
}
