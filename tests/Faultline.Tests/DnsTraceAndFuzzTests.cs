using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Faultline;
using Faultline.Interception;
using Faultline.Testing;
using Faultline.TestSubject;
using Faultline.Tool;

namespace Faultline.Tests;

[Collection("EnvVarTests")]
public sealed class DnsTraceAndFuzzTests
{
    [Fact]
    public void UnmodifiedDnsAndTaskFactoryStartNew_RunDeterministicallyInSimulation()
    {
        var world = new SimWorld(seed: 1200);
        IPAddress[]? resolved = null;
        string? entryHost = null;
        var computed = 0;

        world.Run(async sim =>
        {
            var db = sim.AddHost("db-primary");
            var app = sim.AddHost("app-1");
            Assert.Equal(IPAddress.Parse("10.0.0.1"), db.Address);
            Assert.Equal(IPAddress.Parse("10.0.0.2"), app.Address);

            var result = await UnmodifiedNetworkClient.ResolveDnsAndStartNewAsync("db-primary");
            resolved = result.Addresses;
            entryHost = result.EntryHost;
            computed = result.Computed;

            await Assert.ThrowsAsync<SocketException>(() => SimNetworkHooks.GetHostAddressesAsync("unknown-host"));
            var ipLiteral = await SimNetworkHooks.GetHostAddressesAsync("10.0.0.99");
            Assert.Equal([IPAddress.Parse("10.0.0.99")], ipLiteral);
        });

        Assert.Equal([IPAddress.Parse("10.0.0.1")], resolved);
        Assert.Equal("db-primary", entryHost);
        Assert.Equal(42, computed);
    }

    [Fact]
    public void SimTrace_ExportsJsonAndChromeTraceEventFormat()
    {
        var world = new SimWorld(new SimWorldOptions
        {
            Seed = 1201,
            EnableTracing = true,
        });

        world.Run(async sim =>
        {
            var a = sim.AddHost("alpha");
            var b = sim.AddHost("beta");
            await sim.DelayAsync(TimeSpan.FromMilliseconds(25));
            sim.Network.Partition("alpha", "beta");
            await sim.DelayAsync(TimeSpan.FromMilliseconds(10));
            sim.Network.HealAll();
            a.Crash();
            b.Crash();
        });

        Assert.NotNull(world.Trace);
        var json = world.Trace.ToJson();
        using (var doc = JsonDocument.Parse(json))
        {
            Assert.Equal(JsonValueKind.Array, doc.RootElement.ValueKind);
            Assert.True(doc.RootElement.GetArrayLength() >= 4);
        }

        var chromeJson = world.Trace.ToChromeTraceJson();
        using (var doc = JsonDocument.Parse(chromeJson))
        {
            var events = doc.RootElement.GetProperty("traceEvents");
            Assert.Equal(JsonValueKind.Array, events.ValueKind);
            Assert.True(events.GetArrayLength() >= 4);
            Assert.Equal("i", events[0].GetProperty("ph").GetString());
            Assert.Equal(1, events[0].GetProperty("pid").GetInt32());
        }
    }

    [Fact]
    public void EnvironmentOverrides_ControlSeedAndTracingInSimWorldOptionsAndSimRunner()
    {
        var prevSeed = Environment.GetEnvironmentVariable("FAULTLINE_SEED");
        var prevTrace = Environment.GetEnvironmentVariable("FAULTLINE_TRACE");
        try
        {
            Environment.SetEnvironmentVariable("FAULTLINE_SEED", "7777");
            Environment.SetEnvironmentVariable("FAULTLINE_TRACE", "1");

            var opts = SimWorldOptions.FromEnvironment(defaultSeed: 1);
            Assert.Equal(7777UL, opts.Seed);
            Assert.True(opts.EnableTracing);

            var observedSeeds = new List<ulong>();
            SimRunner.Explore(seedCount: 10, startSeed: 1, scenario: sim =>
            {
                observedSeeds.Add(sim.Seed);
                return Task.CompletedTask;
            });

            // FAULTLINE_SEED overrides multi-seed exploration to replay only seed 7777.
            Assert.Equal([7777UL], observedSeeds);
        }
        finally
        {
            Environment.SetEnvironmentVariable("FAULTLINE_SEED", prevSeed);
            Environment.SetEnvironmentVariable("FAULTLINE_TRACE", prevTrace);
        }
    }

    [Fact]
    public void FaultlineCli_FuzzAndReplayCommands_InvokeRunnerWithExpectedSeedsAndEnv()
    {
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();

        Assert.Equal(2, FaultlineCli.Run(["fuzz"], stdout, stderr));
        Assert.Equal(2, FaultlineCli.Run(["fuzz", "MyTests.csproj", "--seeds", "0"], stdout, stderr));
        Assert.Equal(2, FaultlineCli.Run(["replay"], stdout, stderr));
        Assert.Equal(2, FaultlineCli.Run(["replay", "MyTests.csproj"], stdout, stderr));

        var seenSeeds = new List<string>();
        var passCode = FaultlineCli.Run(
            ["fuzz", "MyTests.csproj", "--seeds", "3", "--start", "10", "--filter", "Raft"],
            stdout,
            stderr,
            testRunner: (args, env) =>
            {
                Assert.Contains("--filter \"Raft\"", args, StringComparison.Ordinal);
                seenSeeds.Add(env["FAULTLINE_SEED"]);
                return 0;
            });

        Assert.Equal(0, passCode);
        Assert.Equal(["10", "11", "12"], seenSeeds);
        Assert.Contains("PASS: Explored 3 seed(s)", stdout.ToString(), StringComparison.Ordinal);

        using var failOut = new StringWriter();
        using var failErr = new StringWriter();
        var failCode = FaultlineCli.Run(
            ["fuzz", "MyTests.csproj", "--seeds", "5", "--start", "1"],
            failOut,
            failErr,
            testRunner: (_, env) => env["FAULTLINE_SEED"] == "3" ? 1 : 0);

        Assert.Equal(1, failCode);
        Assert.Contains("dotnet fl replay MyTests.csproj --seed 3", failErr.ToString(), StringComparison.Ordinal);

        using var replayOut = new StringWriter();
        using var replayErr = new StringWriter();
        IReadOnlyDictionary<string, string>? replayEnv = null;
        var replayCode = FaultlineCli.Run(
            ["replay", "MyTests.csproj", "--seed", "3", "--filter", "Raft"],
            replayOut,
            replayErr,
            testRunner: (_, env) =>
            {
                replayEnv = env;
                return 0;
            });

        Assert.Equal(0, replayCode);
        Assert.NotNull(replayEnv);
        Assert.Equal("3", replayEnv!["FAULTLINE_SEED"]);
        Assert.Equal("1", replayEnv!["FAULTLINE_TRACE"]);
    }

    [Fact]
    public void FuzzCommand_CreateDotnetTestStartInfo_ClearsAmbientFaultlineEnvironmentVariables()
    {
        var prevSeed = Environment.GetEnvironmentVariable("FAULTLINE_SEED");
        var prevSchedule = Environment.GetEnvironmentVariable("FAULTLINE_SCHEDULE");
        var prevFaultCase = Environment.GetEnvironmentVariable("FAULTLINE_FAULT_CASE");
        var prevTrace = Environment.GetEnvironmentVariable("FAULTLINE_TRACE");

        try
        {
            Environment.SetEnvironmentVariable("FAULTLINE_SEED", "999");
            Environment.SetEnvironmentVariable("FAULTLINE_SCHEDULE", "s99:p1@5=1");
            Environment.SetEnvironmentVariable("FAULTLINE_FAULT_CASE", "stale:case");
            Environment.SetEnvironmentVariable("FAULTLINE_TRACE", "1");

            var fuzzEnv = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["FAULTLINE_SEED"] = "42",
            };
            var fuzzPsi = FuzzCommand.CreateDotnetTestStartInfo(["test", "App.Tests.csproj"], fuzzEnv, redirectStandardOutput: true);
            Assert.Equal("42", fuzzPsi.Environment["FAULTLINE_SEED"]);
            Assert.False(fuzzPsi.Environment.ContainsKey("FAULTLINE_SCHEDULE"));
            Assert.False(fuzzPsi.Environment.ContainsKey("FAULTLINE_FAULT_CASE"));
            Assert.False(fuzzPsi.Environment.ContainsKey("FAULTLINE_TRACE"));

            var replayEnv = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["FAULTLINE_SEED"] = "42",
                ["FAULTLINE_SCHEDULE"] = "s42:p1@3=0",
                ["FAULTLINE_FAULT_CASE"] = "isolate:n2",
                ["FAULTLINE_TRACE"] = "1",
            };
            var replayPsi = FuzzCommand.CreateDotnetTestStartInfo(["test", "App.Tests.csproj"], replayEnv, redirectStandardOutput: false);
            Assert.Equal("42", replayPsi.Environment["FAULTLINE_SEED"]);
            Assert.Equal("s42:p1@3=0", replayPsi.Environment["FAULTLINE_SCHEDULE"]);
            Assert.Equal("isolate:n2", replayPsi.Environment["FAULTLINE_FAULT_CASE"]);
            Assert.Equal("1", replayPsi.Environment["FAULTLINE_TRACE"]);
        }
        finally
        {
            Environment.SetEnvironmentVariable("FAULTLINE_SEED", prevSeed);
            Environment.SetEnvironmentVariable("FAULTLINE_SCHEDULE", prevSchedule);
            Environment.SetEnvironmentVariable("FAULTLINE_FAULT_CASE", prevFaultCase);
            Environment.SetEnvironmentVariable("FAULTLINE_TRACE", prevTrace);
        }
    }
}
