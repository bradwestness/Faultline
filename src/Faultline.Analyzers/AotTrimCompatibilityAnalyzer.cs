using System;
using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Faultline.Analyzers;

/// <summary>
/// Roslyn analyzer reporting Native AOT / Trimming compatibility and Faultline IL-rewriter hazards:
/// <list type="bullet">
/// <item><c>FL0011</c>: Dynamic IL emission, expression compilation, runtime assembly loading, or string-based reflection activation that breaks Native AOT/trimming and bypasses Faultline's build-time IL rewriter.</item>
/// <item><c>FL0012</c>: Project combines <c>PublishAot=true</c> or <c>PublishTrimmed=true</c> with active post-build <c>Faultline.Rewriter</c> IL rewriting.</item>
/// </list>
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class AotTrimCompatibilityAnalyzer : DiagnosticAnalyzer
{
    public const string DynamicCodeOrAssemblyLoadId = "FL0011";
    public const string PublishAotWithRewriterId = "FL0012";

    private const string Category = "Faultline.AotCompatibility";

    private static readonly DiagnosticDescriptor DynamicCodeOrAssemblyLoadRule = new(
        DynamicCodeOrAssemblyLoadId,
        title: "Avoid dynamic code generation or runtime assembly loading in simulated/AOT code",
        messageFormat: "'{0}' relies on runtime code generation or dynamic loading that is incompatible with Native AOT/trimming and bypasses Faultline's build-time IL rewriter; prefer compile-time source generation or statically referenced types",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Info,
        isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor PublishAotWithRewriterRule = new(
        PublishAotWithRewriterId,
        title: "Do not combine PublishAot/PublishTrimmed with Faultline.Rewriter",
        messageFormat: "Project '{0}' enables {1} while Faultline post-build IL rewriting is active, which is incompatible with Native AOT and trimming; disable rewriting for publish builds with '<FaultlineRewriteEnabled>false</FaultlineRewriteEnabled>' or keep Faultline.Rewriter scoped to non-AOT test projects",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        customTags: [WellKnownDiagnosticTags.CompilationEnd]);

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } =
        ImmutableArray.Create(
            DynamicCodeOrAssemblyLoadRule,
            PublishAotWithRewriterRule);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();

        context.RegisterCompilationStartAction(compilationContext =>
        {
            var globalOptions = compilationContext.Options.AnalyzerConfigOptionsProvider.GlobalOptions;
            if (AnalyzerBuildProperties.IsDisabled(globalOptions))
            {
                return;
            }

            var compilation = compilationContext.Compilation;
            var symbols = WellKnownSymbols.Resolve(compilation);

            RegisterDynamicCodeChecks(compilationContext, symbols);
        });

        context.RegisterCompilationAction(AnalyzePublishAotConflict);
    }

    private static void RegisterDynamicCodeChecks(
        CompilationStartAnalysisContext compilationContext,
        WellKnownSymbols symbols)
    {
        if (symbols.DynamicMethod is not null)
        {
            compilationContext.RegisterOperationAction(
                opContext => AnalyzeObjectCreation(opContext, symbols.DynamicMethod),
                OperationKind.ObjectCreation);
        }

        compilationContext.RegisterOperationAction(
            opContext => AnalyzeInvocation(opContext, symbols),
            OperationKind.Invocation);
    }

    private static void AnalyzePublishAotConflict(CompilationAnalysisContext context)
    {
        var globalOptions = context.Options.AnalyzerConfigOptionsProvider.GlobalOptions;
        if (AnalyzerBuildProperties.IsDisabled(globalOptions))
        {
            return;
        }

        var isAot = AnalyzerBuildProperties.IsPublishAot(globalOptions);
        var isTrimmed = AnalyzerBuildProperties.IsPublishTrimmed(globalOptions);
        if ((!isAot && !isTrimmed) || !AnalyzerBuildProperties.IsRewritingActive(globalOptions))
        {
            return;
        }

        var settingLabel = isAot && isTrimmed
            ? "PublishAot and PublishTrimmed"
            : isAot
                ? "PublishAot"
                : "PublishTrimmed";
        var projectName = string.IsNullOrWhiteSpace(context.Compilation.AssemblyName)
            ? "(unknown)"
            : context.Compilation.AssemblyName;

        context.ReportDiagnostic(
            Diagnostic.Create(PublishAotWithRewriterRule, Location.None, projectName, settingLabel));
    }

    private static void AnalyzeObjectCreation(
        OperationAnalysisContext context,
        INamedTypeSymbol dynamicMethodType)
    {
        var creation = (IObjectCreationOperation)context.Operation;
        if (SymbolEqualityComparer.Default.Equals(creation.Type, dynamicMethodType))
        {
            context.ReportDiagnostic(
                Diagnostic.Create(DynamicCodeOrAssemblyLoadRule, creation.Syntax.GetLocation(), "new DynamicMethod(...)"));
        }
    }

    private static void AnalyzeInvocation(OperationAnalysisContext context, WellKnownSymbols symbols)
    {
        var invocation = (IInvocationOperation)context.Operation;
        var method = invocation.TargetMethod;
        var containingType = method.ContainingType?.OriginalDefinition;
        if (containingType is null)
        {
            return;
        }

        if (IsFlaggedInvocation(invocation, method, containingType, symbols))
        {
            var display = $"{method.ContainingType?.Name}.{method.Name}";
            context.ReportDiagnostic(
                Diagnostic.Create(DynamicCodeOrAssemblyLoadRule, invocation.Syntax.GetLocation(), display));
        }
    }

    private static bool IsFlaggedInvocation(
        IInvocationOperation invocation,
        IMethodSymbol method,
        INamedTypeSymbol containingType,
        WellKnownSymbols symbols)
    {
        if (SymbolEqualityComparer.Default.Equals(containingType, symbols.AssemblyBuilder)
            && string.Equals(method.Name, "DefineDynamicAssembly", StringComparison.Ordinal))
        {
            return true;
        }

        if (IsExpressionCompile(invocation, method, containingType, symbols))
        {
            return true;
        }

        if (SymbolEqualityComparer.Default.Equals(containingType, symbols.Assembly)
            && method.Name is "Load" or "LoadFrom" or "LoadFile" or "UnsafeLoadFrom")
        {
            return true;
        }

        if (SymbolEqualityComparer.Default.Equals(containingType, symbols.AssemblyLoadContext)
            && method.Name is "LoadFromAssemblyPath" or "LoadFromStream" or "LoadFromAssemblyName")
        {
            return true;
        }

        if (SymbolEqualityComparer.Default.Equals(containingType, symbols.Type)
            && string.Equals(method.Name, "GetType", StringComparison.Ordinal)
            && method.IsStatic
            && method.Parameters.Length > 0
            && method.Parameters[0].Type.SpecialType == SpecialType.System_String)
        {
            return true;
        }

        return IsStringBasedActivatorCall(method, containingType, symbols.Activator);
    }

    private static bool IsExpressionCompile(
        IInvocationOperation invocation,
        IMethodSymbol method,
        INamedTypeSymbol containingType,
        WellKnownSymbols symbols)
    {
        if (!string.Equals(method.Name, "Compile", StringComparison.Ordinal))
        {
            return false;
        }

        if (!SymbolEqualityComparer.Default.Equals(containingType, symbols.LambdaExpression)
            && !SymbolEqualityComparer.Default.Equals(containingType, symbols.ExpressionGeneric))
        {
            return false;
        }

        // Expression.Compile(preferInterpretation: true) runs on the interpreter and avoids JIT codegen.
        if (invocation.Arguments.Length == 1
            && invocation.Arguments[0].Parameter?.Type.SpecialType == SpecialType.System_Boolean
            && invocation.Arguments[0].Value.ConstantValue is { HasValue: true, Value: true })
        {
            return false;
        }

        return true;
    }

    private static bool IsStringBasedActivatorCall(
        IMethodSymbol method,
        INamedTypeSymbol containingType,
        INamedTypeSymbol? activatorType)
    {
        if (!SymbolEqualityComparer.Default.Equals(containingType, activatorType))
        {
            return false;
        }

        if (string.Equals(method.Name, "CreateInstanceFrom", StringComparison.Ordinal))
        {
            return true;
        }

        return string.Equals(method.Name, "CreateInstance", StringComparison.Ordinal)
            && method.Parameters.Length > 0
            && method.Parameters[0].Type.SpecialType == SpecialType.System_String;
    }

    private sealed class WellKnownSymbols
    {
        public INamedTypeSymbol? DynamicMethod { get; private set; }

        public INamedTypeSymbol? AssemblyBuilder { get; private set; }

        public INamedTypeSymbol? LambdaExpression { get; private set; }

        public INamedTypeSymbol? ExpressionGeneric { get; private set; }

        public INamedTypeSymbol? Assembly { get; private set; }

        public INamedTypeSymbol? AssemblyLoadContext { get; private set; }

        public INamedTypeSymbol? Type { get; private set; }

        public INamedTypeSymbol? Activator { get; private set; }

        public static WellKnownSymbols Resolve(Compilation compilation)
        {
            return new WellKnownSymbols
            {
                DynamicMethod = compilation.GetTypeByMetadataName("System.Reflection.Emit.DynamicMethod"),
                AssemblyBuilder = compilation.GetTypeByMetadataName("System.Reflection.Emit.AssemblyBuilder"),
                LambdaExpression = compilation.GetTypeByMetadataName("System.Linq.Expressions.LambdaExpression"),
                ExpressionGeneric = compilation.GetTypeByMetadataName("System.Linq.Expressions.Expression`1"),
                Assembly = compilation.GetTypeByMetadataName("System.Reflection.Assembly"),
                AssemblyLoadContext = compilation.GetTypeByMetadataName("System.Runtime.Loader.AssemblyLoadContext"),
                Type = compilation.GetTypeByMetadataName("System.Type"),
                Activator = compilation.GetTypeByMetadataName("System.Activator"),
            };
        }
    }
}
