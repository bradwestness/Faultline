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
    private const int ContinueOnCapturedContextFlag = 1;

    private static readonly ImmutableArray<string> ConfigureAwaitTargetMetadataNames = ImmutableArray.Create(
        "System.Threading.Tasks.Task",
        "System.Threading.Tasks.Task`1",
        "System.Threading.Tasks.ValueTask",
        "System.Threading.Tasks.ValueTask`1",
        "System.Threading.Tasks.TaskAsyncEnumerableExtensions",
        "System.Runtime.CompilerServices.ConfiguredCancelableAsyncEnumerable`1");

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
        title: "Avoid ConfigureAwait(false) in unrewritten simulated code",
        messageFormat: "'ConfigureAwait' without 'ContinueOnCapturedContext' bypasses Faultline's deterministic SynchronizationContext in unrewritten assemblies and may allow continuations to escape onto the real ThreadPool; this call is automatically virtualized when the assembly is rewritten by Faultline.Rewriter",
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
        context.RegisterCompilationStartAction(AnalyzeCompilationStart);
    }

    private static void AnalyzeCompilationStart(CompilationStartAnalysisContext compilationContext)
    {
        var globalOptions = compilationContext.Options.AnalyzerConfigOptionsProvider.GlobalOptions;
        if (AnalyzerBuildProperties.IsDisabled(globalOptions))
        {
            return;
        }

        var compilation = compilationContext.Compilation;
        var suppressConfigureAwait = AnalyzerBuildProperties.IsAssemblyRewritten(compilation.AssemblyName, globalOptions);
        var configureAwaitTargets = suppressConfigureAwait
            ? ImmutableArray<INamedTypeSymbol>.Empty
            : ResolveConfigureAwaitTargets(compilation);
        var configureAwaitOptionsType = suppressConfigureAwait
            ? null
            : compilation.GetTypeByMetadataName("System.Threading.Tasks.ConfigureAwaitOptions");

        compilationContext.RegisterOperationAction(AnalyzeObjectCreation, OperationKind.ObjectCreation);
        compilationContext.RegisterOperationAction(
            opContext => AnalyzeInvocation(opContext, configureAwaitTargets, configureAwaitOptionsType),
            OperationKind.Invocation);
        compilationContext.RegisterSymbolAction(AnalyzeMethodSymbol, SymbolKind.Method);
        compilationContext.RegisterSyntaxNodeAction(AnalyzeUnsafeStatement, SyntaxKind.UnsafeStatement);
        compilationContext.RegisterSyntaxNodeAction(AnalyzeDestructor, SyntaxKind.DestructorDeclaration);
    }

    private static ImmutableArray<INamedTypeSymbol> ResolveConfigureAwaitTargets(Compilation compilation)
    {
        var builder = ImmutableArray.CreateBuilder<INamedTypeSymbol>(ConfigureAwaitTargetMetadataNames.Length);
        foreach (var metadataName in ConfigureAwaitTargetMetadataNames)
        {
            var symbol = compilation.GetTypeByMetadataName(metadataName);
            if (symbol is not null)
            {
                builder.Add(symbol);
            }
        }

        return builder.ToImmutable();
    }

    private static void AnalyzeObjectCreation(OperationAnalysisContext context)
    {
        var creation = (IObjectCreationOperation)context.Operation;
        if (creation.Type?.ToDisplayString() == "System.Threading.Thread")
        {
            context.ReportDiagnostic(Diagnostic.Create(NewThreadRule, creation.Syntax.GetLocation()));
        }
    }

    private static void AnalyzeInvocation(
        OperationAnalysisContext context,
        ImmutableArray<INamedTypeSymbol> configureAwaitTargets,
        INamedTypeSymbol? configureAwaitOptionsType)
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

        if (method.Name == "ConfigureAwait"
            && IsConfigureAwaitWithoutCapturedContext(invocation, configureAwaitTargets, configureAwaitOptionsType))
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

    private static bool IsConfigureAwaitWithoutCapturedContext(
        IInvocationOperation invocation,
        ImmutableArray<INamedTypeSymbol> configureAwaitTargets,
        INamedTypeSymbol? configureAwaitOptionsType)
    {
        if (configureAwaitTargets.IsEmpty)
        {
            return false;
        }

        var originalContainingType = invocation.TargetMethod.ContainingType?.OriginalDefinition;
        if (originalContainingType is null || !ContainsSymbol(configureAwaitTargets, originalContainingType))
        {
            return false;
        }

        foreach (var argument in invocation.Arguments)
        {
            var parameterType = argument.Parameter?.Type;
            if (parameterType is null)
            {
                continue;
            }

            if (parameterType.SpecialType == SpecialType.System_Boolean)
            {
                var constant = argument.Value.ConstantValue;
                return constant.HasValue && constant.Value is false;
            }

            if (configureAwaitOptionsType is not null
                && SymbolEqualityComparer.Default.Equals(parameterType, configureAwaitOptionsType))
            {
                var constant = argument.Value.ConstantValue;
                return constant.HasValue
                    && constant.Value is int intValue
                    && (intValue & ContinueOnCapturedContextFlag) == 0;
            }
        }

        return false;
    }

    private static bool ContainsSymbol(ImmutableArray<INamedTypeSymbol> targets, ISymbol candidate)
    {
        foreach (var target in targets)
        {
            if (SymbolEqualityComparer.Default.Equals(target, candidate))
            {
                return true;
            }
        }

        return false;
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
