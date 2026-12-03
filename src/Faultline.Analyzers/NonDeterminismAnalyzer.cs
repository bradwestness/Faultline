using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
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
    public const string UnsafeCodeId = "FL0005";
    public const string GarbageCollectorId = "FL0006";
    public const string ConfigureAwaitFalseId = "FL0007";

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

    private static readonly DiagnosticDescriptor UnsafeCodeRule = new(
        UnsafeCodeId,
        title: "Avoid unsafe code in simulated assemblies",
        messageFormat: "Unsafe code bypasses managed safety and cannot be reliably intercepted by Faultline's deterministic simulator",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Info,
        isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor GarbageCollectorRule = new(
        GarbageCollectorId,
        title: "Avoid GC.Collect and finalizers in simulated code",
        messageFormat: "{0} depends on non-deterministic GC timing and background finalizer threads",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor ConfigureAwaitFalseRule = new(
        ConfigureAwaitFalseId,
        title: "Avoid ConfigureAwait(false) in simulated code",
        messageFormat: "'ConfigureAwait(false)' bypasses Faultline's deterministic SynchronizationContext and may allow continuations to escape onto the real ThreadPool",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Info,
        isEnabledByDefault: true);

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } =
        ImmutableArray.Create(
            NewThreadRule,
            ParallelExecutionRule,
            ThreadSleepRule,
            NativeInteropRule,
            UnsafeCodeRule,
            GarbageCollectorRule,
            ConfigureAwaitFalseRule);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterOperationAction(AnalyzeObjectCreation, OperationKind.ObjectCreation);
        context.RegisterOperationAction(AnalyzeInvocation, OperationKind.Invocation);
        context.RegisterSymbolAction(AnalyzeMethodSymbol, SymbolKind.Method);
        context.RegisterSyntaxNodeAction(AnalyzeUnsafeStatement, SyntaxKind.UnsafeStatement);
        context.RegisterSyntaxNodeAction(AnalyzeDestructor, SyntaxKind.DestructorDeclaration);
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

        if (containingType == "System.GC" && method.Name == "Collect")
        {
            context.ReportDiagnostic(Diagnostic.Create(GarbageCollectorRule, invocation.Syntax.GetLocation(), "'GC.Collect'"));
            return;
        }

        if (method.Name == "ConfigureAwait" && IsConfigureAwaitFalse(invocation))
        {
            context.ReportDiagnostic(Diagnostic.Create(ConfigureAwaitFalseRule, invocation.Syntax.GetLocation()));
            return;
        }

        if ((containingType == "System.Threading.Tasks.Parallel" && method.Name != "ForEachAsync") ||
            (containingType == "System.Linq.ParallelEnumerable" && method.Name == "AsParallel"))
        {
            var display = $"{containingType}.{method.Name}";
            context.ReportDiagnostic(Diagnostic.Create(ParallelExecutionRule, invocation.Syntax.GetLocation(), display));
        }
    }

    private static bool IsConfigureAwaitFalse(IInvocationOperation invocation)
    {
        if (invocation.Arguments.Length != 1)
        {
            return false;
        }

        var constant = invocation.Arguments[0].Value.ConstantValue;
        return constant.HasValue && constant.Value is false;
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

    private static void AnalyzeUnsafeStatement(SyntaxNodeAnalysisContext context)
    {
        var stmt = (UnsafeStatementSyntax)context.Node;
        context.ReportDiagnostic(Diagnostic.Create(UnsafeCodeRule, stmt.UnsafeKeyword.GetLocation()));
    }

    private static void AnalyzeDestructor(SyntaxNodeAnalysisContext context)
    {
        var dtor = (DestructorDeclarationSyntax)context.Node;
        context.ReportDiagnostic(Diagnostic.Create(GarbageCollectorRule, dtor.Identifier.GetLocation(), $"Finalizer '~{dtor.Identifier.Text}'"));
    }
}
