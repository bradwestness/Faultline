using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Faultline.Analyzers;

/// <summary>
/// Roslyn analyzer flagging non-deterministic escapes that cannot be safely virtualized by IL rewriting
/// inside Faultline deterministic simulations.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class NonDeterminismAnalyzer : DiagnosticAnalyzer
{
    public const string NewThreadId = "FL0001";
    public const string ParallelExecutionId = "FL0002";
    public const string ThreadSleepId = "FL0003";
    public const string NativeInteropId = "FL0004";

    private const string Category = "Faultline.Determinism";

    private static readonly DiagnosticDescriptor NewThreadRule = new(
        NewThreadId,
        title: "Avoid creating raw OS threads in simulated code",
        messageFormat: "Creating 'System.Threading.Thread' bypasses Faultline's deterministic single-threaded scheduler; use 'Task.Run' instead",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor ParallelExecutionRule = new(
        ParallelExecutionId,
        title: "Avoid Parallel/PLINQ APIs in simulated code",
        messageFormat: "Calling '{0}' dispatches work to real multi-threaded CLR ThreadPool workers outside Faultline's deterministic scheduler",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor ThreadSleepRule = new(
        ThreadSleepId,
        title: "Avoid Thread.Sleep in simulated code",
        messageFormat: "'Thread.Sleep' blocks the single-threaded simulation loop instead of advancing virtual time; use 'await Task.Delay(...)' instead",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor NativeInteropRule = new(
        NativeInteropId,
        title: "Avoid P/Invoke declarations in simulated code",
        messageFormat: "Native interop method '{0}' cannot be intercepted by Faultline's IL rewriter and may introduce non-determinism",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true);

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } =
        ImmutableArray.Create(NewThreadRule, ParallelExecutionRule, ThreadSleepRule, NativeInteropRule);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterOperationAction(AnalyzeObjectCreation, OperationKind.ObjectCreation);
        context.RegisterOperationAction(AnalyzeInvocation, OperationKind.Invocation);
        context.RegisterSymbolAction(AnalyzeMethodSymbol, SymbolKind.Method);
    }

    private static void AnalyzeObjectCreation(OperationAnalysisContext context)
    {
        var creation = (IObjectCreationOperation)context.Operation;
        if (creation.Type?.ToDisplayString() == "System.Threading.Thread")
        {
            context.ReportDiagnostic(Diagnostic.Create(NewThreadRule, creation.Syntax.GetLocation()));
        }
    }

    private static void AnalyzeInvocation(OperationAnalysisContext context)
    {
        var invocation = (IInvocationOperation)context.Operation;
        var method = invocation.TargetMethod;
        var containingType = method.ContainingType?.ToDisplayString();

        if (containingType == "System.Threading.Thread" && method.Name == "Sleep")
        {
            context.ReportDiagnostic(Diagnostic.Create(ThreadSleepRule, invocation.Syntax.GetLocation()));
            return;
        }

        if (containingType == "System.Threading.Tasks.Parallel" ||
            (containingType == "System.Linq.ParallelEnumerable" && method.Name == "AsParallel"))
        {
            var display = $"{containingType}.{method.Name}";
            context.ReportDiagnostic(Diagnostic.Create(ParallelExecutionRule, invocation.Syntax.GetLocation(), display));
        }
    }

    private static void AnalyzeMethodSymbol(SymbolAnalysisContext context)
    {
        var method = (IMethodSymbol)context.Symbol;
        foreach (var attribute in method.GetAttributes())
        {
            var attrName = attribute.AttributeClass?.ToDisplayString();
            if (attrName is "System.Runtime.InteropServices.DllImportAttribute"
                or "System.Runtime.InteropServices.LibraryImportAttribute")
            {
                var location = method.Locations.Length > 0 ? method.Locations[0] : Location.None;
                context.ReportDiagnostic(Diagnostic.Create(NativeInteropRule, location, method.Name));
                return;
            }
        }
    }
}
