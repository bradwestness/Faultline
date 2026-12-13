using System;
using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Faultline.Analyzers;

/// <summary>
/// Roslyn analyzer detecting .NET 11 <c>runtime-async</c> and async-scheduling hazards under Faultline:
/// <list type="bullet">
/// <item><c>FL0008</c>: <c>TaskCompletionSource</c> using <c>RunContinuationsAsynchronously</c> in unrewritten <c>runtime-async=on</c> test assemblies, and <c>ManualResetValueTaskSourceCore&lt;T&gt;.RunContinuationsAsynchronously = true</c> in any <c>runtime-async=on</c> assembly.</item>
/// <item><c>FL0009</c>: Custom <c>[AsyncMethodBuilder]</c> forcing C# <c>IAsyncStateMachine</c> fallback in <c>runtime-async=on</c> compilations.</item>
/// <item><c>FL0010</c>: Blocking sync-over-async (<c>Task.Wait</c>, <c>Task.WaitAll</c>, <c>Task.WaitAny</c>, <c>.Result</c>, <c>.GetAwaiter().GetResult()</c>) inside <c>async</c> methods.</item>
/// </list>
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class RuntimeAsyncHazardAnalyzer : DiagnosticAnalyzer
{
    public const string RunContinuationsAsynchronouslyId = "FL0008";
    public const string CustomAsyncMethodBuilderId = "FL0009";
    public const string SyncOverAsyncId = "FL0010";

    private const string Category = "Faultline.Determinism";
    private const int RunContinuationsAsynchronouslyFlag = 64;

    private static readonly DiagnosticDescriptor RunContinuationsAsynchronouslyRule = new(
        RunContinuationsAsynchronouslyId,
        title: "Avoid RunContinuationsAsynchronously in unrewritten runtime-async test code",
        messageFormat: "Constructing '{0}' with 'TaskCreationOptions.RunContinuationsAsynchronously' in an unrewritten 'runtime-async=on' assembly can bounce continuations onto the OS ThreadPool and trigger false quiescence under Faultline; omit the flag in test helpers or use 'SimSchedulerHooks.CreateTaskCompletionSource'",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Info,
        isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor CustomAsyncMethodBuilderRule = new(
        CustomAsyncMethodBuilderId,
        title: "Custom [AsyncMethodBuilder] disables .NET 11 runtime-async compilation",
        messageFormat: "'{0}' uses '[AsyncMethodBuilder({1})]' in a 'runtime-async=on' assembly, forcing C# IAsyncStateMachine fallback; verify the builder respects SynchronizationContext/TaskScheduler and does not dispatch directly to the OS ThreadPool",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Info,
        isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor SyncOverAsyncRule = new(
        SyncOverAsyncId,
        title: "Avoid blocking sync-over-async inside async methods",
        messageFormat: "Blocking call '{0}' inside an async method deadlocks Faultline's single-threaded simulation loop and prevents .NET 11 runtime-async cooperative suspension; use 'await' instead",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true);

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } =
        ImmutableArray.Create(
            RunContinuationsAsynchronouslyRule,
            CustomAsyncMethodBuilderRule,
            SyncOverAsyncRule);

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
            var isRuntimeAsync = IsRuntimeAsyncEnabled(compilation);
            var symbols = WellKnownSymbols.Resolve(compilation);

            RegisterRunContinuationsAsynchronouslyChecks(compilationContext, compilation, isRuntimeAsync, symbols);
            RegisterCustomAsyncMethodBuilderChecks(compilationContext, isRuntimeAsync, symbols);
            RegisterSyncOverAsyncChecks(compilationContext, symbols);
        });
    }

    private static void RegisterRunContinuationsAsynchronouslyChecks(
        CompilationStartAnalysisContext compilationContext,
        Compilation compilation,
        bool isRuntimeAsync,
        WellKnownSymbols symbols)
    {
        if (!isRuntimeAsync
            || string.Equals(compilation.AssemblyName, "Faultline", StringComparison.Ordinal))
        {
            return;
        }

        // Faultline.Rewriter does not intercept ManualResetValueTaskSourceCore<T>.RunContinuationsAsynchronously,
        // so diagnose it in both production libraries and test harnesses.
        if (symbols.ManualResetValueTaskSourceCore is not null)
        {
            compilationContext.RegisterOperationAction(
                opContext => AnalyzeValueTaskSourceCoreAssignment(opContext, symbols.ManualResetValueTaskSourceCore),
                OperationKind.SimpleAssignment);
        }

        // Only flag TaskCompletionSource in compilations that reference Faultline directly
        // (i.e. unrewritten test/harness assemblies). Rewritten production libraries never
        // reference Faultline and have TaskCompletionSource constructors and subclass base(...)
        // calls rewritten automatically by Faultline.Rewriter.
        if (compilation.GetTypeByMetadataName("Faultline.SimWorld") is null)
        {
            return;
        }

        if (symbols.TaskCreationOptions is not null
            && (symbols.TaskCompletionSource is not null || symbols.TaskCompletionSourceGeneric is not null))
        {
            compilationContext.RegisterOperationAction(
                opContext => AnalyzeTcsObjectCreation(opContext, symbols),
                OperationKind.ObjectCreation);

            compilationContext.RegisterOperationAction(
                opContext => AnalyzeTcsBaseConstructorInvocation(opContext, symbols),
                OperationKind.Invocation);
        }
    }

    private static void RegisterCustomAsyncMethodBuilderChecks(
        CompilationStartAnalysisContext compilationContext,
        bool isRuntimeAsync,
        WellKnownSymbols symbols)
    {
        if (!isRuntimeAsync || symbols.AsyncMethodBuilderAttribute is null)
        {
            return;
        }

        var builderAttr = symbols.AsyncMethodBuilderAttribute;
        compilationContext.RegisterSymbolAction(
            symbolContext => AnalyzeSymbolForAsyncMethodBuilder(symbolContext, builderAttr),
            SymbolKind.NamedType,
            SymbolKind.Method);

        compilationContext.RegisterOperationAction(
            opContext => AnalyzeLocalFunctionForAsyncMethodBuilder(opContext, builderAttr),
            OperationKind.LocalFunction);
    }

    private static void RegisterSyncOverAsyncChecks(
        CompilationStartAnalysisContext compilationContext,
        WellKnownSymbols symbols)
    {
        compilationContext.RegisterOperationAction(
            opContext => AnalyzeSyncOverAsyncInvocation(opContext, symbols),
            OperationKind.Invocation);

        compilationContext.RegisterOperationAction(
            opContext => AnalyzeSyncOverAsyncProperty(opContext, symbols),
            OperationKind.PropertyReference);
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

    private static void AnalyzeTcsObjectCreation(OperationAnalysisContext context, WellKnownSymbols symbols)
    {
        var creation = (IObjectCreationOperation)context.Operation;
        if (!IsTaskCompletionSource(creation.Type?.OriginalDefinition, symbols))
        {
            return;
        }

        if (HasRunContinuationsAsynchronouslyArgument(creation.Arguments, symbols.TaskCreationOptions))
        {
            var displayName = creation.Type?.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)
                ?? "TaskCompletionSource";
            context.ReportDiagnostic(
                Diagnostic.Create(RunContinuationsAsynchronouslyRule, creation.Syntax.GetLocation(), displayName));
        }
    }

    private static void AnalyzeTcsBaseConstructorInvocation(OperationAnalysisContext context, WellKnownSymbols symbols)
    {
        var invocation = (IInvocationOperation)context.Operation;
        if (invocation.TargetMethod.MethodKind != MethodKind.Constructor
            || !IsTaskCompletionSource(invocation.TargetMethod.ContainingType?.OriginalDefinition, symbols))
        {
            return;
        }

        if (HasRunContinuationsAsynchronouslyArgument(invocation.Arguments, symbols.TaskCreationOptions))
        {
            var displayName = invocation.TargetMethod.ContainingType?.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)
                ?? "TaskCompletionSource";
            context.ReportDiagnostic(
                Diagnostic.Create(RunContinuationsAsynchronouslyRule, invocation.Syntax.GetLocation(), displayName));
        }
    }

    private static void AnalyzeValueTaskSourceCoreAssignment(
        OperationAnalysisContext context,
        INamedTypeSymbol valueTaskSourceCoreType)
    {
        var assignment = (ISimpleAssignmentOperation)context.Operation;
        if (assignment.Target is not IPropertyReferenceOperation propertyRef
            || !string.Equals(propertyRef.Property.Name, "RunContinuationsAsynchronously", StringComparison.Ordinal)
            || !SymbolEqualityComparer.Default.Equals(propertyRef.Property.ContainingType?.OriginalDefinition, valueTaskSourceCoreType))
        {
            return;
        }

        if (assignment.Value.ConstantValue is { HasValue: true, Value: true })
        {
            var displayName = propertyRef.Property.ContainingType?.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)
                ?? "ManualResetValueTaskSourceCore";
            context.ReportDiagnostic(
                Diagnostic.Create(RunContinuationsAsynchronouslyRule, assignment.Syntax.GetLocation(), displayName));
        }
    }

    private static bool IsTaskCompletionSource(ITypeSymbol? originalType, WellKnownSymbols symbols)
    {
        return originalType is not null
            && (SymbolEqualityComparer.Default.Equals(originalType, symbols.TaskCompletionSource)
                || SymbolEqualityComparer.Default.Equals(originalType, symbols.TaskCompletionSourceGeneric));
    }

    private static bool HasRunContinuationsAsynchronouslyArgument(
        ImmutableArray<IArgumentOperation> arguments,
        INamedTypeSymbol? optionsType)
    {
        if (optionsType is null)
        {
            return false;
        }

        foreach (var argument in arguments)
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
                return true;
            }
        }

        return false;
    }

    private static void AnalyzeSymbolForAsyncMethodBuilder(
        SymbolAnalysisContext context,
        INamedTypeSymbol asyncMethodBuilderAttribute)
    {
        var symbol = context.Symbol;
        if (symbol.IsImplicitlyDeclared)
        {
            return;
        }

        foreach (var attribute in symbol.GetAttributes())
        {
            if (!SymbolEqualityComparer.Default.Equals(attribute.AttributeClass, asyncMethodBuilderAttribute))
            {
                continue;
            }

            var location = GetAttributeLocation(attribute, symbol);
            var builderName = GetBuilderDisplayName(attribute);
            var symbolName = symbol.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat);
            context.ReportDiagnostic(
                Diagnostic.Create(CustomAsyncMethodBuilderRule, location, symbolName, builderName));
        }
    }

    private static void AnalyzeLocalFunctionForAsyncMethodBuilder(
        OperationAnalysisContext context,
        INamedTypeSymbol asyncMethodBuilderAttribute)
    {
        var localFunc = (ILocalFunctionOperation)context.Operation;
        foreach (var attribute in localFunc.Symbol.GetAttributes())
        {
            if (!SymbolEqualityComparer.Default.Equals(attribute.AttributeClass, asyncMethodBuilderAttribute))
            {
                continue;
            }

            var location = GetAttributeLocation(attribute, localFunc.Symbol);
            var builderName = GetBuilderDisplayName(attribute);
            context.ReportDiagnostic(
                Diagnostic.Create(CustomAsyncMethodBuilderRule, location, localFunc.Symbol.Name, builderName));
        }
    }

    private static Location GetAttributeLocation(AttributeData attribute, ISymbol fallbackSymbol)
    {
        var syntaxRef = attribute.ApplicationSyntaxReference;
        if (syntaxRef is not null)
        {
            return syntaxRef.GetSyntax().GetLocation();
        }

        return fallbackSymbol.Locations.Length > 0 ? fallbackSymbol.Locations[0] : Location.None;
    }

    private static string GetBuilderDisplayName(AttributeData attribute)
    {
        if (attribute.ConstructorArguments.Length > 0
            && attribute.ConstructorArguments[0].Value is INamedTypeSymbol builderType)
        {
            return $"typeof({builderType.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)})";
        }

        return "...";
    }

    private static void AnalyzeSyncOverAsyncInvocation(OperationAnalysisContext context, WellKnownSymbols symbols)
    {
        var invocation = (IInvocationOperation)context.Operation;
        var method = invocation.TargetMethod;
        var containingType = method.ContainingType?.OriginalDefinition;
        if (containingType is null)
        {
            return;
        }

        var isBlockingTaskCall = SymbolEqualityComparer.Default.Equals(containingType, symbols.Task)
            && (method.Name is "Wait" or "WaitAll" or "WaitAny");

        var isBlockingAwaiterCall = string.Equals(method.Name, "GetResult", StringComparison.Ordinal)
            && symbols.IsBlockingTaskAwaiter(containingType);

        if ((!isBlockingTaskCall && !isBlockingAwaiterCall) || !IsDirectlyInsideAsyncCallable(invocation, context.ContainingSymbol))
        {
            return;
        }

        var display = $"{method.ContainingType?.Name}.{method.Name}()";
        context.ReportDiagnostic(
            Diagnostic.Create(SyncOverAsyncRule, invocation.Syntax.GetLocation(), display));
    }

    private static void AnalyzeSyncOverAsyncProperty(OperationAnalysisContext context, WellKnownSymbols symbols)
    {
        var propertyRef = (IPropertyReferenceOperation)context.Operation;
        if (!string.Equals(propertyRef.Property.Name, "Result", StringComparison.Ordinal))
        {
            return;
        }

        var containingType = propertyRef.Property.ContainingType?.OriginalDefinition;
        if (containingType is null
            || (!SymbolEqualityComparer.Default.Equals(containingType, symbols.TaskGeneric)
                && !SymbolEqualityComparer.Default.Equals(containingType, symbols.ValueTaskGeneric)))
        {
            return;
        }

        if (!IsDirectlyInsideAsyncCallable(propertyRef, context.ContainingSymbol))
        {
            return;
        }

        var display = $"{propertyRef.Property.ContainingType?.Name}.Result";
        context.ReportDiagnostic(
            Diagnostic.Create(SyncOverAsyncRule, propertyRef.Syntax.GetLocation(), display));
    }

    private static bool IsDirectlyInsideAsyncCallable(IOperation operation, ISymbol containingSymbol)
    {
        for (var current = operation.Parent; current is not null; current = current.Parent)
        {
            if (current is IAnonymousFunctionOperation anonymousFunction)
            {
                return anonymousFunction.Symbol.IsAsync;
            }

            if (current is ILocalFunctionOperation localFunction)
            {
                return localFunction.Symbol.IsAsync;
            }
        }

        return containingSymbol is IMethodSymbol { IsAsync: true };
    }

    private sealed class WellKnownSymbols
    {
        public INamedTypeSymbol? Task { get; private set; }

        public INamedTypeSymbol? TaskGeneric { get; private set; }

        public INamedTypeSymbol? ValueTaskGeneric { get; private set; }

        public INamedTypeSymbol? TaskCompletionSource { get; private set; }

        public INamedTypeSymbol? TaskCompletionSourceGeneric { get; private set; }

        public INamedTypeSymbol? TaskCreationOptions { get; private set; }

        public INamedTypeSymbol? ManualResetValueTaskSourceCore { get; private set; }

        public INamedTypeSymbol? AsyncMethodBuilderAttribute { get; private set; }

        private ImmutableHashSet<INamedTypeSymbol> BlockingAwaiters { get; set; } =
            ImmutableHashSet<INamedTypeSymbol>.Empty;

        public static WellKnownSymbols Resolve(Compilation compilation)
        {
            var awaiterBuilder = ImmutableHashSet.CreateBuilder<INamedTypeSymbol>(SymbolEqualityComparer.Default);
            AddIfFound(compilation, awaiterBuilder, "System.Runtime.CompilerServices.TaskAwaiter");
            AddIfFound(compilation, awaiterBuilder, "System.Runtime.CompilerServices.TaskAwaiter`1");
            AddIfFound(compilation, awaiterBuilder, "System.Runtime.CompilerServices.ConfiguredTaskAwaitable+ConfiguredTaskAwaiter");
            AddIfFound(compilation, awaiterBuilder, "System.Runtime.CompilerServices.ConfiguredTaskAwaitable`1+ConfiguredTaskAwaiter");
            AddIfFound(compilation, awaiterBuilder, "System.Runtime.CompilerServices.ValueTaskAwaiter");
            AddIfFound(compilation, awaiterBuilder, "System.Runtime.CompilerServices.ValueTaskAwaiter`1");
            AddIfFound(compilation, awaiterBuilder, "System.Runtime.CompilerServices.ConfiguredValueTaskAwaitable+ConfiguredValueTaskAwaiter");
            AddIfFound(compilation, awaiterBuilder, "System.Runtime.CompilerServices.ConfiguredValueTaskAwaitable`1+ConfiguredValueTaskAwaiter");

            return new WellKnownSymbols
            {
                Task = compilation.GetTypeByMetadataName("System.Threading.Tasks.Task"),
                TaskGeneric = compilation.GetTypeByMetadataName("System.Threading.Tasks.Task`1"),
                ValueTaskGeneric = compilation.GetTypeByMetadataName("System.Threading.Tasks.ValueTask`1"),
                TaskCompletionSource = compilation.GetTypeByMetadataName("System.Threading.Tasks.TaskCompletionSource"),
                TaskCompletionSourceGeneric = compilation.GetTypeByMetadataName("System.Threading.Tasks.TaskCompletionSource`1"),
                TaskCreationOptions = compilation.GetTypeByMetadataName("System.Threading.Tasks.TaskCreationOptions"),
                ManualResetValueTaskSourceCore = compilation.GetTypeByMetadataName("System.Threading.Tasks.Sources.ManualResetValueTaskSourceCore`1"),
                AsyncMethodBuilderAttribute = compilation.GetTypeByMetadataName("System.Runtime.CompilerServices.AsyncMethodBuilderAttribute"),
                BlockingAwaiters = awaiterBuilder.ToImmutable(),
            };
        }

        public bool IsBlockingTaskAwaiter(INamedTypeSymbol originalType)
        {
            return BlockingAwaiters.Contains(originalType);
        }

        private static void AddIfFound(
            Compilation compilation,
            ImmutableHashSet<INamedTypeSymbol>.Builder builder,
            string metadataName)
        {
            if (compilation.GetTypeByMetadataName(metadataName) is { } symbol)
            {
                builder.Add(symbol);
            }
        }
    }
}
