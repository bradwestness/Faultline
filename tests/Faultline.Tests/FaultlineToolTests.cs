using Faultline.Tool;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Faultline.Tests;

public sealed class FaultlineToolTests
{
    [Fact]
    public void HelpAndErrorPaths_ReturnExpectedExitCodes()
    {
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();

        Assert.Equal(0, FaultlineCli.Run([], stdout, stderr));
        Assert.Equal(0, FaultlineCli.Run(["--help"], stdout, stderr));
        Assert.Contains("dotnet fl audit", stdout.ToString(), StringComparison.Ordinal);

        Assert.Equal(2, FaultlineCli.Run(["unknown-cmd"], stdout, stderr));
        Assert.Equal(2, FaultlineCli.Run(["audit"], stdout, stderr));
        Assert.Equal(2, FaultlineCli.Run(["inspect"], stdout, stderr));
        Assert.Equal(2, FaultlineCli.Run(["audit", "/nonexistent/path/xyz"], stdout, stderr));
        Assert.Equal(2, FaultlineCli.Run(["inspect", "/nonexistent/file.dll"], stdout, stderr));
        Assert.Equal(2, FaultlineCli.Run(["rewrite"], stdout, stderr));
    }

    [Fact]
    public void AuditCommand_DetectsEscapesInTextAndJson_AndPassesOnCleanCode()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"faultline-audit-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var cleanFile = Path.Combine(tempDir, "Clean.cs");
            File.WriteAllText(cleanFile, """
                using System;
                using System.Threading.Tasks;
                public class Clean
                {
                    public Task GoAsync() => Task.Delay(TimeSpan.FromSeconds(1));
                }
                """);

            // Ensure /obj/ build artifacts are ignored by directory audit.
            var objDir = Path.Combine(tempDir, "obj");
            Directory.CreateDirectory(objDir);
            File.WriteAllText(Path.Combine(objDir, "Ignored.cs"), "using System.Threading; public class Ignored { void X() => Thread.Sleep(1); }");

            using var cleanOut = new StringWriter();
            using var cleanErr = new StringWriter();
            Assert.Equal(0, FaultlineCli.Run(["audit", tempDir], cleanOut, cleanErr));
            Assert.Contains("PASS:", cleanOut.ToString(), StringComparison.Ordinal);
            Assert.Equal(0, FaultlineCli.Run(["audit", cleanFile], cleanOut, cleanErr));

            var dirtyFile = Path.Combine(tempDir, "Dirty.cs");
            File.WriteAllText(dirtyFile, """
                using System.Threading;
                public class Dirty
                {
                    public void Bad()
                    {
                        _ = new Thread(() => { });
                        Thread.Sleep(5);
                    }
                }
                """);

            using var textOut = new StringWriter();
            using var textErr = new StringWriter();
            Assert.Equal(1, FaultlineCli.Run(["audit", tempDir], textOut, textErr));
            Assert.Contains("FL0001", textOut.ToString(), StringComparison.Ordinal);
            Assert.Contains("FL0003", textOut.ToString(), StringComparison.Ordinal);

            using var jsonOut = new StringWriter();
            using var jsonErr = new StringWriter();
            Assert.Equal(1, FaultlineCli.Run(["audit", tempDir, "--format", "json"], jsonOut, jsonErr));
            Assert.Contains("\"RuleId\":\"FL0001\"", jsonOut.ToString(), StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void InspectCommand_ReportsInterceptableCallSitesWithoutModifyingAssembly()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"faultline-inspect-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            const string source = """
                using System;
                using System.Threading.Tasks;
                public static class Probe
                {
                    public static async Task<Guid> RunAsync()
                    {
                        await Task.Delay(10);
                        _ = DateTime.UtcNow;
                        return await Task.Run(() => Guid.NewGuid());
                    }
                }
                """;

            var tpa = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
                .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
                .Where(p => Path.GetFileName(p).StartsWith("System.", StringComparison.OrdinalIgnoreCase))
                .Select(p => (MetadataReference)MetadataReference.CreateFromFile(p))
                .ToArray();

            var compilation = CSharpCompilation.Create(
                "Probe",
                [CSharpSyntaxTree.ParseText(source)],
                tpa,
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

            var dllPath = Path.Combine(tempDir, "Probe.dll");
            Assert.True(compilation.Emit(dllPath).Success);

            using var stdout = new StringWriter();
            using var stderr = new StringWriter();
            Assert.Equal(0, FaultlineCli.Run(["inspect", dllPath], stdout, stderr));

            var text = stdout.ToString();
            Assert.Contains("System.DateTime.get_UtcNow => Faultline.Interception.SimTimeHooks.GetUtcNow", text, StringComparison.Ordinal);
            Assert.Contains("System.Guid.NewGuid => Faultline.Interception.SimRandomHooks.NewGuid", text, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void AuditCommand_WithAssembliesDirectory_ReportsVendorWallTimeHintsAndSkipsRewritten()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"faultline-vendor-audit-{Guid.NewGuid():N}");
        var srcDir = Path.Combine(tempDir, "src");
        var binDir = Path.Combine(tempDir, "bin");
        Directory.CreateDirectory(srcDir);
        Directory.CreateDirectory(binDir);
        try
        {
            File.WriteAllText(Path.Combine(srcDir, "Clean.cs"), "public sealed class Clean { }");

            const string vendorSource = """
                using System;
                using System.Threading;
                using System.Threading.Tasks;
                public static class FakeVendorCache
                {
                    public static bool IsLogicallyExpired(DateTimeOffset expiresAt) => DateTimeOffset.UtcNow >= expiresAt;
                    public static Task<int> JoinAsync(Task<int> t, CancellationToken ct) => t.WaitAsync(ct);
                }
                """;

            var tpa = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
                .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
                .Where(p => Path.GetFileName(p).StartsWith("System.", StringComparison.OrdinalIgnoreCase))
                .Select(p => (MetadataReference)MetadataReference.CreateFromFile(p))
                .ToArray();

            var vendorComp = CSharpCompilation.Create(
                "VendorCacheLib",
                [CSharpSyntaxTree.ParseText(vendorSource)],
                tpa,
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

            var vendorDll = Path.Combine(binDir, "VendorCacheLib.dll");
            Assert.True(vendorComp.Emit(vendorDll).Success);

            // Also place a non-PE dummy .dll and an excluded System.*.dll to verify graceful filtering.
            File.WriteAllBytes(Path.Combine(binDir, "NativeStub.dll"), [0xDE, 0xAD, 0xBE, 0xEF]);
            File.Copy(vendorDll, Path.Combine(binDir, "System.FakeExcluded.dll"));

            // InspectCommand also detects generic declaring type calls like Task<int>.WaitAsync(CancellationToken).
            using var inspectOut = new StringWriter();
            using var inspectErr = new StringWriter();
            Assert.Equal(0, FaultlineCli.Run(["inspect", vendorDll], inspectOut, inspectErr));
            Assert.Contains("System.Threading.Tasks.Task`1.WaitAsync => Faultline.Interception.SimTimeHooks.WaitAsync", inspectOut.ToString(), StringComparison.Ordinal);

            // Audit with --assemblies reports VendorCacheLib in both text and json while keeping exit code 0 for clean source.
            using var textOut = new StringWriter();
            using var textErr = new StringWriter();
            Assert.Equal(0, FaultlineCli.Run(["audit", srcDir, "--assemblies", binDir], textOut, textErr));
            var textReport = textOut.ToString();
            Assert.Contains("VendorCacheLib.dll", textReport, StringComparison.Ordinal);
            Assert.Contains("System.DateTimeOffset.get_UtcNow", textReport, StringComparison.Ordinal);
            Assert.Contains("<FaultlineRewriteAssemblies>", textReport, StringComparison.Ordinal);
            Assert.DoesNotContain("System.FakeExcluded.dll", textReport, StringComparison.Ordinal);

            using var jsonOut = new StringWriter();
            using var jsonErr = new StringWriter();
            Assert.Equal(0, FaultlineCli.Run(["audit", srcDir, "--format", "json", "--assemblies", binDir], jsonOut, jsonErr));
            Assert.Contains("\"AssemblyName\":\"VendorCacheLib\"", jsonOut.ToString(), StringComparison.Ordinal);

            // Nonexistent assemblies directory returns exit code 2.
            using var missingOut = new StringWriter();
            using var missingErr = new StringWriter();
            Assert.Equal(2, FaultlineCli.Run(["audit", srcDir, "--assemblies", Path.Combine(tempDir, "missing")], missingOut, missingErr));

            // Once rewritten, VendorCacheLib is no longer flagged as a wall-time vendor hint.
            var rewriter = new Faultline.Rewriter.AssemblyRewriter();
            var faultlineDll = typeof(SimWorld).Assembly.Location;
            var rewriteResult = rewriter.RewriteFile(vendorDll, faultlineDll);
            Assert.False(rewriteResult.Skipped);
            Assert.True(rewriteResult.RewrittenCallCount >= 2);

            using var afterOut = new StringWriter();
            using var afterErr = new StringWriter();
            Assert.Equal(0, FaultlineCli.Run(["audit", srcDir, "--assemblies", binDir], afterOut, afterErr));
            Assert.DoesNotContain("VendorCacheLib.dll", afterOut.ToString(), StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void AuditWithAssemblies_ScansMicrosoftExtensionsAndReportsSeededRandomHints()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"faultline-ms-ext-audit-{Guid.NewGuid():N}");
        var srcDir = Path.Combine(tempDir, "src");
        var binDir = Path.Combine(tempDir, "bin");
        Directory.CreateDirectory(srcDir);
        Directory.CreateDirectory(binDir);

        try
        {
            File.WriteAllText(Path.Combine(srcDir, "Clean.cs"), "public sealed class Clean { }");

            var tpa = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
                .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
                .Where(p => Path.GetFileName(p).StartsWith("System.", StringComparison.OrdinalIgnoreCase))
                .Select(p => (MetadataReference)MetadataReference.CreateFromFile(p))
                .ToArray();

            const string msExtSource = """
                using System;
                public static class FakeMemoryCache
                {
                    public static DateTime Now() => DateTime.UtcNow;
                }
                """;

            const string seededOnlySource = """
                using System;
                public static class FakeThreadLocalRng
                {
                    public static Random Create(int seed) => new Random(seed);
                }
                """;

            var msExtComp = CSharpCompilation.Create(
                "Microsoft.Extensions.Caching.FakeMemory",
                [CSharpSyntaxTree.ParseText(msExtSource)],
                tpa,
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
            var msExtDll = Path.Combine(binDir, "Microsoft.Extensions.Caching.FakeMemory.dll");
            Assert.True(msExtComp.Emit(msExtDll).Success);

            // Test-host / compiler Microsoft.* assemblies must remain excluded.
            File.Copy(msExtDll, Path.Combine(binDir, "Microsoft.TestPlatform.FakeExcluded.dll"));
            File.Copy(msExtDll, Path.Combine(binDir, "Microsoft.CodeAnalysis.FakeExcluded.dll"));

            var seededComp = CSharpCompilation.Create(
                "SeededRngVendor",
                [CSharpSyntaxTree.ParseText(seededOnlySource)],
                tpa,
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
            var seededDll = Path.Combine(binDir, "SeededRngVendor.dll");
            Assert.True(seededComp.Emit(seededDll).Success);

            using var textOut = new StringWriter();
            using var textErr = new StringWriter();
            Assert.Equal(0, FaultlineCli.Run(["audit", srcDir, "--assemblies", binDir], textOut, textErr));

            var report = textOut.ToString();
            Assert.Contains("Microsoft.Extensions.Caching.FakeMemory.dll", report, StringComparison.Ordinal);
            Assert.Contains("System.DateTime.get_UtcNow", report, StringComparison.Ordinal);
            Assert.DoesNotContain("Microsoft.TestPlatform.FakeExcluded.dll", report, StringComparison.Ordinal);
            Assert.DoesNotContain("Microsoft.CodeAnalysis.FakeExcluded.dll", report, StringComparison.Ordinal);

            Assert.Contains("SeededRngVendor.dll", report, StringComparison.Ordinal);
            Assert.Contains("<FaultlineRewriteSeededRandom>true</FaultlineRewriteSeededRandom>", report, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void InspectCommand_WithUncoveredFlag_ReportsUncoveredEscapeCallsAndCleanAssemblies()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"faultline-uncovered-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            const string sourceWithEscapes = """
                using System;
                using System.Threading;
                using System.Threading.Tasks;
                public static class UncoveredProbe
                {
                    public static async Task RunAsync()
                    {
                        await Task.Delay(10);
                        Thread.Sleep(5);
                        _ = new Random(123);
                    }
                }
                """;

            const string cleanSource = """
                using System;
                using System.Threading.Tasks;
                public static class CleanProbe
                {
                    public static async Task<Guid> RunAsync()
                    {
                        await Task.Delay(10);
                        return Guid.NewGuid();
                    }
                }
                """;

            var tpa = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
                .Split(Path.PathSeparator)
                .Select(p => MetadataReference.CreateFromFile(p))
                .ToArray();

            var dirtyDll = Path.Combine(tempDir, "UncoveredProbe.dll");
            var dirtyComp = CSharpCompilation.Create(
                "UncoveredProbe",
                [CSharpSyntaxTree.ParseText(sourceWithEscapes)],
                tpa,
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
            Assert.True(dirtyComp.Emit(dirtyDll).Success);

            var cleanDll = Path.Combine(tempDir, "CleanProbe.dll");
            var cleanComp = CSharpCompilation.Create(
                "CleanProbe",
                [CSharpSyntaxTree.ParseText(cleanSource)],
                tpa,
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
            Assert.True(cleanComp.Emit(cleanDll).Success);

            using var dirtyOut = new StringWriter();
            using var dirtyErr = new StringWriter();
            Assert.Equal(0, FaultlineCli.Run(["inspect", dirtyDll, "--uncovered"], dirtyOut, dirtyErr));
            var dirtyReport = dirtyOut.ToString();
            Assert.Contains("Uncovered escape-candidate BCL calls:", dirtyReport, StringComparison.Ordinal);
            Assert.Contains("System.Threading.Thread.Sleep(System.Int32)", dirtyReport, StringComparison.Ordinal);
            Assert.Contains("System.Random..ctor(System.Int32)", dirtyReport, StringComparison.Ordinal);

            using var cleanOut = new StringWriter();
            using var cleanErr = new StringWriter();
            Assert.Equal(0, FaultlineCli.Run(["inspect", "--uncovered", cleanDll], cleanOut, cleanErr));
            Assert.Contains("Uncovered escape-candidate BCL calls: 0 call site(s) across 0 signature(s)", cleanOut.ToString(), StringComparison.Ordinal);

            // Missing assembly path when only --uncovered is supplied returns exit code 2.
            Assert.Equal(2, FaultlineCli.Run(["inspect", "--uncovered"], cleanOut, cleanErr));
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void ReplayCommand_WithScheduleFlag_SetsScheduleAndSeedEnvironmentVariables()
    {
        IReadOnlyDictionary<string, string>? capturedEnv = null;
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();

        var code = FaultlineCli.Run(
            ["replay", "My.Tests.csproj", "--schedule", "s42:pct3@120", "--filter", "MyTest"],
            stdout,
            stderr,
            testRunner: (_, env) =>
            {
                capturedEnv = env;
                return 0;
            });

        Assert.Equal(0, code);
        Assert.NotNull(capturedEnv);
        Assert.Equal("42", capturedEnv!["FAULTLINE_SEED"]);
        Assert.Equal("s42:pct3@120", capturedEnv["FAULTLINE_SCHEDULE"]);
        Assert.Equal("1", capturedEnv["FAULTLINE_TRACE"]);

        Assert.Equal(2, FaultlineCli.Run(["replay", "My.Tests.csproj", "--schedule", "invalid-sched"], stdout, stderr));
    }
}
