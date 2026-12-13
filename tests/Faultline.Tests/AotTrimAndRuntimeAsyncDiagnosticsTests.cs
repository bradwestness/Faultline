using System.Collections.Immutable;
using System.Globalization;
using System.Reflection;
using AsmResolver;
using AsmResolver.DotNet;
using AsmResolver.DotNet.Signatures;
using Faultline.Analyzers;
using Faultline.AspNetCore;
using Faultline.Rewriter;
using Faultline.Testing;
using Faultline.Tool;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using AsmMethodAttributes = AsmResolver.PE.DotNet.Metadata.Tables.MethodAttributes;
using AsmMethodImplAttributes = AsmResolver.PE.DotNet.Metadata.Tables.MethodImplAttributes;
using AsmTypeAttributes = AsmResolver.PE.DotNet.Metadata.Tables.TypeAttributes;

namespace Faultline.Tests;

public sealed class AotTrimAndRuntimeAsyncDiagnosticsTests
{
    private const AsmMethodImplAttributes RuntimeAsyncFlag = (AsmMethodImplAttributes)0x2000;

    [Fact]
    public void RuntimeAssemblies_CarryIsAotCompatibleAndIsTrimmableMetadata()
    {
        Assembly[] runtimeAssemblies =
        [
            typeof(SimWorld).Assembly,
            typeof(SimRunner).Assembly,
            typeof(SimConnectionListenerFactory).Assembly,
        ];

        foreach (var assembly in runtimeAssemblies)
        {
            var metadata = assembly.GetCustomAttributes<AssemblyMetadataAttribute>().ToArray();
            Assert.Contains(metadata, m => m.Key == "IsAotCompatible" && string.Equals(m.Value, "True", StringComparison.OrdinalIgnoreCase));
            Assert.Contains(metadata, m => m.Key == "IsTrimmable" && string.Equals(m.Value, "True", StringComparison.OrdinalIgnoreCase));

            var report = RuntimeAsyncModeInspector.InspectFile(assembly.Location);
            Assert.True(report.IsAotCompatible, $"{assembly.GetName().Name} should report IsAotCompatible=true");
            Assert.True(report.IsTrimmable, $"{assembly.GetName().Name} should report IsTrimmable=true");
        }
    }

    [Fact]
    public async Task ReportsFL0008_OnDerivedTcsBaseConstructorAndManualResetValueTaskSourceCore()
    {
        const string source = """
            using System.Threading.Tasks;
            using System.Threading.Tasks.Sources;

            public sealed class DerivedTcs : TaskCompletionSource<int>
            {
                public DerivedTcs()
                    : base(TaskCreationOptions.RunContinuationsAsynchronously)
                {
                }

                public DerivedTcs(object state)
                    : base(state, TaskCreationOptions.None)
                {
                }
            }

            public sealed class NonGenericDerivedTcs : TaskCompletionSource
            {
                public NonGenericDerivedTcs()
                    : base(TaskCreationOptions.RunContinuationsAsynchronously | TaskCreationOptions.AttachedToParent)
                {
                }
            }

            public struct CustomValueTaskSource
            {
                private ManualResetValueTaskSourceCore<int> _core;

                public void EnableRca()
                {
                    _core.RunContinuationsAsynchronously = true;
                    _core.RunContinuationsAsynchronously = false;
                }

                public static ManualResetValueTaskSourceCore<string> CreateWithInitializer()
                    => new ManualResetValueTaskSourceCore<string> { RunContinuationsAsynchronously = true };
            }
            """;

        var diagnostics = await AnalyzeAsync(
            source,
            [new RuntimeAsyncHazardAnalyzer()],
            runtimeAsyncOn: true,
            referenceFaultline: true);

        var fl0008 = diagnostics.Where(d => d.Id == RuntimeAsyncHazardAnalyzer.RunContinuationsAsynchronouslyId).ToArray();
        Assert.Equal(4, fl0008.Length);
        Assert.All(fl0008, d => Assert.Equal(DiagnosticSeverity.Info, d.Severity));

        // Production library (no Faultline reference) with runtime-async=on:
        // ManualResetValueTaskSourceCore<T>.RunContinuationsAsynchronously = true is still flagged
        // (not rewritten by Faultline.Rewriter), while TaskCompletionSource subclass base(...) calls
        // are rewritten automatically and therefore not flagged.
        var productionDiagnostics = await AnalyzeAsync(
            source,
            [new RuntimeAsyncHazardAnalyzer()],
            runtimeAsyncOn: true,
            referenceFaultline: false,
            assemblyName: "MyProductionLib");
        var productionFl0008 = productionDiagnostics
            .Where(d => d.Id == RuntimeAsyncHazardAnalyzer.RunContinuationsAsynchronouslyId)
            .ToArray();
        Assert.Equal(2, productionFl0008.Length);
        Assert.All(productionFl0008, d =>
            Assert.Contains("ManualResetValueTaskSourceCore", d.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal));

        // Faultline assembly itself -> never flagged.
        var selfDiagnostics = await AnalyzeAsync(
            source,
            [new RuntimeAsyncHazardAnalyzer()],
            runtimeAsyncOn: true,
            referenceFaultline: true,
            assemblyName: "Faultline");
        Assert.DoesNotContain(selfDiagnostics, d => d.Id == RuntimeAsyncHazardAnalyzer.RunContinuationsAsynchronouslyId);

        // runtime-async=off -> no FL0008.
        var offDiagnostics = await AnalyzeAsync(
            source,
            [new RuntimeAsyncHazardAnalyzer()],
            runtimeAsyncOn: false,
            referenceFaultline: true);
        Assert.DoesNotContain(offDiagnostics, d => d.Id == RuntimeAsyncHazardAnalyzer.RunContinuationsAsynchronouslyId);
    }

    [Fact]
    public async Task ReportsFL0009_OnCustomAsyncMethodBuilder_OnlyWhenRuntimeAsyncOn()
    {
        const string source = """
            using System.Runtime.CompilerServices;
            using System.Threading.Tasks;

            [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder))]
            public readonly struct CustomTaskLike
            {
            }

            public sealed class BuilderDemo
            {
                [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder))]
                public async ValueTask PooledMethodAsync()
                {
                    await Task.Yield();
                }

                public void WithLocalFunction()
                {
                    [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder))]
                    async ValueTask LocalAsync()
                    {
                        await Task.Yield();
                    }

                    _ = LocalAsync();
                }
            }
            """;

        var onDiagnostics = await AnalyzeAsync(
            source,
            [new RuntimeAsyncHazardAnalyzer()],
            runtimeAsyncOn: true,
            referenceFaultline: false);

        var fl0009 = onDiagnostics.Where(d => d.Id == RuntimeAsyncHazardAnalyzer.CustomAsyncMethodBuilderId).ToArray();
        Assert.Equal(3, fl0009.Length);
        Assert.All(fl0009, d =>
        {
            Assert.Equal(DiagnosticSeverity.Info, d.Severity);
            Assert.Contains("PoolingAsyncValueTaskMethodBuilder", d.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        });

        var offDiagnostics = await AnalyzeAsync(
            source,
            [new RuntimeAsyncHazardAnalyzer()],
            runtimeAsyncOn: false,
            referenceFaultline: false);
        Assert.DoesNotContain(offDiagnostics, d => d.Id == RuntimeAsyncHazardAnalyzer.CustomAsyncMethodBuilderId);
    }

    [Fact]
    public async Task ReportsFL0010_OnSyncOverAsyncInsideAsyncCallables_AndIgnoresSyncContexts()
    {
        const string source = """
            using System;
            using System.Threading.Tasks;

            public sealed class SyncOverAsyncDemo
            {
                public async Task BadAsync(Task task, Task<int> taskOfInt, ValueTask valueTask, ValueTask<int> valueTaskOfInt)
                {
                    task.Wait();
                    Task.WaitAll(task);
                    _ = Task.WaitAny(task);
                    _ = taskOfInt.Result;
                    _ = valueTaskOfInt.Result;
                    task.GetAwaiter().GetResult();
                    _ = taskOfInt.GetAwaiter().GetResult();
                    task.ConfigureAwait(false).GetAwaiter().GetResult();
                    valueTask.GetAwaiter().GetResult();
                    _ = valueTaskOfInt.GetAwaiter().GetResult();
                    valueTask.ConfigureAwait(false).GetAwaiter().GetResult();

                    // Nested synchronous lambda & local function cannot use await -> NOT flagged.
                    Action syncLambda = () =>
                    {
                        task.Wait();
                        _ = taskOfInt.Result;
                    };
                    syncLambda();

                    void SyncLocal()
                    {
                        task.GetAwaiter().GetResult();
                    }

                    SyncLocal();
                    await Task.CompletedTask;
                }

                public void WithAsyncNestedCallables(Task task, Task<int> taskOfInt)
                {
                    // Outer synchronous method -> NOT flagged.
                    task.Wait();
                    _ = taskOfInt.Result;
                    task.GetAwaiter().GetResult();

                    // Nested async lambda -> FLAGGED.
                    Func<Task> asyncLambda = async () =>
                    {
                        task.Wait();
                        await Task.CompletedTask;
                    };
                    _ = asyncLambda;

                    // Nested async local function -> FLAGGED.
                    async Task AsyncLocal()
                    {
                        _ = taskOfInt.Result;
                        await Task.CompletedTask;
                    }

                    _ = AsyncLocal();
                }
            }
            """;

        foreach (var runtimeAsyncOn in new[] { false, true })
        {
            var diagnostics = await AnalyzeAsync(
                source,
                [new RuntimeAsyncHazardAnalyzer()],
                runtimeAsyncOn: runtimeAsyncOn,
                referenceFaultline: false);

            var fl0010 = diagnostics.Where(d => d.Id == RuntimeAsyncHazardAnalyzer.SyncOverAsyncId).ToArray();
            Assert.Equal(13, fl0010.Length);
            Assert.All(fl0010, d => Assert.Equal(DiagnosticSeverity.Warning, d.Severity));
        }
    }

    [Fact]
    public async Task ReportsFL0011_OnDynamicCodeAndRuntimeAssemblyLoading_AndAllowsAotSafeCalls()
    {
        const string source = """
            using System;
            using System.IO;
            using System.Linq.Expressions;
            using System.Reflection;
            using System.Reflection.Emit;
            using System.Runtime.Loader;

            public sealed class DynamicCodeDemo
            {
                public void FlaggedCalls(Expression<Func<int>> expr, LambdaExpression lambda, Stream stream)
                {
                    _ = new DynamicMethod("Dyn", typeof(void), Type.EmptyTypes);
                    _ = AssemblyBuilder.DefineDynamicAssembly(new AssemblyName("DynAsm"), AssemblyBuilderAccess.Run);
                    _ = expr.Compile();
                    _ = expr.Compile(preferInterpretation: false);
                    _ = lambda.Compile();
                    _ = Assembly.Load("System.Runtime");
                    _ = Assembly.LoadFrom("plugin.dll");
                    _ = Assembly.LoadFile("plugin.dll");
                    _ = AssemblyLoadContext.Default.LoadFromAssemblyPath("plugin.dll");
                    _ = AssemblyLoadContext.Default.LoadFromStream(stream);
                    _ = AssemblyLoadContext.Default.LoadFromAssemblyName(new AssemblyName("Plugin"));
                    _ = Type.GetType("System.String");
                    _ = Activator.CreateInstance("MyAsm", "MyType");
                    _ = Activator.CreateInstanceFrom("MyAsm.dll", "MyType");
                }

                public void AllowedCalls(Expression<Func<int>> expr, object instance)
                {
                    _ = expr.Compile(preferInterpretation: true);
                    _ = instance.GetType();
                    _ = Activator.CreateInstance<object>();
                    _ = Activator.CreateInstance(typeof(object));
                }
            }
            """;

        var diagnostics = await AnalyzeAsync(
            source,
            [new AotTrimCompatibilityAnalyzer()],
            runtimeAsyncOn: false,
            referenceFaultline: false);

        var fl0011 = diagnostics.Where(d => d.Id == AotTrimCompatibilityAnalyzer.DynamicCodeOrAssemblyLoadId).ToArray();
        Assert.Equal(14, fl0011.Length);
        Assert.All(fl0011, d => Assert.Equal(DiagnosticSeverity.Info, d.Severity));

        // Disabled via FaultlineAnalyzersEnabled=false -> empty.
        var disabled = await AnalyzeAsync(
            source,
            [new AotTrimCompatibilityAnalyzer()],
            runtimeAsyncOn: false,
            referenceFaultline: false,
            globalOptions: new Dictionary<string, string>
            {
                ["build_property.FaultlineAnalyzersEnabled"] = "false",
            });
        Assert.Empty(disabled);
    }

    [Fact]
    public async Task ReportsFL0012_WhenPublishAotOrPublishTrimmedCombinedWithActiveRewriter()
    {
        const string source = "public sealed class App { }";

        // 1. PublishAot + FaultlineRewriterInstalled -> Warning FL0012.
        var aotAndInstalled = await AnalyzeAsync(
            source,
            [new AotTrimCompatibilityAnalyzer()],
            runtimeAsyncOn: false,
            referenceFaultline: false,
            assemblyName: "MyAotApp",
            globalOptions: new Dictionary<string, string>
            {
                ["build_property.PublishAot"] = "true",
                ["build_property.FaultlineRewriterInstalled"] = "true",
            });
        var fl0012Aot = Assert.Single(aotAndInstalled, d => d.Id == AotTrimCompatibilityAnalyzer.PublishAotWithRewriterId);
        Assert.Equal(DiagnosticSeverity.Warning, fl0012Aot.Severity);
        Assert.Contains("PublishAot", fl0012Aot.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        Assert.Contains("MyAotApp", fl0012Aot.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);

        // 2. PublishTrimmed + FaultlineRewriterInstalled -> Warning FL0012.
        var trimmedAndInstalled = await AnalyzeAsync(
            source,
            [new AotTrimCompatibilityAnalyzer()],
            runtimeAsyncOn: false,
            referenceFaultline: false,
            assemblyName: "MyTrimmedApp",
            globalOptions: new Dictionary<string, string>
            {
                ["build_property.PublishTrimmed"] = "true",
                ["build_property.FaultlineRewriterInstalled"] = "true",
            });
        var fl0012Trimmed = Assert.Single(trimmedAndInstalled, d => d.Id == AotTrimCompatibilityAnalyzer.PublishAotWithRewriterId);
        Assert.Contains("PublishTrimmed", fl0012Trimmed.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);

        // 3. Both PublishAot and PublishTrimmed -> combined message.
        var both = await AnalyzeAsync(
            source,
            [new AotTrimCompatibilityAnalyzer()],
            runtimeAsyncOn: false,
            referenceFaultline: false,
            globalOptions: new Dictionary<string, string>
            {
                ["build_property.PublishAot"] = "true",
                ["build_property.PublishTrimmed"] = "true",
                ["build_property.FaultlineRewriterInstalled"] = "true",
            });
        var fl0012Both = Assert.Single(both, d => d.Id == AotTrimCompatibilityAnalyzer.PublishAotWithRewriterId);
        Assert.Contains("PublishAot and PublishTrimmed", fl0012Both.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);

        // 4. PublishAot without rewriter -> no FL0012.
        var aotOnly = await AnalyzeAsync(
            source,
            [new AotTrimCompatibilityAnalyzer()],
            runtimeAsyncOn: false,
            referenceFaultline: false,
            globalOptions: new Dictionary<string, string>
            {
                ["build_property.PublishAot"] = "true",
            });
        Assert.Empty(aotOnly);

        // 5. PublishAot + rewriter installed, but FaultlineRewriteEnabled=false -> no FL0012.
        var rewriteDisabled = await AnalyzeAsync(
            source,
            [new AotTrimCompatibilityAnalyzer()],
            runtimeAsyncOn: false,
            referenceFaultline: false,
            globalOptions: new Dictionary<string, string>
            {
                ["build_property.PublishAot"] = "true",
                ["build_property.FaultlineRewriterInstalled"] = "true",
                ["build_property.FaultlineRewriteEnabled"] = "false",
            });
        Assert.Empty(rewriteDisabled);

        // 6. FaultlineAnalyzersEnabled=false -> no FL0012.
        var analyzersDisabled = await AnalyzeAsync(
            source,
            [new AotTrimCompatibilityAnalyzer()],
            runtimeAsyncOn: false,
            referenceFaultline: false,
            globalOptions: new Dictionary<string, string>
            {
                ["build_property.PublishAot"] = "true",
                ["build_property.FaultlineRewriterInstalled"] = "true",
                ["build_property.FaultlineAnalyzersEnabled"] = "false",
            });
        Assert.Empty(analyzersDisabled);

        // 7. PublishAot/PublishTrimmed + FaultlineRewriteAssemblies (e.g. from Directory.Build.props)
        //    WITHOUT FaultlineRewriterInstalled -> no FL0012 (rewriter is not installed on this project).
        var sharedDirectoryProps = await AnalyzeAsync(
            source,
            [new AotTrimCompatibilityAnalyzer()],
            runtimeAsyncOn: false,
            referenceFaultline: false,
            assemblyName: "MyAotApp",
            globalOptions: new Dictionary<string, string>
            {
                ["build_property.PublishAot"] = "true",
                ["build_property.PublishTrimmed"] = "true",
                ["build_property.FaultlineRewriteAssemblies"] = "MyCoreLib;MyAotApp",
            });
        Assert.Empty(sharedDirectoryProps);
    }

    [Fact]
    public void RuntimeAsyncModeInspector_AndCliInspect_DetectMixedModeCustomBuildersAndAotMetadata()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"faultline-aot-inspect-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);

        try
        {
            var mixedDll = CreateSyntheticMixedAssembly(Path.Combine(tempDir, "MixedAotLib.dll"));
            var report = RuntimeAsyncModeInspector.InspectFile(mixedDll);

            Assert.Equal(RuntimeAsyncMode.RuntimeAsync, report.Mode);
            Assert.True(report.HasMixedAsyncModes);
            Assert.Equal(1, report.RuntimeAsyncMethodCount);
            Assert.Equal(1, report.StateMachineMethodCount);
            Assert.Equal(2, report.CustomAsyncMethodBuilderCount);
            Assert.True(report.IsAotCompatible);
            Assert.True(report.IsTrimmable);

            using var inspectOut = new StringWriter();
            using var inspectErr = new StringWriter();
            Assert.Equal(0, FaultlineCli.Run(["inspect", mixedDll], inspectOut, inspectErr));

            var text = inspectOut.ToString();
            Assert.Contains("Async mode: RuntimeAsync [mixed-mode]", text, StringComparison.Ordinal);
            Assert.Contains("custom-builders=2", text, StringComparison.Ordinal);
            Assert.Contains("IsAotCompatible=True, IsTrimmable=True", text, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void AuditCommand_ReportsFL0010AndFL0011()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"faultline-audit-aot-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);

        try
        {
            var file = Path.Combine(tempDir, "Hazards.cs");
            File.WriteAllText(file, """
                using System;
                using System.Threading.Tasks;

                public sealed class Hazards
                {
                    public async Task RunAsync(Task t)
                    {
                        t.Wait();
                        _ = Type.GetType("System.String");
                        await Task.CompletedTask;
                    }
                }
                """);

            using var stdout = new StringWriter();
            using var stderr = new StringWriter();
            Assert.Equal(1, FaultlineCli.Run(["audit", file], stdout, stderr));

            var text = stdout.ToString();
            Assert.Contains("[FL0010]", text, StringComparison.Ordinal);
            Assert.Contains("[FL0011]", text, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    private static string CreateSyntheticMixedAssembly(string outputPath)
    {
        var assembly = new AssemblyDefinition("MixedAotLib", new Version(1, 0, 0, 0));
        var module = new ModuleDefinition("MixedAotLib.dll", KnownCorLibs.SystemRuntime_v8_0_0_0);
        assembly.Modules.Add(module);

        var importer = module.DefaultImporter;
        var corlib = module.CorLibTypeFactory;

        AddAssemblyMetadata(assembly, importer, corlib, "IsAotCompatible", "True");
        AddAssemblyMetadata(assembly, importer, corlib, "IsTrimmable", "True");

        var builderAttrType = new TypeReference(
            corlib.CorLibScope,
            "System.Runtime.CompilerServices",
            "AsyncMethodBuilderAttribute");
        var typeSig = new TypeReference(corlib.CorLibScope, "System", "Type").ToTypeSignature(isValueType: false);
        var builderCtor = (ICustomAttributeType)importer.ImportMethod(
            new MemberReference(builderAttrType, ".ctor", MethodSignature.CreateInstance(corlib.Void, [typeSig])));

        var type = new TypeDefinition(
            "MixedAotLib",
            "CustomTask",
            AsmTypeAttributes.Public | AsmTypeAttributes.Class,
            corlib.Object.Type);
        var typeBuilderSig = new CustomAttributeSignature();
        typeBuilderSig.FixedArguments.Add(new CustomAttributeArgument(typeSig, corlib.Object));
        type.CustomAttributes.Add(new CustomAttribute(builderCtor, typeBuilderSig));
        module.TopLevelTypes.Add(type);

        // Method 1: .NET 11 runtime-async method
        var raMethod = new MethodDefinition(
            "RuntimeAsyncMethod",
            AsmMethodAttributes.Public | AsmMethodAttributes.Static,
            MethodSignature.CreateStatic(corlib.Void));
        raMethod.ImplAttributes |= RuntimeAsyncFlag;
        type.Methods.Add(raMethod);

        // Method 2: classic state-machine fallback with [AsyncMethodBuilder]
        var smMethod = new MethodDefinition(
            "StateMachineFallbackMethod",
            AsmMethodAttributes.Public | AsmMethodAttributes.Static,
            MethodSignature.CreateStatic(corlib.Void));
        var smAttrType = new TypeReference(
            corlib.CorLibScope,
            "System.Runtime.CompilerServices",
            "AsyncStateMachineAttribute");
        var smCtor = (ICustomAttributeType)importer.ImportMethod(
            new MemberReference(smAttrType, ".ctor", MethodSignature.CreateInstance(corlib.Void, [typeSig])));
        var smSig = new CustomAttributeSignature();
        smSig.FixedArguments.Add(new CustomAttributeArgument(typeSig, corlib.Object));
        smMethod.CustomAttributes.Add(new CustomAttribute(smCtor, smSig));

        var methodBuilderSig = new CustomAttributeSignature();
        methodBuilderSig.FixedArguments.Add(new CustomAttributeArgument(typeSig, corlib.Object));
        smMethod.CustomAttributes.Add(new CustomAttribute(builderCtor, methodBuilderSig));
        type.Methods.Add(smMethod);

        module.Write(outputPath);
        return outputPath;
    }

    private static void AddAssemblyMetadata(
        AssemblyDefinition assembly,
        ReferenceImporter importer,
        CorLibTypeFactory corlib,
        string key,
        string value)
    {
        var attrType = new TypeReference(
            corlib.CorLibScope,
            "System.Reflection",
            "AssemblyMetadataAttribute");
        var ctor = (ICustomAttributeType)importer.ImportMethod(
            new MemberReference(attrType, ".ctor", MethodSignature.CreateInstance(corlib.Void, [corlib.String, corlib.String])));
        var sig = new CustomAttributeSignature();
        sig.FixedArguments.Add(new CustomAttributeArgument(corlib.String, (Utf8String)key));
        sig.FixedArguments.Add(new CustomAttributeArgument(corlib.String, (Utf8String)value));
        assembly.CustomAttributes.Add(new CustomAttribute(ctor, sig));
    }

    private static async Task<ImmutableArray<Diagnostic>> AnalyzeAsync(
        string source,
        ImmutableArray<DiagnosticAnalyzer> analyzers,
        bool runtimeAsyncOn,
        bool referenceFaultline,
        string assemblyName = "AotAnalyzerTestAssembly",
        IReadOnlyDictionary<string, string>? globalOptions = null)
    {
        var parseOptions = runtimeAsyncOn
            ? CSharpParseOptions.Default.WithFeatures([new KeyValuePair<string, string>("runtime-async", "on")])
            : CSharpParseOptions.Default.WithFeatures([new KeyValuePair<string, string>("runtime-async", "off")]);

        var syntaxTree = CSharpSyntaxTree.ParseText(source, parseOptions);
        var references = GetCoreMetadataReferences();
        if (referenceFaultline)
        {
            references.Add(MetadataReference.CreateFromFile(typeof(SimWorld).Assembly.Location));
        }

        var compilation = CSharpCompilation.Create(
            assemblyName,
            [syntaxTree],
            references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        var analyzerOptions = new AnalyzerOptions(
            ImmutableArray<AdditionalText>.Empty,
            new DictionaryOptionsProvider(globalOptions ?? new Dictionary<string, string>()));
        var withAnalyzers = compilation.WithAnalyzers(analyzers, analyzerOptions);
        return await withAnalyzers.GetAnalyzerDiagnosticsAsync();
    }

    private static List<MetadataReference> GetCoreMetadataReferences()
    {
        var tpa = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries);

        return tpa
            .Where(p => Path.GetFileName(p).StartsWith("System.", StringComparison.OrdinalIgnoreCase)
                || Path.GetFileName(p).Equals("mscorlib.dll", StringComparison.OrdinalIgnoreCase)
                || Path.GetFileName(p).Equals("netstandard.dll", StringComparison.OrdinalIgnoreCase))
            .Select(p => (MetadataReference)MetadataReference.CreateFromFile(p))
            .ToList();
    }

    private sealed class DictionaryOptionsProvider(IReadOnlyDictionary<string, string> globalValues)
        : AnalyzerConfigOptionsProvider
    {
        private readonly AnalyzerConfigOptions _globalOptions = new DictionaryOptions(globalValues);
        private static readonly AnalyzerConfigOptions Empty = new DictionaryOptions(new Dictionary<string, string>());

        public override AnalyzerConfigOptions GlobalOptions => _globalOptions;

        public override AnalyzerConfigOptions GetOptions(SyntaxTree tree) => Empty;

        public override AnalyzerConfigOptions GetOptions(AdditionalText textFile) => Empty;
    }

    private sealed class DictionaryOptions(IReadOnlyDictionary<string, string> values)
        : AnalyzerConfigOptions
    {
        public override bool TryGetValue(string key, out string value) => values.TryGetValue(key, out value!);
    }
}
