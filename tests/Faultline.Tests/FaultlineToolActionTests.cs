using System.Text.Json;
using Faultline.Tool;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Faultline.Tests;

public sealed class FaultlineToolActionTests
{
    [Fact]
    public void AuditCommand_SarifBaselineRulesAndWarnOnly_WorkEndToEnd()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"faultline-sarif-{Guid.NewGuid():N}");
        var srcDir = Path.Combine(tempDir, "src");
        Directory.CreateDirectory(srcDir);

        try
        {
            var codeFile = Path.Combine(srcDir, "Worker.cs");
            File.WriteAllText(codeFile, """
                using System;
                using System.Threading;
                using System.Threading.Tasks;

                public sealed class Worker
                {
                    public async Task RunAsync(Task t)
                    {
                        _ = new Thread(() => { });
                        t.Wait();
                        _ = Type.GetType("System.String");
                        await Task.CompletedTask;
                    }
                }
                """);

            var baselineSarif = Path.Combine(tempDir, "out", "baseline.sarif");

            // 1. Initial audit with --sarif and --format json detects FL0001, FL0010, FL0011.
            using var initialOut = new StringWriter();
            using var initialErr = new StringWriter();
            Assert.Equal(1, FaultlineCli.Run(["audit", srcDir, "--format", "json", "--sarif", baselineSarif], initialOut, initialErr));
            Assert.True(File.Exists(baselineSarif));

            using (var sarifDoc = JsonDocument.Parse(File.ReadAllText(baselineSarif)))
            {
                Assert.Equal("2.1.0", sarifDoc.RootElement.GetProperty("version").GetString());
                var run = sarifDoc.RootElement.GetProperty("runs")[0];
                Assert.Equal("Faultline", run.GetProperty("tool").GetProperty("driver").GetProperty("name").GetString());
                var results = run.GetProperty("results");
                Assert.Equal(3, results.GetArrayLength());
                Assert.False(string.IsNullOrWhiteSpace(
                    results[0].GetProperty("partialFingerprints").GetProperty("faultline/v1").GetString()));
            }

            using (var jsonDoc = JsonDocument.Parse(initialOut.ToString()))
            {
                Assert.False(jsonDoc.RootElement.GetProperty("Passed").GetBoolean());
                Assert.Equal(2, jsonDoc.RootElement.GetProperty("Warnings").GetInt32());
                Assert.Equal(1, jsonDoc.RootElement.GetProperty("Notes").GetInt32());
            }

            // 2. --rules filters to specific rule IDs / prefixes.
            using var rulesOut = new StringWriter();
            using var rulesErr = new StringWriter();
            Assert.Equal(1, FaultlineCli.Run(["audit", srcDir, "--rules", "FL0010", "--format", "json"], rulesOut, rulesErr));
            using (var rulesDoc = JsonDocument.Parse(rulesOut.ToString()))
            {
                var findings = rulesDoc.RootElement.GetProperty("Findings");
                Assert.Equal(1, findings.GetArrayLength());
                Assert.Equal("FL0010", findings[0].GetProperty("RuleId").GetString());
            }

            // 3. --warn-only reports findings in text mode with WARN verdict and exits 0.
            using var warnOut = new StringWriter();
            using var warnErr = new StringWriter();
            Assert.Equal(0, FaultlineCli.Run(["audit", srcDir, "--warn-only"], warnOut, warnErr));
            Assert.Contains("WARN: 3 non-deterministic escape(s) found.", warnOut.ToString(), StringComparison.Ordinal);

            // 4. Shifting lines down in Worker.cs still matches baseline via content fingerprint -> exits 0!
            File.WriteAllText(codeFile, "\n\n\n" + File.ReadAllText(codeFile));
            var afterSarif = Path.Combine(tempDir, "out", "after.sarif");
            using var baselineOut = new StringWriter();
            using var baselineErr = new StringWriter();
            Assert.Equal(
                0,
                FaultlineCli.Run(["audit", srcDir, "--baseline", baselineSarif, "--sarif", afterSarif, "--format", "json"], baselineOut, baselineErr));

            using (var baseDoc = JsonDocument.Parse(baselineOut.ToString()))
            {
                Assert.True(baseDoc.RootElement.GetProperty("Passed").GetBoolean());
                var baseline = baseDoc.RootElement.GetProperty("Baseline");
                Assert.Equal(0, baseline.GetProperty("NewCount").GetInt32());
                Assert.Equal(3, baseline.GetProperty("BaselinedCount").GetInt32());
                Assert.Equal(0, baseline.GetProperty("ResolvedCount").GetInt32());
            }

            // 5. Adding a brand-new escape while fixing one existing escape reports NewCount=1, ResolvedCount=1.
            File.WriteAllText(codeFile, """
                using System;
                using System.Threading;
                using System.Threading.Tasks;

                public sealed class Worker
                {
                    public async Task RunAsync(Task t)
                    {
                        _ = new Thread(() => { });
                        Thread.Sleep(5);
                        _ = Type.GetType("System.String");
                        await Task.CompletedTask;
                    }
                }
                """);

            using var diffOut = new StringWriter();
            using var diffErr = new StringWriter();
            Assert.Equal(1, FaultlineCli.Run(["audit", srcDir, "--baseline", baselineSarif], diffOut, diffErr));
            Assert.Contains("Baseline diff: 1 new, 2 baselined, 1 resolved.", diffOut.ToString(), StringComparison.Ordinal);
            Assert.Contains("[FL0003]", diffOut.ToString(), StringComparison.Ordinal);

            // 6. Fallback baseline matching (SARIF without partialFingerprints) also matches.
            var fallbackSarif = Path.Combine(tempDir, "fallback.sarif");
            File.WriteAllText(fallbackSarif, """
                {
                  "version": "2.1.0",
                  "runs": [
                    {
                      "results": [
                        {
                          "ruleId": "FL0003",
                          "message": { "text": "'Thread.Sleep' blocks the single-threaded simulation loop instead of advancing virtual time; use 'await Task.Delay(...)' instead" },
                          "locations": [
                            { "physicalLocation": { "artifactLocation": { "uri": "Worker.cs" } } }
                          ]
                        }
                      ]
                    }
                  ]
                }
                """);
            using var fbOut = new StringWriter();
            using var fbErr = new StringWriter();
            Assert.Equal(0, FaultlineCli.Run(["audit", srcDir, "--rules", "FL0003", "--baseline", fallbackSarif], fbOut, fbErr));

            // 7. Missing or invalid baseline file returns exit code 2.
            using var badOut = new StringWriter();
            using var badErr = new StringWriter();
            Assert.Equal(2, FaultlineCli.Run(["audit", srcDir, "--baseline", Path.Combine(tempDir, "missing.sarif")], badOut, badErr));

            var invalidSarif = Path.Combine(tempDir, "invalid.sarif");
            File.WriteAllText(invalidSarif, "{not-valid-json");
            Assert.Equal(2, FaultlineCli.Run(["audit", srcDir, "--baseline", invalidSarif], badOut, badErr));
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void FuzzAndReplayCommands_SupportAutoStartFaultCaseAndJsonOutput()
    {
        Assert.Equal(20261213000UL, FuzzCommand.ComputeDailyStartSeed(new DateOnly(2026, 12, 13)));

        var capturedEnvs = new List<IReadOnlyDictionary<string, string>>();
        using var passOut = new StringWriter();
        using var passErr = new StringWriter();

        var passCode = FaultlineCli.Run(
            ["fuzz", "App.Tests.csproj", "--seeds", "2", "--start", "auto", "--fault-case", "isolate:n2", "--filter", "Matrix", "--format", "json"],
            passOut,
            passErr,
            testRunner: (_, env) =>
            {
                capturedEnvs.Add(env);
                return 0;
            });

        Assert.Equal(0, passCode);
        Assert.Equal(2, capturedEnvs.Count);
        Assert.All(capturedEnvs, env => Assert.Equal("isolate:n2", env["FAULTLINE_FAULT_CASE"]));

        using (var passDoc = JsonDocument.Parse(passOut.ToString()))
        {
            Assert.True(passDoc.RootElement.GetProperty("Passed").GetBoolean());
            Assert.Equal(2, passDoc.RootElement.GetProperty("SeedsExecuted").GetInt32());
            Assert.Equal("isolate:n2", passDoc.RootElement.GetProperty("FaultCase").GetString());
        }

        // Failing seed in JSON mode emits FailingSeed and ReplayCommand with --fault-case and --filter.
        using var failOut = new StringWriter();
        using var failErr = new StringWriter();
        var calls = 0;
        var failCode = FaultlineCli.Run(
            ["fuzz", "App.Tests.csproj", "--seeds", "5", "--start", "10", "--fault-case", "crash:n1", "--filter", "Wal", "--format", "json"],
            failOut,
            failErr,
            testRunner: (_, _) => ++calls == 2 ? 1 : 0);

        Assert.Equal(1, failCode);
        using (var failDoc = JsonDocument.Parse(failOut.ToString()))
        {
            Assert.False(failDoc.RootElement.GetProperty("Passed").GetBoolean());
            Assert.Equal(11UL, failDoc.RootElement.GetProperty("FailingSeed").GetUInt64());
            var replayCmd = failDoc.RootElement.GetProperty("ReplayCommand").GetString();
            Assert.Contains("--seed 11", replayCmd, StringComparison.Ordinal);
            Assert.Contains("--fault-case \"crash:n1\"", replayCmd, StringComparison.Ordinal);
            Assert.Contains("--filter \"Wal\"", replayCmd, StringComparison.Ordinal);
        }

        // Invalid --start returns exit code 2.
        using var badStartOut = new StringWriter();
        using var badStartErr = new StringWriter();
        Assert.Equal(2, FaultlineCli.Run(["fuzz", "App.Tests.csproj", "--start", "not-a-seed"], badStartOut, badStartErr));

        // Replay with --seed + --fault-case sets FAULTLINE_FAULT_CASE and FAULTLINE_TRACE=1.
        IReadOnlyDictionary<string, string>? replayEnv = null;
        using var replayOut = new StringWriter();
        using var replayErr = new StringWriter();
        Assert.Equal(
            0,
            FaultlineCli.Run(
                ["replay", "App.Tests.csproj", "--seed", "11", "--fault-case", "crash:n1", "--filter", "Wal"],
                replayOut,
                replayErr,
                testRunner: (_, env) =>
                {
                    replayEnv = env;
                    return 0;
                }));
        Assert.NotNull(replayEnv);
        Assert.Equal("11", replayEnv!["FAULTLINE_SEED"]);
        Assert.Equal("crash:n1", replayEnv["FAULTLINE_FAULT_CASE"]);
        Assert.Equal("1", replayEnv["FAULTLINE_TRACE"]);

        // Replay with --schedule + --fault-case sets both FAULTLINE_SCHEDULE and FAULTLINE_FAULT_CASE.
        IReadOnlyDictionary<string, string>? schedEnv = null;
        Assert.Equal(
            0,
            FaultlineCli.Run(
                ["replay", "App.Tests.csproj", "--schedule", "s42:pct3@120", "--fault-case", "split:n1-n2"],
                replayOut,
                replayErr,
                testRunner: (_, env) =>
                {
                    schedEnv = env;
                    return 0;
                }));
        Assert.NotNull(schedEnv);
        Assert.Equal("s42:pct3@120", schedEnv!["FAULTLINE_SCHEDULE"]);
        Assert.Equal("split:n1-n2", schedEnv["FAULTLINE_FAULT_CASE"]);
    }

    [Fact]
    public void InspectCommand_JsonFormat_EmitsAsyncModeAotMetadataAndUncoveredEscapes()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"faultline-inspect-json-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);

        try
        {
            const string source = """
                using System;
                using System.Threading;
                using System.Threading.Tasks;

                public static class JsonProbe
                {
                    public static async Task RunAsync()
                    {
                        await Task.Delay(10);
                        Thread.Sleep(5);
                        _ = DateTime.UtcNow;
                    }
                }
                """;

            var tpa = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
                .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
                .Select(p => MetadataReference.CreateFromFile(p))
                .ToArray();

            var dllPath = Path.Combine(tempDir, "JsonProbe.dll");
            var comp = CSharpCompilation.Create(
                "JsonProbe",
                [CSharpSyntaxTree.ParseText(source)],
                tpa,
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
            Assert.True(comp.Emit(dllPath).Success);

            using var stdout = new StringWriter();
            using var stderr = new StringWriter();
            Assert.Equal(0, FaultlineCli.Run(["inspect", dllPath, "--uncovered", "--format", "json"], stdout, stderr));

            using var doc = JsonDocument.Parse(stdout.ToString());
            Assert.Equal("JsonProbe.dll", doc.RootElement.GetProperty("Assembly").GetString());
            Assert.True(doc.RootElement.GetProperty("InterceptableCount").GetInt32() >= 2);
            Assert.True(doc.RootElement.GetProperty("Uncovered").GetArrayLength() >= 1);
            Assert.False(doc.RootElement.GetProperty("IsAotCompatible").GetBoolean());
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void AuditBaseline_PreventsFallbackLeakAndCountsDuplicateEscapesAccurately()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"faultline-baseline-counts-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);

        try
        {
            var codeFile = Path.Combine(tempDir, "Worker.cs");
            var baselineSarif = Path.Combine(tempDir, "baseline.sarif");

            // 1. Baseline single Thread.Sleep(5); (fingerprinted via faultline/v1).
            File.WriteAllText(codeFile, """
                using System.Threading;
                public sealed class Worker
                {
                    public void A() => Thread.Sleep(5);
                }
                """);

            using (var initOut = new StringWriter())
            using (var initErr = new StringWriter())
            {
                Assert.Equal(1, FaultlineCli.Run(["audit", tempDir, "--sarif", baselineSarif], initOut, initErr));
            }

            // 2. Adding a distinct Thread.Sleep(60000); must NOT be suppressed via leaked fallback key!
            File.WriteAllText(codeFile, """
                using System.Threading;
                public sealed class Worker
                {
                    public void A() => Thread.Sleep(5);
                    public void B() => Thread.Sleep(60000);
                }
                """);

            using (var distinctOut = new StringWriter())
            using (var distinctErr = new StringWriter())
            {
                Assert.Equal(1, FaultlineCli.Run(["audit", tempDir, "--baseline", baselineSarif, "--format", "json"], distinctOut, distinctErr));
                using var doc = JsonDocument.Parse(distinctOut.ToString());
                Assert.False(doc.RootElement.GetProperty("Passed").GetBoolean());
                var baseline = doc.RootElement.GetProperty("Baseline");
                Assert.Equal(1, baseline.GetProperty("NewCount").GetInt32());
                Assert.Equal(1, baseline.GetProperty("BaselinedCount").GetInt32());
                Assert.Equal(0, baseline.GetProperty("ResolvedCount").GetInt32());
            }

            // 3. Adding a second identical Thread.Sleep(5); must report NewCount=1 (not suppressed by set membership).
            File.WriteAllText(codeFile, """
                using System.Threading;
                public sealed class Worker
                {
                    public void A() => Thread.Sleep(5);
                    public void B() => Thread.Sleep(5);
                }
                """);

            using (var dupAddOut = new StringWriter())
            using (var dupAddErr = new StringWriter())
            {
                Assert.Equal(1, FaultlineCli.Run(["audit", tempDir, "--baseline", baselineSarif, "--format", "json"], dupAddOut, dupAddErr));
                using var doc = JsonDocument.Parse(dupAddOut.ToString());
                Assert.False(doc.RootElement.GetProperty("Passed").GetBoolean());
                var baseline = doc.RootElement.GetProperty("Baseline");
                Assert.Equal(1, baseline.GetProperty("NewCount").GetInt32());
                Assert.Equal(1, baseline.GetProperty("BaselinedCount").GetInt32());
                Assert.Equal(0, baseline.GetProperty("ResolvedCount").GetInt32());
            }

            // 4. Baseline two identical Thread.Sleep(5); lines; unchanged re-run must report ResolvedCount=0!
            var dupBaselineSarif = Path.Combine(tempDir, "dup-baseline.sarif");
            using (var dupInitOut = new StringWriter())
            using (var dupInitErr = new StringWriter())
            {
                Assert.Equal(1, FaultlineCli.Run(["audit", tempDir, "--sarif", dupBaselineSarif], dupInitOut, dupInitErr));
            }

            using (var unchangedOut = new StringWriter())
            using (var unchangedErr = new StringWriter())
            {
                Assert.Equal(0, FaultlineCli.Run(["audit", tempDir, "--baseline", dupBaselineSarif, "--format", "json"], unchangedOut, unchangedErr));
                using var doc = JsonDocument.Parse(unchangedOut.ToString());
                Assert.True(doc.RootElement.GetProperty("Passed").GetBoolean());
                var baseline = doc.RootElement.GetProperty("Baseline");
                Assert.Equal(0, baseline.GetProperty("NewCount").GetInt32());
                Assert.Equal(2, baseline.GetProperty("BaselinedCount").GetInt32());
                Assert.Equal(0, baseline.GetProperty("ResolvedCount").GetInt32());
            }

            // 5. Malformed baseline results without partialFingerprints or ruleId must not inflate EntryCount/ResolvedCount.
            var noisyBaselineSarif = Path.Combine(tempDir, "noisy-baseline.sarif");
            File.WriteAllText(noisyBaselineSarif, """
                {
                  "version": "2.1.0",
                  "runs": [
                    {
                      "results": [
                        { "message": { "text": "missing ruleId and fingerprint" } },
                        {
                          "ruleId": "FL0003",
                          "message": { "text": "'Thread.Sleep' blocks the single-threaded simulation loop instead of advancing virtual time; use 'await Task.Delay(...)' instead" },
                          "locations": [
                            { "physicalLocation": { "artifactLocation": { "uri": "./Worker.cs" } } }
                          ]
                        }
                      ]
                    }
                  ]
                }
                """);

            using (var noisyOut = new StringWriter())
            using (var noisyErr = new StringWriter())
            {
                Assert.Equal(1, FaultlineCli.Run(["audit", tempDir, "--baseline", noisyBaselineSarif, "--format", "json"], noisyOut, noisyErr));
                using var doc = JsonDocument.Parse(noisyOut.ToString());
                var baseline = doc.RootElement.GetProperty("Baseline");
                Assert.Equal(1, baseline.GetProperty("NewCount").GetInt32());
                Assert.Equal(1, baseline.GetProperty("BaselinedCount").GetInt32());
                Assert.Equal(0, baseline.GetProperty("ResolvedCount").GetInt32());
            }
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void SarifUriMapper_PreservesSubdirectoryPrefixAndEncodesRfc3986Uris()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"faultline-uri-{Guid.NewGuid():N}");
        var subDir = Path.Combine(tempRoot, "src", "My Service");
        var dotDotPrefixedDir = Path.Combine(tempRoot, "..generated");
        var outsideDir = Path.Combine(Path.GetTempPath(), $"faultline-outside-{Guid.NewGuid():N}");
        Directory.CreateDirectory(subDir);
        Directory.CreateDirectory(dotDotPrefixedDir);
        Directory.CreateDirectory(outsideDir);

        try
        {
            // Workspace root / working directory anchoring keeps subdirectory prefixes intact.
            Assert.Equal(
                Path.GetFullPath(tempRoot),
                SarifUriMapper.ResolveBaseDirectory(subDir, workingDirectory: tempRoot, workspaceRoot: string.Empty));
            Assert.Equal(
                Path.GetFullPath(tempRoot),
                SarifUriMapper.ResolveBaseDirectory(subDir, workingDirectory: subDir, workspaceRoot: tempRoot));
            Assert.Equal(
                Path.GetFullPath(outsideDir),
                SarifUriMapper.ResolveBaseDirectory(outsideDir, workingDirectory: tempRoot, workspaceRoot: string.Empty));

            // Spaces, '#', '?', and '%' are percent-encoded per RFC 3986.
            var encodedFile = Path.Combine(subDir, "C#100%?x.cs");
            Assert.Equal(
                "src/My%20Service/C%23100%25%3Fx.cs",
                SarifUriMapper.NormalizeArtifactUri(encodedFile, tempRoot));

            // '..'-prefixed directory names are treated as in-tree, not parent traversal.
            var dotDotFile = Path.Combine(dotDotPrefixedDir, "Worker.cs");
            Assert.Equal(
                "..generated/Worker.cs",
                SarifUriMapper.NormalizeArtifactUri(dotDotFile, tempRoot));

            // Out-of-tree paths and Windows drive / UNC fallback paths emit valid file:// URIs.
            var outsideFile = Path.Combine(outsideDir, "My App", "C#Worker.cs");
            var outsideUri = SarifUriMapper.NormalizeArtifactUri(outsideFile, tempRoot);
            Assert.StartsWith("file:///", outsideUri, StringComparison.Ordinal);
            Assert.Contains("My%20App/C%23Worker.cs", outsideUri, StringComparison.Ordinal);

            Assert.Equal("file:///C:/repo/My%20App/C%23File.cs", SarifUriMapper.FormatFileUri(@"C:\repo\My App\C#File.cs"));
            Assert.Equal("file://server/share/My%20App/Worker.cs", SarifUriMapper.FormatFileUri(@"\\server\share\My App\Worker.cs"));
            Assert.Equal("src/My%20Service/C%23File.cs", SarifUriMapper.NormalizeBaselineUri(@"./src\My Service\C#File.cs"));
            Assert.Equal("src/My%20Service/C%23File.cs", SarifUriMapper.NormalizeBaselineUri("src/My%20Service/C%23File.cs"));
            Assert.Equal("file:///C:/repo/My%20App/Worker.cs", SarifUriMapper.NormalizeBaselineUri(@"C:\repo\My App\Worker.cs"));
            Assert.Equal("file:///C:/repo/My%20App/Worker.cs", SarifUriMapper.NormalizeBaselineUri("file:///C:/repo/My%20App/Worker.cs"));

            // End-to-end: auditing repoRoot vs auditing subDir with the same BaseDirectory produces identical SARIF URIs & baseline match.
            var workerFile = Path.Combine(subDir, "Worker.cs");
            File.WriteAllText(workerFile, "using System.Threading; public sealed class Worker { void X() => Thread.Sleep(1); }");
            var rootSarif = Path.Combine(tempRoot, "root.sarif");
            var subSarif = Path.Combine(tempRoot, "sub.sarif");

            using var out1 = new StringWriter();
            using var err1 = new StringWriter();
            Assert.Equal(1, AuditCommand.Execute(new AuditOptions(tempRoot, "json", SarifPath: rootSarif, BaseDirectory: tempRoot), out1, err1));

            using var out2 = new StringWriter();
            using var err2 = new StringWriter();
            Assert.Equal(0, AuditCommand.Execute(new AuditOptions(subDir, "json", SarifPath: subSarif, BaselinePath: rootSarif, BaseDirectory: tempRoot), out2, err2));

            using var sarifDoc = JsonDocument.Parse(File.ReadAllText(rootSarif));
            var uri = sarifDoc.RootElement
                .GetProperty("runs")[0]
                .GetProperty("results")[0]
                .GetProperty("locations")[0]
                .GetProperty("physicalLocation")
                .GetProperty("artifactLocation")
                .GetProperty("uri")
                .GetString();
            Assert.Equal("src/My%20Service/Worker.cs", uri);
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
            Directory.Delete(outsideDir, recursive: true);
        }
    }

    [Fact]
    public void FuzzCommand_UsesArgumentListEscapesQuotesAndRedirectsStdoutInJsonMode()
    {
        const string maliciousFilter = "Foo\" -p:PreBuildEvent=id";
        const string responseFileFilter = "@./evil.rsp";
        const string trailingBackslashTarget = @"tests\Sim.Tests\";

        var argList = FuzzCommand.BuildTestArgumentList(trailingBackslashTarget, maliciousFilter);
        Assert.Equal(["test", trailingBackslashTarget, $"--filter={maliciousFilter}", "--nologo", "--verbosity", "minimal"], argList);

        var rspArgList = FuzzCommand.BuildTestArgumentList(trailingBackslashTarget, responseFileFilter);
        Assert.Equal(["test", trailingBackslashTarget, $"--filter={responseFileFilter}", "--nologo", "--verbosity", "minimal"], rspArgList);

        var env = new Dictionary<string, string> { ["FAULTLINE_SEED"] = "7" };
        var jsonPsi = FuzzCommand.CreateDotnetTestStartInfo(argList, env, redirectStandardOutput: true);
        Assert.Equal("dotnet", jsonPsi.FileName);
        Assert.False(jsonPsi.UseShellExecute);
        Assert.True(jsonPsi.RedirectStandardOutput);
        Assert.Equal(string.Empty, jsonPsi.Arguments);
        Assert.Equal(argList, jsonPsi.ArgumentList);
        Assert.Equal("7", jsonPsi.Environment["FAULTLINE_SEED"]);

        var textPsi = FuzzCommand.CreateDotnetTestStartInfo(argList, env, redirectStandardOutput: false);
        Assert.False(textPsi.RedirectStandardOutput);

        var formattedArgs = FuzzCommand.BuildTestArgs(trailingBackslashTarget, maliciousFilter);
        Assert.Contains("\"tests\\Sim.Tests\\\\\"", formattedArgs, StringComparison.Ordinal);
        Assert.Contains("--filter \"Foo\\\" -p:PreBuildEvent=id\"", formattedArgs, StringComparison.Ordinal);

        var replayCmd = FuzzCommand.FormatReplayCommand(trailingBackslashTarget, 9, "case\"1", maliciousFilter);
        Assert.Equal(
            "dotnet fl replay \"tests\\Sim.Tests\\\\\" --seed 9 --fault-case \"case\\\"1\" --filter \"Foo\\\" -p:PreBuildEvent=id\"",
            replayCmd);
    }

    [Fact]
    public void FuzzAndReplayCommands_RejectSwitchResponseFileAndMissingTargets()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"faultline-fuzz-target-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var projFile = Path.Combine(tempDir, "Sample.Tests.csproj");
            File.WriteAllText(projFile, "<Project />");

            using var err = new StringWriter();
            Assert.True(FuzzCommand.TryValidateAndResolveTarget(projFile, requireExists: true, err, out var resolvedFile));
            Assert.Equal(Path.GetFullPath(projFile), resolvedFile);

            Assert.True(FuzzCommand.TryValidateAndResolveTarget(tempDir, requireExists: true, err, out var resolvedDir));
            Assert.Equal(Path.GetFullPath(tempDir), resolvedDir);

            Assert.False(FuzzCommand.TryValidateAndResolveTarget("   ", requireExists: false, err, out _));
            Assert.False(FuzzCommand.TryValidateAndResolveTarget("-p:PreBuildEvent=id", requireExists: false, err, out _));
            Assert.False(FuzzCommand.TryValidateAndResolveTarget("@evil.rsp", requireExists: false, err, out _));
            Assert.False(FuzzCommand.TryValidateAndResolveTarget("  @evil.rsp", requireExists: false, err, out _));
            Assert.False(FuzzCommand.TryValidateAndResolveTarget("/p:PreBuildEvent=id", requireExists: true, err, out _));

            // Real invocations (testRunner: null) must reject /p:... and @file targets before spawning dotnet test.
            string[][] blockedInvocations =
            [
                ["fuzz", "@evil.rsp", "--seeds", "1"],
                ["fuzz", "/p:PreBuildEvent=id", "--seeds", "1"],
                ["replay", "@evil.rsp", "--seed", "1"],
                ["replay", "/p:PreBuildEvent=id", "--seed", "1"],
                ["replay", "@evil.rsp", "--schedule", "s1:p1"],
                ["replay", "/p:PreBuildEvent=id", "--schedule", "s1:p1"],
            ];

            foreach (var invocation in blockedInvocations)
            {
                using var stdout = new StringWriter();
                using var stderr = new StringWriter();
                Assert.Equal(2, FaultlineCli.Run(invocation, stdout, stderr));
                Assert.False(string.IsNullOrWhiteSpace(stderr.ToString()));
            }
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void FaultlineCli_RejectsInvalidFlagsMissingValuesAndInvalidFormats()
    {
        string[][] invalidInvocations =
        [
            // audit
            ["audit", "src", "--base-line", "base.sarif"],
            ["audit", "src", "--warnonly"],
            ["audit", "src", "--baseline"],
            ["audit", "src", "--sarif"],
            ["audit", "src", "--assemblies"],
            ["audit", "src", "--rules"],
            ["audit", "src", "--format"],
            ["audit", "src", "--format", "xml"],
            ["audit", "src", "--rules", ",,,"],
            ["audit", "src", "extra-arg"],
            ["audit", "--warn-only"],

            // inspect
            ["inspect", "--format"],
            ["inspect", "App.dll", "--format", "yaml"],
            ["inspect", "App.dll", "--uncoverd"],
            ["inspect", "App.dll", "Other.dll"],

            // fuzz
            ["fuzz", "Tests.csproj", "--seeds", "abc"],
            ["fuzz", "Tests.csproj", "--seeds", "1,000"],
            ["fuzz", "Tests.csproj", "--seeds"],
            ["fuzz", "Tests.csproj", "--seed", "500"],
            ["fuzz", "Tests.csproj", "--start"],
            ["fuzz", "Tests.csproj", "--filter"],
            ["fuzz", "Tests.csproj", "--fault-case"],
            ["fuzz", "Tests.csproj", "--faultcase", "isolate:n2"],
            ["fuzz", "Tests.csproj", "--format"],
            ["fuzz", "Tests.csproj", "--format", "xml"],
            ["fuzz", "Tests.csproj", "Extra.csproj"],
            ["fuzz", "--seeds", "5"],

            // replay
            ["replay", "Tests.csproj", "--seed", "abc"],
            ["replay", "Tests.csproj", "--seed"],
            ["replay", "Tests.csproj", "--schedule"],
            ["replay", "Tests.csproj", "--filter"],
            ["replay", "Tests.csproj", "--fault-case"],
            ["replay", "Tests.csproj", "--faultcase", "isolate:n2"],
            ["replay", "Tests.csproj", "--seed", "1", "Extra.csproj"],
            ["replay", "--seed", "1"],
        ];

        foreach (var invocation in invalidInvocations)
        {
            using var stdout = new StringWriter();
            using var stderr = new StringWriter();
            var exitCode = FaultlineCli.Run(invocation, stdout, stderr, testRunner: (_, _) => 0);
            Assert.True(
                exitCode == 2,
                $"Expected exit code 2 for '{string.Join(' ', invocation)}', got {exitCode}. stderr='{stderr}'");
            Assert.False(
                string.IsNullOrWhiteSpace(stderr.ToString()),
                $"Expected diagnostic on stderr for '{string.Join(' ', invocation)}'.");
        }

        // Direct API calls also reject unsupported formats with exit code 2.
        using (var stdout = new StringWriter())
        using (var stderr = new StringWriter())
        {
            Assert.Equal(2, AuditCommand.Execute(new AuditOptions("src", Format: "xml"), stdout, stderr));
            Assert.Equal(2, InspectCommand.Execute("App.dll", stdout, stderr, format: "xml"));
            Assert.Equal(2, FuzzCommand.ExecuteFuzz("Tests.csproj", 1, 1, null, stdout, stderr, testRunner: (_, _) => 0, format: "xml"));
        }
    }

    [Fact]
    public void FuzzAndReplayCommands_RejectDoubleQuotesAndControlCharsInFilter()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"faultline-filter-val-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);

        try
        {
            var projFile = Path.Combine(tempDir, "Sample.Tests.csproj");
            File.WriteAllText(projFile, "<Project />");

            using (var validErr = new StringWriter())
            {
                Assert.True(FuzzCommand.TryValidateFilter(null, validErr));
                Assert.True(FuzzCommand.TryValidateFilter(string.Empty, validErr));
                Assert.True(FuzzCommand.TryValidateFilter("FullyQualifiedName~LeaderElection&Category!=Slow|DisplayName~Wal", validErr));
                Assert.Equal(string.Empty, validErr.ToString());
            }

            string[] invalidFilters =
            [
                "Foo\";PreBuildEvent=id;Dummy=\"",
                "Foo\"Bar",
                "Foo\nBar",
                "Foo\rBar",
                "Foo\0Bar",
            ];

            foreach (var badFilter in invalidFilters)
            {
                string[][] blockedInvocations =
                [
                    ["fuzz", projFile, "--seeds", "1", "--filter", badFilter],
                    ["replay", projFile, "--seed", "1", "--filter", badFilter],
                    ["replay", projFile, "--schedule", "s1:p1", "--filter", badFilter],
                ];

                foreach (var invocation in blockedInvocations)
                {
                    using var stdout = new StringWriter();
                    using var stderr = new StringWriter();
                    Assert.Equal(2, FaultlineCli.Run(invocation, stdout, stderr));
                    Assert.Contains("--filter", stderr.ToString(), StringComparison.Ordinal);
                }

                // Direct FuzzCommand entry points must also reject bad filters before invoking runner/dotnet test.
                var runnerCalled = false;
                Func<string, IReadOnlyDictionary<string, string>, int> guardRunner = (_, _) =>
                {
                    runnerCalled = true;
                    return 0;
                };

                using var directOut = new StringWriter();
                using var directErr = new StringWriter();
                Assert.Equal(2, FuzzCommand.ExecuteFuzz(projFile, 1, 1, badFilter, directOut, directErr, testRunner: guardRunner));
                Assert.Equal(2, FuzzCommand.ExecuteReplay(projFile, 1, badFilter, directOut, testRunner: guardRunner, error: directErr));
                Assert.Equal(2, FuzzCommand.ExecuteReplaySchedule(projFile, "s1:p1", 1, badFilter, directOut, testRunner: guardRunner, error: directErr));
                Assert.False(runnerCalled);
                Assert.Contains("--filter", directErr.ToString(), StringComparison.Ordinal);
            }
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }
}
