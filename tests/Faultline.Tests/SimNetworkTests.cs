using System.Diagnostics;
using System.Net.Sockets;
using System.Text;
using Faultline;
using Faultline.TestSubject;

namespace Faultline.Tests;

public sealed class SimNetworkTests
{
    [Fact]
    public void VirtualTcpEcho_AdvancesVirtualTimeByExactLinkLatency()
    {
        var world = new SimWorld(seed: 10);
        world.Network.SetLatency("client", "server", TimeSpan.FromMilliseconds(20), TimeSpan.FromMilliseconds(20));
        world.Network.SetLatency("server", "client", TimeSpan.FromMilliseconds(30), TimeSpan.FromMilliseconds(30));

        string? reply = null;

        world.Run(async sim =>
        {
            sim.AddHost("server", async host =>
            {
                using var listener = host.Listen(8080);
                using var stream = await listener.AcceptAsync(host.ShutdownToken);
                var buf = new byte[64];
                var n = await stream.ReadAsync(buf, host.ShutdownToken);
                var msg = Encoding.UTF8.GetString(buf, 0, n);
                await stream.WriteAsync(Encoding.UTF8.GetBytes("echo:" + msg), host.ShutdownToken);
            });

            var client = sim.AddHost("client");
            await sim.YieldAsync();

            using var conn = await client.ConnectAsync("server", 8080);
            await conn.WriteAsync(Encoding.UTF8.GetBytes("hello"));
            var buf = new byte[64];
            var n = await conn.ReadAsync(buf);
            reply = Encoding.UTF8.GetString(buf, 0, n);
        });

        Assert.Equal("echo:hello", reply);
        // Connect (20ms) + Write client->server (20ms) + Write server->client (30ms) = 70ms
        Assert.Equal(TimeSpan.FromMilliseconds(70), world.Elapsed);
    }

    [Fact]
    public void NetworkPartition_BlocksConnectUntilHealed()
    {
        var world = new SimWorld(seed: 20);
        string? secondReply = null;

        world.Run(async sim =>
        {
            sim.AddHost("server", async host =>
            {
                using var listener = host.Listen(9000);
                while (!host.ShutdownToken.IsCancellationRequested)
                {
                    using var stream = await listener.AcceptAsync(host.ShutdownToken);
                    await stream.WriteAsync(Encoding.UTF8.GetBytes("ok"), host.ShutdownToken);
                }
            });

            var client = sim.AddHost("client");
            await sim.YieldAsync();

            sim.Network.Partition("client", "server");
            await Assert.ThrowsAsync<SocketException>(() => client.ConnectAsync("server", 9000));

            sim.Network.Heal("client", "server");
            using var conn = await client.ConnectAsync("server", 9000);
            var buf = new byte[16];
            var n = await conn.ReadAsync(buf);
            secondReply = Encoding.UTF8.GetString(buf, 0, n);

            sim.GetHost("server").Crash();
        });

        Assert.Equal("ok", secondReply);
    }

    [Fact]
    public void HostCrash_AbortsActiveConnectionsWithReset_AndRestartRebindsPort()
    {
        var world = new SimWorld(seed: 30);
        string? afterRestart = null;

        world.Run(async sim =>
        {
            var generation = 0;
            var server = sim.AddHost("server", async host =>
            {
                var myGen = ++generation;
                using var listener = host.Listen(7000);
                while (!host.ShutdownToken.IsCancellationRequested)
                {
                    var stream = await listener.AcceptAsync(host.ShutdownToken);
                    if (myGen == 1)
                    {
                        // Hold connection open until crashed.
                        await host.DelayAsync(TimeSpan.FromMinutes(10));
                    }
                    else
                    {
                        using (stream)
                        {
                            await stream.WriteAsync(Encoding.UTF8.GetBytes($"gen-{myGen}"), host.ShutdownToken);
                        }
                    }
                }
            });

            var client = sim.AddHost("client");
            await sim.YieldAsync();

            using var activeConn = await client.ConnectAsync("server", 7000);
            var readTask = activeConn.ReadAsync(new byte[16]).AsTask();

            await sim.DelayAsync(TimeSpan.FromMilliseconds(50));
            server.Crash();

            await Assert.ThrowsAsync<IOException>(() => readTask);
            await Assert.ThrowsAsync<SocketException>(() => client.ConnectAsync("server", 7000));

            server.Restart();
            await sim.YieldAsync();

            using var freshConn = await client.ConnectAsync("server", 7000);
            var buf = new byte[16];
            var n = await freshConn.ReadAsync(buf);
            afterRestart = Encoding.UTF8.GetString(buf, 0, n);

            server.Crash();
        });

        Assert.Equal("gen-2", afterRestart);
    }

    [Fact]
    public void UnmodifiedHttpClient_RunsOverSimNetwork_AndSurvivesPartitionHeal()
    {
        var world = new SimWorld(seed: 42);
        world.Network.DefaultLink.MinLatency = TimeSpan.FromMilliseconds(5);
        world.Network.DefaultLink.MaxLatency = TimeSpan.FromMilliseconds(15);

        string? bodyBeforePartition = null;
        string? bodyAfterHeal = null;
        var failedDuringPartition = false;

        world.Run(async sim =>
        {
            var server = sim.AddHost("api", async host =>
            {
                using var listener = host.Listen(80);
                var count = 0;
                while (!host.ShutdownToken.IsCancellationRequested)
                {
                    using var stream = await listener.AcceptAsync(host.ShutdownToken);
                    var reqBuf = new byte[1024];
                    _ = await stream.ReadAsync(reqBuf, host.ShutdownToken);

                    var payload = $"pong-{++count}";
                    var response =
                        "HTTP/1.1 200 OK\r\n" +
                        "Content-Type: text/plain\r\n" +
                        $"Content-Length: {payload.Length}\r\n" +
                        "Connection: close\r\n\r\n" +
                        payload;

                    await stream.WriteAsync(Encoding.ASCII.GetBytes(response), host.ShutdownToken);
                }
            });

            var callerDone = new TaskCompletionSource();
            var caller = sim.AddHost("caller", async _ =>
            {
                try
                {
                    await sim.YieldAsync();

                    bodyBeforePartition = await UnmodifiedNetworkClient.FetchAsync("http://api/ping");

                    sim.Network.Partition("caller", "api");
                    try
                    {
                        await UnmodifiedNetworkClient.FetchAsync("http://api/ping");
                    }
                    catch (HttpRequestException)
                    {
                        failedDuringPartition = true;
                    }

                    sim.Network.HealAll();
                    bodyAfterHeal = await UnmodifiedNetworkClient.FetchAsync("http://api/ping");
                    server.Crash();
                    callerDone.TrySetResult();
                }
                catch (Exception ex)
                {
                    callerDone.TrySetException(ex);
                }
            });

            await callerDone.Task;
        });

        Assert.Equal("pong-1", bodyBeforePartition);
        Assert.True(failedDuringPartition);
        Assert.Equal("pong-2", bodyAfterHeal);
    }

    [Fact]
    public void UnmodifiedCancelAfter_FiresInVirtualTimeInstantaneously()
    {
        var sw = Stopwatch.StartNew();
        var world = new SimWorld(seed: 99);

        var cancelled = world.Run(_ => UnmodifiedNetworkClient.WaitUntilCancelledAfterAsync(TimeSpan.FromMinutes(5)));

        sw.Stop();
        Assert.True(cancelled);
        Assert.Equal(TimeSpan.FromMinutes(5), world.Elapsed);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(1), $"Expected virtual CancelAfter, took {sw.Elapsed}");
    }

    [Fact]
    public void SimStream_PreservesStrictTcpFifoOrder_UnderCoalescedScheduleExplorationAndPct()
    {
        static async Task Scenario(SimWorld sim)
        {
            var srv = sim.AddHost("srv");
            var cli = sim.AddHost("cli");
            sim.Network.SetLatency("srv", "cli", TimeSpan.FromMilliseconds(5), TimeSpan.FromMilliseconds(5));

            var listening = new TaskCompletionSource();
            var serverTask = srv.RunTaskAsync(async () =>
            {
                using var listener = srv.Listen(5000);
                listening.TrySetResult();
                await using var stream = await listener.AcceptAsync();
                // Five back-to-back writes landing at identical virtual delivery timestamps must stay strictly FIFO.
                for (byte b = 1; b <= 5; b++)
                {
                    await stream.WriteAsync(new[] { b });
                }
            });

            var clientTask = cli.RunTaskAsync(async () =>
            {
                await listening.Task;
                await using var stream = await cli.ConnectAsync("srv", 5000);
                var received = new List<byte>();
                var buf = new byte[16];
                while (true)
                {
                    var n = await stream.ReadAsync(buf);
                    if (n == 0)
                    {
                        break;
                    }

                    for (var i = 0; i < n; i++)
                    {
                        received.Add(buf[i]);
                    }
                }

                Assert.Equal(new byte[] { 1, 2, 3, 4, 5 }, received.ToArray());
            });

            await Task.WhenAll(serverTask, clientTask);
        }

        var bounded = Testing.SimRunner.ExploreSchedules(
            Scenario,
            new Testing.SimScheduleExplorationOptions
            {
                Strategy = Testing.SimScheduleExplorationStrategy.BoundedPreemption,
                MaxPreemptions = 2,
                MaxSchedules = 100,
                CoalesceSimultaneousTimers = true,
            });
        Assert.True(bounded.SchedulesExplored > 1);

        var pct = Testing.SimRunner.ExploreSchedules(
            Scenario,
            new Testing.SimScheduleExplorationOptions
            {
                Strategy = Testing.SimScheduleExplorationStrategy.Pct,
                PctBugDepth = 3,
                MaxSchedules = 30,
                CoalesceSimultaneousTimers = true,
            });
        Assert.Equal(30, pct.SchedulesExplored);
    }
}
