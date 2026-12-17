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
    public void SimFileStream_CopyToCopyToAsyncReadWriteByteAndApmWorkDeterministically()
    {
        var world = new SimWorld(seed: 30021);
        world.Run(async sim =>
        {
            var host = sim.AddHost("fs-copy-host", async hostCtx =>
            {
                _ = hostCtx;
                using (var writer = SimFileHooks.CreateFileStream("bytes.bin", FileMode.Create, FileAccess.ReadWrite))
                {
                    writer.WriteByte((byte)'A');
                    writer.WriteByte((byte)'B');
                    writer.WriteByte((byte)'C');
                    writer.Write("DEFGHI"u8);
                    writer.Flush(flushToDisk: true);

                    writer.Position = 0;
                    Assert.Equal('A', writer.ReadByte());
                    Assert.Equal('B', writer.ReadByte());

                    // CopyTo from current Position -> MemoryStream
                    using var partial = new MemoryStream();
                    writer.CopyTo(partial);
                    Assert.Equal("CDEFGHI", Encoding.UTF8.GetString(partial.ToArray()));
                    Assert.Equal(-1, writer.ReadByte());

                    // CopyTo with explicit small bufferSize into another SimFileStream
                    writer.Position = 0;
                    using (var dst = SimFileHooks.CreateFileStream("copy-sync.bin", FileMode.Create, FileAccess.ReadWrite))
                    {
                        writer.CopyTo(dst, bufferSize: 2);
                        dst.Flush(flushToDisk: true);
                        dst.Position = 0;
                        using var check = new MemoryStream();
                        dst.CopyTo(check, bufferSize: 4);
                        Assert.Equal("ABCDEFGHI", Encoding.UTF8.GetString(check.ToArray()));
                    }

                    // CopyToAsync across SimFileStreams with virtual disk latency & small chunks
                    var copyThreadId = Environment.CurrentManagedThreadId;
                    writer.Position = 0;
                    using (var asyncDst = SimFileHooks.CreateFileStream("copy-async.bin", FileMode.Create, FileAccess.ReadWrite))
                    {
                        await writer.CopyToAsync(asyncDst, bufferSize: 3, CancellationToken.None);
                        Assert.Equal(copyThreadId, Environment.CurrentManagedThreadId);
                        Assert.Same(hostCtx, SimContext.CurrentHost);
                        await asyncDst.FlushAsync(CancellationToken.None);
                        asyncDst.Position = 0;
                        using var verify = new MemoryStream();
                        await asyncDst.CopyToAsync(verify);
                        Assert.Equal("ABCDEFGHI", Encoding.UTF8.GetString(verify.ToArray()));

                        // Empty remaining bytes fast-path
                        using var emptyDest = new MemoryStream();
                        await asyncDst.CopyToAsync(emptyDest, bufferSize: 4, CancellationToken.None);
                        Assert.Empty(emptyDest.ToArray());
                    }

                    // Mid-flight source disposal during CopyToAsync raises ObjectDisposedException cleanly
                    using (var midDisposeSrc = SimFileHooks.OpenRead("bytes.bin"))
                    using (var midDisposeDst = new MemoryStream())
                    {
                        var copyTask = midDisposeSrc.CopyToAsync(midDisposeDst, bufferSize: 2, CancellationToken.None);
                        midDisposeSrc.Dispose();
                        await Assert.ThrowsAsync<ObjectDisposedException>(() => copyTask);
                    }

                    // CopyTo / CopyToAsync argument & state validation
                    Assert.Throws<ArgumentNullException>(() => writer.CopyTo(null!));
                    Assert.Throws<ArgumentOutOfRangeException>(() => writer.CopyTo(new MemoryStream(), 0));
                    Assert.Throws<ArgumentNullException>(() => { _ = writer.CopyToAsync(null!, 16, CancellationToken.None); });
                    Assert.Throws<ArgumentOutOfRangeException>(() => { _ = writer.CopyToAsync(new MemoryStream(), -1, CancellationToken.None); });

                    using var readOnlyDest = new MemoryStream([1, 2], writable: false);
                    Assert.Throws<NotSupportedException>(() => writer.CopyTo(readOnlyDest));
                    Assert.Throws<NotSupportedException>(() => { _ = writer.CopyToAsync(readOnlyDest, 16, CancellationToken.None); });

                    var disposedDest = new MemoryStream();
                    disposedDest.Dispose();
                    Assert.Throws<ObjectDisposedException>(() => writer.CopyTo(disposedDest));

                    using var cts = new CancellationTokenSource();
                    await cts.CancelAsync();
                    writer.Position = 0;
                    await Assert.ThrowsAnyAsync<OperationCanceledException>(
                        () => writer.CopyToAsync(new MemoryStream(), 4, cts.Token));
                }

                // Write-only stream rejects CopyTo / ReadByte; read-only stream rejects WriteByte
                using (var writeOnly = SimFileHooks.OpenWrite("bytes.bin"))
                {
                    Assert.Throws<NotSupportedException>(() => writeOnly.CopyTo(new MemoryStream()));
                    Assert.Throws<NotSupportedException>(() => writeOnly.ReadByte());
                }

                using (var readOnly = SimFileHooks.OpenRead("bytes.bin"))
                {
                    Assert.Throws<NotSupportedException>(() => readOnly.WriteByte(1));
                }

                // Deterministic APM BeginWrite/EndWrite and BeginRead/EndRead (zero ThreadPool escape)
                var simThreadId = Environment.CurrentManagedThreadId;
                using (var apm = SimFileHooks.CreateFileStream("apm.bin", FileMode.Create, FileAccess.ReadWrite))
                using (var other = SimFileHooks.CreateFileStream("apm-other.bin", FileMode.Create, FileAccess.ReadWrite))
                {
                    var writeCallbackThread = -1;
                    object? writeStateSeen = null;
                    var writeData = Encoding.UTF8.GetBytes("apm-payload");
                    var writeAr = apm.BeginWrite(writeData, 0, writeData.Length, ar =>
                    {
                        writeCallbackThread = Environment.CurrentManagedThreadId;
                        writeStateSeen = ar.AsyncState;
                        Assert.True(ar.IsCompleted);
                        Assert.True(ar.CompletedSynchronously);
                        using (var handle = ar.AsyncWaitHandle)
                        {
                            Assert.True(handle.WaitOne(0));
                        }
                    }, "w-state");
                    Assert.Equal(simThreadId, writeCallbackThread);
                    Assert.Equal("w-state", writeStateSeen);
                    Assert.Throws<ArgumentException>(() => apm.EndRead(writeAr));
                    Assert.Throws<ArgumentException>(() => other.EndWrite(writeAr));
                    Assert.Throws<ArgumentException>(() => apm.EndWrite(Task.CompletedTask));
                    apm.EndWrite(writeAr);
                    Assert.Throws<InvalidOperationException>(() => apm.EndWrite(writeAr));
                    Assert.Throws<ArgumentNullException>(() => apm.EndWrite(null!));

                    // Disposing AsyncWaitHandle on prior APM result must not affect subsequent APM calls
                    apm.Position = 0;
                    var readBuf = new byte[32];
                    var readCallbackThread = -1;
                    var reentrantBytes = -1;
                    var readAr = apm.BeginRead(readBuf, 0, readBuf.Length, ar =>
                    {
                        readCallbackThread = Environment.CurrentManagedThreadId;
                        using (var handle = ar.AsyncWaitHandle)
                        {
                            Assert.True(handle.WaitOne(0));
                        }

                        reentrantBytes = apm.EndRead(ar);
                    }, "r-state");
                    Assert.Equal(simThreadId, readCallbackThread);
                    Assert.Equal("r-state", readAr.AsyncState);
                    Assert.Equal("apm-payload", Encoding.UTF8.GetString(readBuf, 0, reentrantBytes));
                    Assert.Throws<InvalidOperationException>(() => apm.EndRead(readAr));
                    Assert.Throws<ArgumentNullException>(() => apm.EndRead(null!));

                    // Callback-less BeginRead/EndRead
                    apm.Position = 0;
                    var noCallbackAr = apm.BeginRead(readBuf, 0, 3, callback: null, state: null);
                    Assert.Equal(3, apm.EndRead(noCallbackAr));
                }
            });

            await sim.DelayAsync(TimeSpan.FromSeconds(1));
            Assert.True(host.FileSystem.Exists("copy-sync.bin"));
            Assert.True(host.FileSystem.Exists("copy-async.bin"));
        });
    }

    [Fact]
    public void SimFileStream_UnsupportedOsHandleAndLockMembersThrowCleanExceptions()
    {
        var world = new SimWorld(seed: 30022);
        world.Run(async sim =>
        {
            _ = sim.AddHost("fs-unsupported-host", async hostCtx =>
            {
                _ = hostCtx;
                var fs = SimFileHooks.CreateFileStream("lock.bin", FileMode.Create, FileAccess.ReadWrite);
                Assert.Throws<NotSupportedException>(() => _ = fs.SafeFileHandle);
#pragma warning disable CS0618, CA1416 // Intentionally verifying Handle and Lock/Unlock overrides throw clean exceptions instead of NullReferenceException
                Assert.Throws<NotSupportedException>(() => _ = fs.Handle);
                Assert.Throws<NotSupportedException>(() => fs.Lock(0, 10));
                Assert.Throws<NotSupportedException>(() => fs.Unlock(0, 10));
                Assert.Throws<ArgumentOutOfRangeException>(() => fs.Lock(-1, 10));
                Assert.Throws<ArgumentOutOfRangeException>(() => fs.Unlock(0, -1));

                fs.Dispose();
                Assert.Throws<ObjectDisposedException>(() => _ = fs.SafeFileHandle);
                Assert.Throws<ObjectDisposedException>(() => _ = fs.Handle);
                Assert.Throws<ArgumentOutOfRangeException>(() => fs.Lock(-1, 1));
                Assert.Throws<ArgumentOutOfRangeException>(() => fs.Unlock(0, -1));
                Assert.Throws<ObjectDisposedException>(() => fs.Lock(0, 1));
                Assert.Throws<ObjectDisposedException>(() => fs.Unlock(0, 1));
#pragma warning restore CS0618, CA1416
                await Task.CompletedTask;
            });

            await sim.DelayAsync(TimeSpan.FromMilliseconds(50));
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
            Assert.False(SimTimerHooks.Change(t4, 10, -1));
        });

        Assert.Equal(4, hits);

        // Pass-through outside simulation
        using var outside = SimTimerHooks.CreateTimer(_ => { }, null, Timeout.Infinite, Timeout.Infinite);
        Assert.True(SimTimerHooks.Change(outside, Timeout.Infinite, Timeout.Infinite));
        await SimTimerHooks.DisposeAsync(outside);
        Assert.False(SimTimerHooks.Change(outside, 10, -1));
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

    [Fact]
    public async Task SimSocketOptionHooks_AndSyncDns_CoverSimulatedAndPassThrough()
    {
        var world = new SimWorld(seed: 3009);
        world.Run(async sim =>
        {
            var server = sim.AddHost("opt-srv", async _ =>
            {
                using var listener = SimSocketHooks.CreateSocket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
                SimSocketHooks.Bind(listener, new IPEndPoint(IPAddress.Any, 9400));
                SimSocketHooks.Listen(listener);

                for (var i = 0; i < 2; i++)
                {
                    using var accepted = await SimSocketHooks.AcceptAsync(listener);
                    using var stream = SimSocketOptionHooks.CreateNetworkStream(accepted, ownsSocket: true);
                    var buf = new byte[16];
                    var n = await stream.ReadAsync(buf);
                    await stream.WriteAsync(buf.AsMemory(0, n));
                    await stream.FlushAsync();
                }

                SimSocketHooks.Dispose(listener);
            });

            sim.AddHost("opt-cli", async host =>
            {
                await host.DelayAsync(TimeSpan.FromMilliseconds(5));

                // Sync DNS resolution inside simulation
                Assert.Equal([server.Address], SimNetworkHooks.GetHostAddresses("opt-srv"));
                Assert.Equal([server.Address], SimNetworkHooks.GetHostAddresses("opt-srv", AddressFamily.InterNetwork));
                Assert.Empty(SimNetworkHooks.GetHostAddresses("opt-srv", AddressFamily.InterNetworkV6));
                Assert.Equal([host.Address], SimNetworkHooks.GetHostAddresses("localhost"));
                Assert.Equal([IPAddress.Loopback], SimNetworkHooks.GetHostAddresses("127.0.0.1", AddressFamily.Unspecified));
                Assert.Throws<SocketException>(() => SimNetworkHooks.GetHostAddresses("no-such-host"));

                // Virtual socket metadata, options, Select, NetworkStream overloads
                using var sock = SimSocketHooks.CreateSocket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
                Assert.Equal(AddressFamily.InterNetwork, SimSocketOptionHooks.GetAddressFamily(sock));
                Assert.False(SimSocketOptionHooks.GetConnected(sock));
                Assert.Throws<IOException>(() => SimSocketOptionHooks.CreateNetworkStream(sock));
                Assert.Equal((int)SocketError.NotConnected, SimSocketOptionHooks.GetSocketOption(sock, SocketOptionLevel.Socket, SocketOptionName.Error));

                SimSocketOptionHooks.SetNoDelay(sock, true);
                Assert.True(SimSocketOptionHooks.GetNoDelay(sock));
                Assert.Equal(1, SimSocketOptionHooks.GetSocketOption(sock, SocketOptionLevel.Tcp, SocketOptionName.NoDelay));
                Assert.Equal(0, SimSocketOptionHooks.GetSocketOption(sock, SocketOptionLevel.Socket, SocketOptionName.KeepAlive));
                SimSocketOptionHooks.SetBlocking(sock, false);
                Assert.False(SimSocketOptionHooks.GetBlocking(sock));
                SimSocketOptionHooks.SetReceiveTimeout(sock, 1234);
                Assert.Equal(1234, SimSocketOptionHooks.GetReceiveTimeout(sock));
                SimSocketOptionHooks.SetSendTimeout(sock, 5678);
                Assert.Equal(5678, SimSocketOptionHooks.GetSendTimeout(sock));
                SimSocketOptionHooks.SetReceiveBufferSize(sock, 32768);
                Assert.Equal(32768, SimSocketOptionHooks.GetReceiveBufferSize(sock));
                SimSocketOptionHooks.SetSendBufferSize(sock, 16384);
                Assert.Equal(16384, SimSocketOptionHooks.GetSendBufferSize(sock));
                SimSocketOptionHooks.SetSocketOption(sock, SocketOptionLevel.Socket, SocketOptionName.KeepAlive, true);
                SimSocketOptionHooks.SetSocketOption(sock, SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveTime, 10);
                SimSocketOptionHooks.SetSocketOption(sock, SocketOptionLevel.Socket, SocketOptionName.Linger, new LingerOption(false, 0));
                SimSocketOptionHooks.SetSocketOption(sock, SocketOptionLevel.Socket, SocketOptionName.KeepAlive, new byte[4]);

                // Async connect + NetworkStream(Socket, bool)
                await SimSocketHooks.ConnectAsync(sock, new IPEndPoint(server.Address, 9400), CancellationToken.None);
                Assert.True(SimSocketOptionHooks.GetConnected(sock));
                Assert.Equal(0, SimSocketOptionHooks.GetSocketOption(sock, SocketOptionLevel.Socket, SocketOptionName.Error));

                var readList = new System.Collections.ArrayList { sock };
                var writeList = new System.Collections.ArrayList { sock };
                var errorList = new System.Collections.ArrayList { sock };
                SimSocketOptionHooks.Select(readList, writeList, errorList, 1000);
                Assert.Empty(readList);
                Assert.Single(writeList);
                Assert.Empty(errorList);

                using (var ns = SimSocketOptionHooks.CreateNetworkStream(sock, FileAccess.ReadWrite))
                {
                    await ns.WriteAsync("hello"u8.ToArray());
                    await ns.FlushAsync();
                    var reply = new byte[16];
                    var n = await ns.ReadAsync(reply);
                    Assert.Equal("hello", Encoding.UTF8.GetString(reply, 0, n));
                }

                // Sync Socket.Connect + NetworkStream(Socket)
                using var syncSock = SimSocketHooks.CreateSocket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
                SimSocketHooks.Connect(syncSock, new IPEndPoint(server.Address, 9400));
                Assert.True(SimSocketOptionHooks.GetConnected(syncSock));
                using var syncNs = SimSocketOptionHooks.CreateNetworkStream(syncSock);
                await syncNs.WriteAsync("sync"u8.ToArray());
                await syncNs.FlushAsync();
                var syncReply = new byte[16];
                var sn = await syncNs.ReadAsync(syncReply);
                Assert.Equal("sync", Encoding.UTF8.GetString(syncReply, 0, sn));
            });

            await sim.DelayAsync(TimeSpan.FromSeconds(2));
        });

        // Outside-simulation pass-through coverage
        Assert.NotEmpty(SimNetworkHooks.GetHostAddresses("127.0.0.1"));
        Assert.NotEmpty(SimNetworkHooks.GetHostAddresses("127.0.0.1", AddressFamily.InterNetwork));

        using var realListener = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        realListener.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        realListener.Listen(1);
        var ep = (IPEndPoint)realListener.LocalEndPoint!;
        using var realClient = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        Assert.Equal(AddressFamily.InterNetwork, SimSocketOptionHooks.GetAddressFamily(realClient));
        SimSocketOptionHooks.SetNoDelay(realClient, true);
        Assert.True(SimSocketOptionHooks.GetNoDelay(realClient));
        SimSocketOptionHooks.SetBlocking(realClient, true);
        Assert.True(SimSocketOptionHooks.GetBlocking(realClient));
        SimSocketOptionHooks.SetReceiveTimeout(realClient, 500);
        Assert.Equal(500, SimSocketOptionHooks.GetReceiveTimeout(realClient));
        SimSocketOptionHooks.SetSendTimeout(realClient, 500);
        Assert.Equal(500, SimSocketOptionHooks.GetSendTimeout(realClient));
        SimSocketOptionHooks.SetReceiveBufferSize(realClient, 16384);
        Assert.True(SimSocketOptionHooks.GetReceiveBufferSize(realClient) > 0);
        SimSocketOptionHooks.SetSendBufferSize(realClient, 16384);
        Assert.True(SimSocketOptionHooks.GetSendBufferSize(realClient) > 0);
        SimSocketOptionHooks.SetSocketOption(realClient, SocketOptionLevel.Socket, SocketOptionName.KeepAlive, true);
        SimSocketOptionHooks.SetSocketOption(realClient, SocketOptionLevel.Socket, SocketOptionName.KeepAlive, 1);
        SimSocketOptionHooks.SetSocketOption(realClient, SocketOptionLevel.Socket, SocketOptionName.Linger, new LingerOption(false, 0));
        SimSocketOptionHooks.SetSocketOption(realClient, SocketOptionLevel.Socket, SocketOptionName.KeepAlive, BitConverter.GetBytes(1));
        Assert.NotNull(SimSocketOptionHooks.GetSocketOption(realClient, SocketOptionLevel.Socket, SocketOptionName.Error));

        SimSocketHooks.Connect(realClient, ep);
        using var acceptedReal = await realListener.AcceptAsync();
        Assert.True(SimSocketOptionHooks.GetConnected(realClient));
        var realWrite = new System.Collections.ArrayList { realClient };
        SimSocketOptionHooks.Select(null, realWrite, null, 10_000);
        Assert.Single(realWrite);
        using var realStream = SimSocketOptionHooks.CreateNetworkStream(realClient, FileAccess.ReadWrite, ownsSocket: false);
        Assert.True(realStream.CanWrite);
    }
}
