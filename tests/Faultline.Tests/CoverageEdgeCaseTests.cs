using System.Net;
using System.Text;
using Faultline;
using Faultline.Interception;
using Faultline.Network;
using Faultline.Rewriter;
using Faultline.Testing;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Faultline.Tests;

public sealed class CoverageEdgeCaseTests
{
    [Fact]
    public void RewriterCli_HandlesValidAndInvalidArguments()
    {
        Assert.Equal(2, RewriterCli.Run(["--unknown"]));
        Assert.Equal(2, RewriterCli.Run([]));

        var tempDir = Path.Combine(Path.GetTempPath(), $"faultline-cli-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var tpa = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
                .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
                .Where(p => Path.GetFileName(p).StartsWith("System.", StringComparison.OrdinalIgnoreCase))
                .Select(p => (MetadataReference)MetadataReference.CreateFromFile(p))
                .ToArray();

            var compilation = CSharpCompilation.Create(
                "CliTarget",
                [CSharpSyntaxTree.ParseText("using System; public static class C { public static DateTime T() => DateTime.UtcNow; }")],
                tpa,
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

            var targetDll = Path.Combine(tempDir, "CliTarget.dll");
            Assert.True(compilation.Emit(targetDll).Success);

            var faultlineDll = typeof(SimWorld).Assembly.Location;
            Assert.Equal(0, RewriterCli.Run(["--faultline", faultlineDll, "--dir", tempDir, "--assemblies", "CliTarget"]));
            Assert.Equal(0, RewriterCli.Run(["--faultline", faultlineDll, "--file", targetDll]));
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Theory]
    [SimSeeds(42UL, 99UL)]
    public void SimSeedsExplicit_ReplaysSpecifiedSeeds(ulong seed)
    {
        Assert.True(seed is 42UL or 99UL);
        SimRunner.Replay(seed, sim => sim.DelayAsync(TimeSpan.FromMilliseconds(10)));
    }

    [Fact]
    public void SimRunnerAssertDeterministic_ThrowsOnNonDeterministicScenario()
    {
        var counter = 0;
        Assert.Throws<InvalidOperationException>(() =>
            SimRunner.AssertDeterministic(seed: 1, _ => Task.FromResult(++counter), runs: 2));
    }

    [Fact]
    public async Task InterceptionHooks_CoverAllRandomSchedulerTimeAndNetworkOverloads()
    {
        // Outside simulation pass-throughs
        _ = SimRandomHooks.NextInt();
        _ = SimRandomHooks.NextInt(10);
        _ = SimRandomHooks.NextInt(1, 10);
        _ = SimRandomHooks.NextDouble();
        SimRandomHooks.NextBytes(new byte[8]);
        SimRandomHooks.FillCryptoBytes(new byte[8]);
        _ = SimRandomHooks.GetCryptoBytes(8);
        _ = SimRandomHooks.CreateRandom().Next();
        _ = SimRandomHooks.GetSharedRandom().NextInt64();
        _ = SimRandomHooks.GetSharedRandom().NextDouble();
        _ = SimRandomHooks.GetSharedRandom().NextSingle();
        SimRandomHooks.GetSharedRandom().NextBytes(new byte[4]);
        SimRandomHooks.GetSharedRandom().NextBytes(new byte[4].AsSpan());

        using var realHandler = SimNetworkHooks.CreateSocketsHttpHandler();
        using var realClient = SimNetworkHooks.CreateHttpClient();
        Assert.NotNull(realHandler);
        Assert.NotNull(realClient);

        using var realCts = SimTimeHooks.CreateCancellationTokenSource(500);
        SimTimeHooks.CancelAfter(realCts, 500);
        _ = SimTimeHooks.GetNow();
        _ = SimTimeHooks.GetDateTimeOffsetNow();
        _ = SimTimeHooks.GetTickCount();
        _ = SimTimeHooks.GetTickCount64();

        await SimSchedulerHooks.Run(() => { });
        await SimSchedulerHooks.Run(() => Task.CompletedTask);
        Assert.Equal(7, await SimSchedulerHooks.Run(() => 7));
        Assert.Equal(8, await SimSchedulerHooks.Run(() => Task.FromResult(8)));
        var workRan = new TaskCompletionSource();
        SimSchedulerHooks.QueueUserWorkItem(_ => workRan.TrySetResult());
        await workRan.Task;

        // Inside simulation
        var world = new SimWorld(new SimWorldOptions
        {
            Seed = 123,
            SchedulingPolicy = SimSchedulingPolicy.Fifo,
        });

        world.Run(async sim =>
        {
            var host = sim.AddHost("h1", async h =>
            {
                Assert.Equal("h1", h.Name);
                _ = SimRandomHooks.NextInt();
                _ = SimRandomHooks.NextInt(10);
                _ = SimRandomHooks.NextInt(1, 10);
                _ = SimRandomHooks.NextDouble();
                SimRandomHooks.NextBytes(new byte[12]);

                var shared = SimRandomHooks.GetSharedRandom();
                _ = shared.Next();
                _ = shared.Next(10);
                _ = shared.Next(1, 10);
                _ = shared.NextInt64();
                _ = shared.NextDouble();
                _ = shared.NextSingle();
                shared.NextBytes(new byte[5]);
                shared.NextBytes(new byte[5].AsSpan());

                var local = SimRandomHooks.CreateRandom();
                _ = local.Next();
                _ = local.Next(10);
                _ = local.Next(1, 10);
                _ = local.NextInt64();
                _ = local.NextDouble();
                _ = local.NextSingle();
                local.NextBytes(new byte[5]);
                local.NextBytes(new byte[5].AsSpan());

                await SimSchedulerHooks.Run(() => { });
                await SimSchedulerHooks.Run(() => Task.CompletedTask);
                Assert.Equal(11, await SimSchedulerHooks.Run(() => 11));
                Assert.Equal(12, await SimSchedulerHooks.Run(() => Task.FromResult(12)));

                var queued = new TaskCompletionSource();
                SimSchedulerHooks.QueueUserWorkItem(_ => queued.TrySetResult());
                await queued.Task;

                using var simHandler = SimNetworkHooks.CreateSocketsHttpHandler();
                Assert.NotNull(simHandler.ConnectCallback);
            });

            await sim.DelayAsync(TimeSpan.FromSeconds(1));
            Assert.Equal("h1", host.Name);
        });
    }

    [Fact]
    public void SimFileSystem_ListFlushAllDeleteAndNotFound_WorkAsExpected()
    {
        var world = new SimWorld(seed: 200);

        world.Run(async sim =>
        {
            var host = sim.AddHost("fs");
            await host.FileSystem.WriteAllTextAsync("data/a.txt", "A", flush: false);
            await host.FileSystem.WriteAllTextAsync("data/b.txt", "B", flush: false);
            await host.FileSystem.WriteAllTextAsync("other/c.txt", "C", flush: true);

            Assert.Equal(["data/a.txt", "data/b.txt"], host.FileSystem.ListFiles("data/"));
            Assert.Equal(3, host.FileSystem.ListFiles().Count);

            await host.FileSystem.FlushAllAsync();
            await host.FileSystem.DeleteAsync("data/a.txt", flush: false);
            await host.FileSystem.DeleteAsync("data/b.txt", flush: true);

            Assert.False(host.FileSystem.Exists("data/a.txt"));
            Assert.False(host.FileSystem.Exists("data/b.txt"));

            // Crash rolls back the buffered delete of a.txt, while flushed delete of b.txt stays deleted.
            host.Crash();

            Assert.True(host.FileSystem.Exists("data/a.txt"));
            Assert.False(host.FileSystem.Exists("data/b.txt"));
            await Assert.ThrowsAsync<FileNotFoundException>(() => host.FileSystem.ReadAllBytesAsync("missing.bin"));
        });
    }

    [Fact]
    public void SimHttpMessageHandler_HandlesPostBodyHeadersAndMalformedResponses()
    {
        var world = new SimWorld(seed: 300);
        string? echoed = null;
        HttpStatusCode? status = null;

        world.Run(async sim =>
        {
            var server = sim.AddHost("srv", async host =>
            {
                using var listener = host.Listen(8080);

                // Request 1: POST echo
                using (var s1 = await listener.AcceptAsync(host.ShutdownToken))
                {
                    var buf = new byte[1024];
                    var n = await s1.ReadAsync(buf, host.ShutdownToken);
                    var req = Encoding.ASCII.GetString(buf, 0, n);
                    var bodyIdx = req.IndexOf("\r\n\r\n", StringComparison.Ordinal) + 4;
                    var body = req[bodyIdx..];
                    var resp =
                        "HTTP/1.1 201 Created\r\n" +
                        "X-Sim: yes\r\n" +
                        "Content-Type: text/plain\r\n" +
                        $"Content-Length: {body.Length}\r\n\r\n" +
                        body;
                    await s1.WriteAsync(Encoding.ASCII.GetBytes(resp), host.ShutdownToken);
                }

                // Request 2: Malformed HTTP response
                using (var s2 = await listener.AcceptAsync(host.ShutdownToken))
                {
                    _ = await s2.ReadAsync(new byte[256], host.ShutdownToken);
                    await s2.WriteAsync(Encoding.ASCII.GetBytes("NOT-HTTP"), host.ShutdownToken);
                }
            });

            var done = new TaskCompletionSource();
            sim.AddHost("cli", async _ =>
            {
                try
                {
                    await sim.YieldAsync();
                    using var client = new HttpClient(new SimHttpMessageHandler(sim, SimContext.CurrentHost), disposeHandler: true);
                    using var req = new HttpRequestMessage(HttpMethod.Post, "http://srv:8080/items")
                    {
                        Content = new StringContent("payload-123", Encoding.UTF8, "text/plain"),
                    };
                    req.Headers.Add("X-Trace", "abc");

                    using var resp = await client.SendAsync(req);
                    status = resp.StatusCode;
                    echoed = await resp.Content.ReadAsStringAsync();

                    await Assert.ThrowsAsync<HttpRequestException>(() => client.GetStringAsync("http://srv:8080/bad"));
                    server.Crash();
                    done.TrySetResult();
                }
                catch (Exception ex)
                {
                    done.TrySetException(ex);
                }
            });

            await done.Task;
        });

        Assert.Equal(HttpStatusCode.Created, status);
        Assert.Equal("payload-123", echoed);
    }

    [Fact]
    public void SimClockTimerChangeAndMaxStepsGuard_WorkDeterministically()
    {
        var world = new SimWorld(new SimWorldOptions { Seed = 400, MaxSteps = 5 });

        var ex = Assert.Throws<SimTimeoutException>(() =>
        {
            world.Run(async sim =>
            {
                for (var i = 0; i < 100; i++)
                {
                    await sim.YieldAsync();
                }
            });
        });

        Assert.Equal(400UL, ex.Seed);
        Assert.Equal(5, ex.StepCount);

        var timerFired = 0;
        var timerWorld = new SimWorld(seed: 401);
        timerWorld.Run(async sim =>
        {
            await using var timer = sim.Clock.CreateTimer(_ => timerFired++, null, TimeSpan.FromSeconds(10), Timeout.InfiniteTimeSpan);
            Assert.True(timer.Change(TimeSpan.FromSeconds(1), Timeout.InfiniteTimeSpan));
            await sim.DelayAsync(TimeSpan.FromSeconds(2));
        });

        Assert.Equal(1, timerFired);
    }
}
