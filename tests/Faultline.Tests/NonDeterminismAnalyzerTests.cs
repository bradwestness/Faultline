using System.Collections.Immutable;
using Faultline.Analyzers;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Faultline.Tests;

public sealed class NonDeterminismAnalyzerTests
{
    [Fact]
    public async Task ReportsFL0001_OnNewThread()
    {
        const string source = """
            using System.Threading;
            public class Demo
            {
                public void Run() => _ = new Thread(() => { });
            }
            """;

        var diagnostics = await AnalyzeAsync(source);
        Assert.Contains(diagnostics, d => d.Id == NonDeterminismAnalyzer.NewThreadId);
    }

    [Fact]
    public async Task ReportsFL0002_OnParallelForAndAsParallel()
    {
        const string source = """
            using System.Linq;
            using System.Threading.Tasks;
            public class Demo
            {
                public void Run(int[] items)
                {
                    Parallel.For(0, 10, _ => { });
                    _ = items.AsParallel().ToArray();
                }
            }
            """;

        var diagnostics = await AnalyzeAsync(source);
        Assert.Equal(2, diagnostics.Count(d => d.Id == NonDeterminismAnalyzer.ParallelExecutionId));
    }

    [Fact]
    public async Task ReportsFL0003_OnThreadSleep()
    {
        const string source = """
            using System.Threading;
            public class Demo
            {
                public void Run() => Thread.Sleep(10);
            }
            """;

        var diagnostics = await AnalyzeAsync(source);
        Assert.Contains(diagnostics, d => d.Id == NonDeterminismAnalyzer.ThreadSleepId);
    }

    [Fact]
    public async Task ReportsFL0004_OnDllImport()
    {
        const string source = """
            using System.Runtime.InteropServices;
            public static class Native
            {
                [DllImport("libc")]
                public static extern int getpid();
            }
            """;

        var diagnostics = await AnalyzeAsync(source);
        Assert.Contains(diagnostics, d => d.Id == NonDeterminismAnalyzer.NativeInteropId);
    }

    [Fact]
    public async Task ReportsFL0005_OnUnsafeBlock()
    {
        const string source = """
            public class Demo
            {
                public void Run()
                {
                    unsafe
                    {
                        int x = 1;
                        _ = &x;
                    }
                }
            }
            """;

        var diagnostics = await AnalyzeAsync(source, allowUnsafe: true);
        var fl0005 = Assert.Single(diagnostics, d => d.Id == NonDeterminismAnalyzer.UnsafeCodeId);
        Assert.Equal(DiagnosticSeverity.Info, fl0005.Severity);
    }

    [Fact]
    public async Task ReportsFL0006_OnGcCollectAndFinalizer()
    {
        const string source = """
            using System;
            public class Demo
            {
                ~Demo() { }
                public void Run() => GC.Collect();
            }
            """;

        var diagnostics = await AnalyzeAsync(source);
        Assert.Equal(2, diagnostics.Count(d => d.Id == NonDeterminismAnalyzer.GarbageCollectorId));
    }

    [Fact]
    public async Task ReportsFL0007_OnConfigureAwaitFalse_ButAllowsConfigureAwaitTrue()
    {
        const string source = """
            using System;
            using System.Collections.Generic;
            using System.Threading;
            using System.Threading.Tasks;
            public class Demo
            {
                public async Task RunAsync(
                    Task<int> taskOfInt,
                    ValueTask valueTask,
                    ValueTask<int> valueTaskOfInt,
                    IAsyncEnumerable<int> stream,
                    IAsyncDisposable disposable,
                    CancellationToken ct,
                    bool flag)
                {
                    await Task.CompletedTask.ConfigureAwait(false);
                    await taskOfInt.ConfigureAwait(false);
                    await valueTask.ConfigureAwait(false);
                    await valueTaskOfInt.ConfigureAwait(false);
                    await foreach (var _ in stream.ConfigureAwait(false)) { }
                    await foreach (var _ in stream.WithCancellation(ct).ConfigureAwait(false)) { }
                    await disposable.ConfigureAwait(false);
                    await Task.CompletedTask.ConfigureAwait(ConfigureAwaitOptions.None);
                    await Task.CompletedTask.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                    await taskOfInt.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);

                    // Allowed calls:
                    await Task.CompletedTask.ConfigureAwait(true);
                    await Task.CompletedTask.ConfigureAwait(ConfigureAwaitOptions.ContinueOnCapturedContext);
                    await Task.CompletedTask.ConfigureAwait(ConfigureAwaitOptions.ContinueOnCapturedContext | ConfigureAwaitOptions.SuppressThrowing);
                    await Task.CompletedTask.ConfigureAwait(flag);
                }
            }
            """;

        var diagnostics = await AnalyzeAsync(source);
        var fl0007 = diagnostics.Where(d => d.Id == NonDeterminismAnalyzer.ConfigureAwaitFalseId).ToArray();
        Assert.Equal(10, fl0007.Length);
        Assert.All(fl0007, d => Assert.Equal(DiagnosticSeverity.Info, d.Severity));
    }

    [Fact]
    public async Task DoesNotReportFL0007_OnNonBclConfigureAwaitLookalike()
    {
        const string source = """
            public sealed class Lookalike
            {
                public Lookalike ConfigureAwait(bool b) => this;
            }

            public static class Demo
            {
                public static void Run() => _ = new Lookalike().ConfigureAwait(false);
            }
            """;

        var diagnostics = await AnalyzeAsync(source);
        Assert.DoesNotContain(diagnostics, d => d.Id == NonDeterminismAnalyzer.ConfigureAwaitFalseId);
    }

    [Fact]
    public async Task SuppressesFL0007_WhenAssemblyIsListedInFaultlineRewriteAssemblies()
    {
        const string source = """
            using System.Threading.Tasks;
            public class Demo
            {
                public async Task RunAsync()
                {
                    await Task.CompletedTask.ConfigureAwait(false);
                    await Task.CompletedTask.ConfigureAwait(ConfigureAwaitOptions.None);
                }
            }
            """;

        // Assembly listed (with .dll suffix and different casing) -> FL0007 suppressed.
        var rewritten = await AnalyzeAsync(
            source,
            assemblyName: "MyApp.Core",
            globalOptions: new Dictionary<string, string>
            {
                ["build_property.FaultlineRewriteAssemblies"] = "Other.Lib; myapp.core.dll",
            });
        Assert.DoesNotContain(rewritten, d => d.Id == NonDeterminismAnalyzer.ConfigureAwaitFalseId);

        // Assembly listed, but FaultlineRewriteEnabled=false -> FL0007 still reported.
        var rewriteDisabled = await AnalyzeAsync(
            source,
            assemblyName: "MyApp.Core",
            globalOptions: new Dictionary<string, string>
            {
                ["build_property.FaultlineRewriteEnabled"] = "false",
                ["build_property.FaultlineRewriteAssemblies"] = "MyApp.Core",
            });
        Assert.Equal(2, rewriteDisabled.Count(d => d.Id == NonDeterminismAnalyzer.ConfigureAwaitFalseId));

        // Different assembly listed -> FL0007 still reported.
        var notListed = await AnalyzeAsync(
            source,
            assemblyName: "MyApp.Tests",
            globalOptions: new Dictionary<string, string>
            {
                ["build_property.FaultlineRewriteAssemblies"] = "MyApp.Core",
            });
        Assert.Equal(2, notListed.Count(d => d.Id == NonDeterminismAnalyzer.ConfigureAwaitFalseId));
    }

    [Fact]
    public async Task SuppressesAllDiagnostics_WhenFaultlineAnalyzersEnabledIsFalse()
    {
        const string source = """
            using System.Threading;
            using System.Threading.Tasks;
            public class Demo
            {
                public async Task RunAsync()
                {
                    _ = new Thread(() => { });
                    Parallel.For(0, 4, _ => { });
                    Thread.Sleep(1);
                    await Task.CompletedTask.ConfigureAwait(false);
                    _ = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                }
            }
            """;

        var disabledOptions = new Dictionary<string, string>
        {
            ["build_property.FaultlineAnalyzersEnabled"] = "false",
        };

        var nonDetDiagnostics = await AnalyzeAsync(source, globalOptions: disabledOptions);
        Assert.Empty(nonDetDiagnostics);

        var runtimeAsyncDiagnostics = await AnalyzeRuntimeAsyncHazardAsync(
            source,
            runtimeAsyncOn: true,
            referenceFaultline: true,
            globalOptions: disabledOptions);
        Assert.Empty(runtimeAsyncDiagnostics);
    }

    [Fact]
    public async Task ReportsNoDiagnostics_OnCleanAsyncCode()
    {
        const string source = """
            using System;
            using System.Threading.Tasks;
            public class CleanService
            {
                public async Task<Guid> ExecuteAsync()
                {
                    await Task.Delay(TimeSpan.FromSeconds(1));
                    return await Task.Run(() => Guid.NewGuid());
                }
            }
            """;

        var diagnostics = await AnalyzeAsync(source);
        Assert.Empty(diagnostics);
    }

    [Fact]
    public async Task ReportsFL0008_OnTaskCompletionSourceRca_InRuntimeAsyncTestAssembly()
    {
        const string source = """
            using System.Threading.Tasks;
            public class SimTestHelper
            {
                public void Run()
                {
                    _ = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    _ = new TaskCompletionSource<int>("state", TaskCreationOptions.RunContinuationsAsynchronously | TaskCreationOptions.AttachedToParent);
                    _ = new TaskCompletionSource();
                    _ = new TaskCompletionSource<int>(TaskCreationOptions.None);
                    _ = new object();
                }
            }
            """;

        var diagnostics = await AnalyzeRuntimeAsyncHazardAsync(
            source,
            runtimeAsyncOn: true,
            referenceFaultline: true);

        Assert.Equal(2, diagnostics.Length);
        Assert.All(diagnostics, d =>
        {
            Assert.Equal(RuntimeAsyncHazardAnalyzer.RunContinuationsAsynchronouslyId, d.Id);
            Assert.Equal(DiagnosticSeverity.Info, d.Severity);
        });
    }

    [Fact]
    public async Task DoesNotReportFL0008_WhenRuntimeAsyncOffOrWithoutFaultlineReference()
    {
        const string source = """
            using System.Threading.Tasks;
            public class ProductionOrNet10Helper
            {
                public void Run()
                {
                    _ = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    _ = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
                }
            }
            """;

        // 1. runtime-async=off with Faultline reference -> no FL0008.
        var offDiagnostics = await AnalyzeRuntimeAsyncHazardAsync(
            source,
            runtimeAsyncOn: false,
            referenceFaultline: true);
        Assert.Empty(offDiagnostics);

        // 2. runtime-async=on without Faultline reference (production library) -> no FL0008.
        var prodDiagnostics = await AnalyzeRuntimeAsyncHazardAsync(
            source,
            runtimeAsyncOn: true,
            referenceFaultline: false);
        Assert.Empty(prodDiagnostics);

        // 3. Compilation named "Faultline" itself -> no FL0008.
        var selfDiagnostics = await AnalyzeRuntimeAsyncHazardAsync(
            source,
            runtimeAsyncOn: true,
            referenceFaultline: true,
            assemblyName: "Faultline");
        Assert.Empty(selfDiagnostics);
    }

    private static async Task<ImmutableArray<Diagnostic>> AnalyzeRuntimeAsyncHazardAsync(
        string source,
        bool runtimeAsyncOn,
        bool referenceFaultline,
        string assemblyName = "AnalyzerTestAssembly",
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

        var analyzerOptions = CreateAnalyzerOptions(globalOptions);
        var withAnalyzers = compilation.WithAnalyzers([new RuntimeAsyncHazardAnalyzer()], analyzerOptions);
        return await withAnalyzers.GetAnalyzerDiagnosticsAsync();
    }

    private static async Task<ImmutableArray<Diagnostic>> AnalyzeAsync(
        string source,
        bool allowUnsafe = false,
        string assemblyName = "AnalyzerTestAssembly",
        IReadOnlyDictionary<string, string>? globalOptions = null)
    {
        var syntaxTree = CSharpSyntaxTree.ParseText(source);
        var references = GetCoreMetadataReferences();

        var compilation = CSharpCompilation.Create(
            assemblyName,
            [syntaxTree],
            references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, allowUnsafe: allowUnsafe));

        var analyzerOptions = CreateAnalyzerOptions(globalOptions);
        var withAnalyzers = compilation.WithAnalyzers([new NonDeterminismAnalyzer()], analyzerOptions);
        return await withAnalyzers.GetAnalyzerDiagnosticsAsync();
    }

    private static AnalyzerOptions CreateAnalyzerOptions(IReadOnlyDictionary<string, string>? globalOptions)
    {
        return new AnalyzerOptions(
            ImmutableArray<AdditionalText>.Empty,
            new DictionaryAnalyzerConfigOptionsProvider(globalOptions ?? new Dictionary<string, string>()));
    }

    private sealed class DictionaryAnalyzerConfigOptionsProvider(IReadOnlyDictionary<string, string> globalValues)
        : AnalyzerConfigOptionsProvider
    {
        private readonly AnalyzerConfigOptions _globalOptions = new DictionaryAnalyzerConfigOptions(globalValues);
        private static readonly AnalyzerConfigOptions Empty = new DictionaryAnalyzerConfigOptions(new Dictionary<string, string>());

        public override AnalyzerConfigOptions GlobalOptions => _globalOptions;

        public override AnalyzerConfigOptions GetOptions(SyntaxTree tree) => Empty;

        public override AnalyzerConfigOptions GetOptions(AdditionalText textFile) => Empty;
    }

    private sealed class DictionaryAnalyzerConfigOptions(IReadOnlyDictionary<string, string> values)
        : AnalyzerConfigOptions
    {
        public override bool TryGetValue(string key, out string value) => values.TryGetValue(key, out value!);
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
}
