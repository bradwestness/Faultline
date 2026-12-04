using System.Net;
using System.Net.Sockets;
using System.Text;
using Faultline;
using Faultline.Interception;
using Faultline.TestSubject;

namespace Faultline.Tests;

public sealed class VirtualPrimitivesTests
{
    [Fact]
    public void UnmodifiedFileStream_RespectsFsyncDurabilityAcrossCrashAndRestart()
    {
        var world = new SimWorld(seed: 3001);
        string? flushedRead = null;
        string? bufferedRead = null;
        bool flushedSurvived = false;
        bool bufferedSurvived = true;

        world.Run(async sim =>
        {
            var node = sim.AddHost("storage", async host =>
            {
                flushedRead = await UnmodifiedPrimitives.WriteAndReadFileStreamAsync("durable.dat", "committed", flushToDisk: true);
                bufferedRead = await UnmodifiedPrimitives.WriteAndReadFileStreamAsync("temp.dat", "unflushed", flushToDisk: false);
                await host.DelayAsync(TimeSpan.FromHours(1));
            });

            await sim.DelayAsync(TimeSpan.FromSeconds(1));
            node.Crash();
            flushedSurvived = node.FileSystem.Exists("durable.dat");
            bufferedSurvived = node.FileSystem.Exists("temp.dat");
        });

        Assert.Equal("committed", flushedRead);
        Assert.Equal("unflushed", bufferedRead);
        Assert.True(flushedSurvived);
        Assert.False(bufferedSurvived);
    }

    [Fact]
    public void SimFileStream_SupportsAllModesSeekSetLengthAndFileOpenHelpers()
    {
        var world = new SimWorld(seed: 3002);
        world.Run(async sim =>
        {
            var host = sim.AddHost("fs-host", async _ =>
            {
                await using (var fs = SimFileHooks.CreateFileStream("a.bin", FileMode.CreateNew))
                {
                    Assert.Equal("a.bin", fs.Name);
                    Assert.True(fs.IsAsync);
                    Assert.True(fs.CanRead);
                    Assert.True(fs.CanWrite);
                    Assert.True(fs.CanSeek);
                    fs.Write("hello"u8);
                    fs.Write(Encoding.UTF8.GetBytes(" world"), 0, 6);
                    fs.Flush();
                    fs.Flush(flushToDisk: true);
                    Assert.Equal(11, fs.Length);
                    Assert.Equal(11, fs.Position);
                    Assert.Equal(0, fs.Seek(0, SeekOrigin.Begin));
                    fs.SetLength(5);
                    Assert.Equal(5, fs.Length);

                    var buf = new byte[5];
                    Assert.Equal(5, fs.Read(buf, 0, 5));
                    Assert.Equal("hello", Encoding.UTF8.GetString(buf));

                    fs.Position = 0;
                    Span<byte> span = stackalloc byte[5];
                    Assert.Equal(5, fs.Read(span));
#pragma warning disable CA1835 // Intentionally exercising byte[] overload
                    await fs.WriteAsync(Encoding.UTF8.GetBytes("!"), 0, 1, CancellationToken.None);
#pragma warning restore CA1835
                    await fs.FlushAsync(CancellationToken.None);
                }

                Assert.Throws<IOException>(() => SimFileHooks.CreateFileStream("a.bin", FileMode.CreateNew));
                Assert.Throws<FileNotFoundException>(() => SimFileHooks.CreateFileStream("missing.bin", FileMode.Open));
                Assert.Throws<FileNotFoundException>(() => SimFileHooks.CreateFileStream("missing.bin", FileMode.Truncate));

                using (var append = SimFileHooks.CreateFileStream("a.bin", FileMode.Append))
                {
                    append.Write("+"u8);
                    Assert.Throws<NotSupportedException>(() => append.Read(new byte[1], 0, 1));
                    append.Flush(flushToDisk: true);
                }

                using (var readOnly = SimFileHooks.OpenRead("a.bin"))
                {
                    var buf = new byte[16];
#pragma warning disable CA1835 // Intentionally exercising byte[] overload
                    var n = await readOnly.ReadAsync(buf, 0, buf.Length, CancellationToken.None);
#pragma warning restore CA1835
                    Assert.Equal("hello!+", Encoding.UTF8.GetString(buf, 0, n));
                    Assert.Throws<NotSupportedException>(() => readOnly.Write([1], 0, 1));
                }

                using (var trunc = SimFileHooks.Open("a.bin", FileMode.Truncate, FileAccess.ReadWrite))
                {
                    Assert.Equal(0, trunc.Length);
                }

                using (var optStream = SimFileHooks.CreateFileStream(
                    "opts.bin",
                    new FileStreamOptions { Mode = FileMode.OpenOrCreate, Access = FileAccess.ReadWrite }))
                {
                    optStream.Write("ok"u8);
                    optStream.Flush(true);
                }

                using var created = SimFileHooks.Create("c.bin");
                using var opened = SimFileHooks.Open("c.bin", FileMode.OpenOrCreate);
                using var openedShare = SimFileHooks.Open("c.bin", FileMode.Open, FileAccess.ReadWrite, FileShare.Read);
                using var openedWrite = SimFileHooks.OpenWrite("c.bin");
                using var fsShare = SimFileHooks.CreateFileStream("c.bin", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read);
                using var fsBuf = SimFileHooks.CreateFileStream("c.bin", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read, 1024);
                using var fsOpts = SimFileHooks.CreateFileStream("c.bin", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read, 1024, FileOptions.Asynchronous);
                Assert.True(openedWrite.CanWrite);
                Assert.True(fsOpts.CanRead);
            });

            await sim.DelayAsync(TimeSpan.FromSeconds(1));
        });
    }

    [Fact]
    public void UnmodifiedSystemThreadingTimer_FiresDeterministicallyInVirtualTime()
    {
        var world = new SimWorld(seed: 3003);
        var ticks = 0;

        world.Run(async sim =>
        {
            ticks = await UnmodifiedPrimitives.RunPeriodicTimerAsync(dueMs: 100, periodMs: 100, waitMs: 550);
        });

        Assert.Equal(5, ticks);
    }

    [Fact]
    public async Task SimTimerHooks_SupportsAllOverloadsChangeAndDisposeAsync()
    {
        var world = new SimWorld(seed: 3004);
        var hits = 0;

        world.Run(async sim =>
        {
            using var t1 = SimTimerHooks.CreateTimer(_ => hits++);
            Assert.True(SimTimerHooks.Change(t1, TimeSpan.FromMilliseconds(50), Timeout.InfiniteTimeSpan));

            using var t2 = SimTimerHooks.CreateTimer(_ => hits++, null, 20L, -1L);
            using var t3 = SimTimerHooks.CreateTimer(_ => hits++, null, 30u, uint.MaxValue);
            await using var t4 = SimTimerHooks.CreateTimer(_ => hits++, null, TimeSpan.FromMilliseconds(40), Timeout.InfiniteTimeSpan);
            Assert.True(SimTimerHooks.Change(t2, 25L, -1L));
            Assert.True(SimTimerHooks.Change(t3, 35u, uint.MaxValue));

            await sim.DelayAsync(TimeSpan.FromMilliseconds(200));
            SimTimerHooks.Dispose(t1);
            Assert.False(SimTimerHooks.Change(t1, 10, -1));
            await SimTimerHooks.DisposeAsync(t4);
        });

        Assert.Equal(4, hits);

        // Pass-through outside simulation
        using var outside = SimTimerHooks.CreateTimer(_ => { }, null, Timeout.Infinite, Timeout.Infinite);
        Assert.True(SimTimerHooks.Change(outside, Timeout.Infinite, Timeout.Infinite));
        await SimTimerHooks.DisposeAsync(outside);
    }

    [Fact]
    public void UnmodifiedTcpClientAndListener_CommunicateDeterministicallyOverSimNetwork()
    {
        var world = new SimWorld(seed: 3005);
        string? replyByName = null;
        string? replyByIp = null;
        bool partitionedFailed = false;

        world.Run(async sim =>
        {
            var server = sim.AddHost("echo-srv", async host =>
            {
                await UnmodifiedPrimitives.RunTcpEchoServerAsync(9000, host.ShutdownToken);
                await UnmodifiedPrimitives.RunTcpEchoServerAsync(9001, host.ShutdownToken);
            });

            sim.AddHost("echo-cli", async host =>
            {
                await host.DelayAsync(TimeSpan.FromMilliseconds(10));
                replyByName = await UnmodifiedPrimitives.SendTcpEchoAsync("echo-srv", 9000, "hello-tcp", host.ShutdownToken);

                // Also verify connecting directly via virtual IPAddress & TcpClient hooks
                using var ipClient = SimTcpHooks.CreateTcpClient(AddressFamily.InterNetwork);
                Assert.False(SimTcpHooks.GetConnected(ipClient));
                await SimTcpHooks.ConnectAsync(ipClient, new IPEndPoint(server.Address, 9001), host.ShutdownToken);
                Assert.True(SimTcpHooks.GetConnected(ipClient));
                using var stream = SimTcpHooks.GetStream(ipClient);
                await stream.WriteAsync("ip-ping"u8.ToArray(), host.ShutdownToken);
                var buf = new byte[32];
                var n = await stream.ReadAsync(buf, host.ShutdownToken);
                replyByIp = Encoding.UTF8.GetString(buf, 0, n);
                SimTcpHooks.CloseClient(ipClient);

                // Partitioned connect must fail with SocketException
                sim.Network.Partition("echo-cli", "echo-srv");
                try
                {
                    await UnmodifiedPrimitives.SendTcpEchoAsync("echo-srv", 9000, "blocked", host.ShutdownToken);
                }
                catch (SocketException)
                {
                    partitionedFailed = true;
                }
            });

            await sim.DelayAsync(TimeSpan.FromSeconds(5));
        });

        Assert.Equal("hello-tcp", replyByName);
        Assert.Equal("ip-ping", replyByIp);
        Assert.True(partitionedFailed);
    }

    [Fact]
    public void UnmodifiedRawSockets_CommunicateDeterministicallyOverSimNetwork()
    {
        var world = new SimWorld(seed: 3006);
        string? replyByName = null;
        string? replyByEndPoint = null;

        world.Run(async sim =>
        {
            var server = sim.AddHost("sock-srv", async host =>
            {
                await UnmodifiedPrimitives.RunRawSocketEchoServerAsync(9100, host.ShutdownToken);
                await UnmodifiedPrimitives.RunRawSocketEchoServerAsync(9101, host.ShutdownToken);
            });

            sim.AddHost("sock-cli", async host =>
            {
                await host.DelayAsync(TimeSpan.FromMilliseconds(10));
                replyByName = await UnmodifiedPrimitives.SendRawSocketEchoAsync("sock-srv", 9100, "raw-socket", host.ShutdownToken);

                using var sock = SimSocketHooks.CreateSocket(SocketType.Stream, ProtocolType.Tcp);
                await SimSocketHooks.ConnectAsync(sock, new IPEndPoint(server.Address, 9101), host.ShutdownToken);
                _ = await SimSocketHooks.SendAsync(sock, new ArraySegment<byte>(Encoding.UTF8.GetBytes("ep-echo")), SocketFlags.None);
                var buf = new byte[32];
                var n = await SimSocketHooks.ReceiveAsync(sock, new ArraySegment<byte>(buf), SocketFlags.None);
                replyByEndPoint = Encoding.UTF8.GetString(buf, 0, n);
                SimSocketHooks.Close(sock);
            });

            await sim.DelayAsync(TimeSpan.FromSeconds(5));
        });

        Assert.Equal("raw-socket", replyByName);
        Assert.Equal("ep-echo", replyByEndPoint);
    }

    [Fact]
    public async Task SimTcpHooksAndSimNetworkStream_CoverOverloadsAndPassThrough()
    {
        var world = new SimWorld(seed: 3007);
        world.Run(async sim =>
        {
            var server = sim.AddHost("tcp-srv", async _ =>
            {
                var listener = SimTcpHooks.CreateTcpListener(new IPEndPoint(IPAddress.Any, 9200));
                Assert.Throws<InvalidOperationException>(() => SimTcpHooks.AcceptTcpClientAsync(listener).GetAwaiter().GetResult());
                SimTcpHooks.StartListener(listener, 10);
                var ep = Assert.IsType<IPEndPoint>(SimTcpHooks.GetLocalEndpoint(listener));
                Assert.Equal(9200, ep.Port);

                using var accepted = await SimTcpHooks.AcceptTcpClientAsync(listener);
                await using var srvStream = SimTcpHooks.GetStream(accepted);
                Assert.True(srvStream.CanRead);
                Assert.True(srvStream.CanWrite);
                Assert.False(srvStream.CanSeek);

                var buf = new byte[16];
                var total = 0;
#pragma warning disable CA1835 // Intentionally exercising byte[] overload on SimNetworkStream
                while (total < 4)
                {
                    var n = await srvStream.ReadAsync(buf, 0, buf.Length, CancellationToken.None);
                    if (n == 0)
                    {
                        break;
                    }

                    await srvStream.WriteAsync(buf, 0, n, CancellationToken.None);
                    total += n;
                }
#pragma warning restore CA1835
                srvStream.Flush();
                await srvStream.FlushAsync(CancellationToken.None);
                SimTcpHooks.StopListener(listener);
                SimTcpHooks.DisposeListener(listener);
            });

            sim.AddHost("tcp-cli", async host =>
            {
                await host.DelayAsync(TimeSpan.FromMilliseconds(5));
                using var unconn = SimTcpHooks.CreateTcpClient();
                Assert.Throws<InvalidOperationException>(() => SimTcpHooks.GetStream(unconn));
                SimTcpHooks.DisposeClient(unconn);

                using var client = SimTcpHooks.CreateTcpClient();
                await SimTcpHooks.ConnectAsync(client, server.Address, 9200);
                await using var stream = SimTcpHooks.GetStream(client);
                stream.Write("ab"u8);
                stream.Write("cd"u8.ToArray(), 0, 2);
                await host.DelayAsync(TimeSpan.FromMilliseconds(50));
                Assert.True(stream.DataAvailable);

                var b1 = new byte[2];
                Assert.Throws<NotSupportedException>(() => stream.Read(b1, 0, 2));
                Assert.Equal(2, await stream.ReadAsync(b1.AsMemory(0, 2)));
                var b2 = new byte[2];
                Assert.Equal(2, await stream.ReadAsync(b2.AsMemory(0, 2)));
                Assert.Equal("abcd", Encoding.UTF8.GetString(b1) + Encoding.UTF8.GetString(b2));
                SimTcpHooks.DisposeClient(client);
            });

            await sim.DelayAsync(TimeSpan.FromSeconds(2));
        });

        // Outside-simulation pass-through checks
        using var outsideClient = SimTcpHooks.CreateTcpClient();
        using var outsideClientFamily = SimTcpHooks.CreateTcpClient(AddressFamily.InterNetwork);
        Assert.False(SimTcpHooks.GetConnected(outsideClient));
        SimTcpHooks.CloseClient(outsideClient);
        SimTcpHooks.DisposeClient(outsideClientFamily);

        var outsideListener = SimTcpHooks.CreateTcpListener(IPAddress.Loopback, 0);
        SimTcpHooks.StartListener(outsideListener);
        Assert.NotNull(SimTcpHooks.GetLocalEndpoint(outsideListener));
        SimTcpHooks.StopListener(outsideListener);
        SimTcpHooks.DisposeListener(outsideListener);
        await Task.CompletedTask;
    }

    [Fact]
    public async Task SimSocketHooks_CoverOverloadsAndPassThrough()
    {
        var world = new SimWorld(seed: 3008);
        world.Run(async sim =>
        {
            var server = sim.AddHost("s-srv", async _ =>
            {
                using var listener = SimSocketHooks.CreateSocket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
                Assert.Throws<InvalidOperationException>(() => SimSocketHooks.AcceptAsync(listener).GetAwaiter().GetResult());
                Assert.Throws<NotSupportedException>(() => SimSocketHooks.Bind(listener, new DnsEndPoint("s-srv", 9300)));
                SimSocketHooks.Bind(listener, new IPEndPoint(IPAddress.Any, 9300));
                SimSocketHooks.Listen(listener);

                using var accepted = await SimSocketHooks.AcceptAsync(listener);
                var buf = new byte[16];
                var n = await SimSocketHooks.ReceiveAsync(accepted, buf, CancellationToken.None);
                var sent = await SimSocketHooks.SendAsync(accepted, buf.AsMemory(0, n), CancellationToken.None);
                Assert.Equal(n, sent);
                SimSocketHooks.Dispose(accepted);
                SimSocketHooks.Dispose(listener);
            });

            sim.AddHost("s-cli", async host =>
            {
                await host.DelayAsync(TimeSpan.FromMilliseconds(5));
                using var unconn = SimSocketHooks.CreateSocket(SocketType.Stream, ProtocolType.Tcp);
                await Assert.ThrowsAsync<SocketException>(() => SimSocketHooks.ReceiveAsync(unconn, new byte[4], CancellationToken.None).AsTask());
                await Assert.ThrowsAsync<SocketException>(() => SimSocketHooks.SendAsync(unconn, new byte[4], CancellationToken.None).AsTask());
                SimSocketHooks.Dispose(unconn);

                using var sock = SimSocketHooks.CreateSocket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
                await SimSocketHooks.ConnectAsync(sock, new DnsEndPoint("s-srv", 9300));
                _ = await SimSocketHooks.SendAsync(sock, "ping"u8.ToArray(), CancellationToken.None);
                var buf = new byte[16];
                var n = await SimSocketHooks.ReceiveAsync(sock, buf, CancellationToken.None);
                Assert.Equal("ping", Encoding.UTF8.GetString(buf, 0, n));
                SimSocketHooks.Dispose(sock);
            });

            await sim.DelayAsync(TimeSpan.FromSeconds(2));
        });

        // Outside-simulation pass-through checks
        using var outside1 = SimSocketHooks.CreateSocket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        using var outside2 = SimSocketHooks.CreateSocket(SocketType.Stream, ProtocolType.Tcp);
        SimSocketHooks.Bind(outside1, new IPEndPoint(IPAddress.Loopback, 0));
        SimSocketHooks.Listen(outside1);
        SimSocketHooks.Close(outside1);
        SimSocketHooks.Dispose(outside2);
        await Task.CompletedTask;
    }
}
