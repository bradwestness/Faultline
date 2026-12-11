using System.Collections;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Faultline.Interception;
using Faultline.Testing;

namespace Faultline.Tests;

public sealed class ExpandedBclInterceptionTests
{
    private static readonly int[] ShuffleTemplate = [1, 2, 3, 4, 5];

    [Fact]
    public async Task SimContinuationStateHooks_AllStateContinueWithAndTaskFactoryT_WorkInAndOutOfSim()
    {
        var simResult = SimRunner.AssertDeterministic(
            seed: 101,
            runs: 2,
            scenario: async sim =>
            {
                var acc = 0;
                var baseTask = sim.DelayAsync(TimeSpan.FromMilliseconds(1));

                await SimContinuationStateHooks.ContinueWith(baseTask, (_, s) => acc += (int)s!, 1);
                await SimContinuationStateHooks.ContinueWith(baseTask, (_, s) => acc += (int)s!, 2, CancellationToken.None);
                await SimContinuationStateHooks.ContinueWith(baseTask, (_, s) => acc += (int)s!, 3, TaskContinuationOptions.LongRunning);
                await SimContinuationStateHooks.ContinueWith(baseTask, (_, s) => acc += (int)s!, 4, TaskScheduler.Default);
                await SimContinuationStateHooks.ContinueWith(baseTask, (_, s) => acc += (int)s!, 5, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);

                acc += await SimContinuationStateHooks.ContinueWith(baseTask, (_, s) => (int)s!, 6);
                acc += await SimContinuationStateHooks.ContinueWith(baseTask, (_, s) => (int)s!, 7, CancellationToken.None);
                acc += await SimContinuationStateHooks.ContinueWith(baseTask, (_, s) => (int)s!, 8, TaskContinuationOptions.None);
                acc += await SimContinuationStateHooks.ContinueWith(baseTask, (_, s) => (int)s!, 9, TaskScheduler.Default);
                acc += await SimContinuationStateHooks.ContinueWith(baseTask, (_, s) => (int)s!, 10, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);

                var typedTask = Task.FromResult(1);
                await SimContinuationStateHooks.ContinueWith(typedTask, (t, s) => acc += t.Result + (int)s!, 1);
                await SimContinuationStateHooks.ContinueWith(typedTask, (t, s) => acc += t.Result + (int)s!, 2, CancellationToken.None);
                await SimContinuationStateHooks.ContinueWith(typedTask, (t, s) => acc += t.Result + (int)s!, 3, TaskContinuationOptions.None);
                await SimContinuationStateHooks.ContinueWith(typedTask, (t, s) => acc += t.Result + (int)s!, 4, TaskScheduler.Default);
                await SimContinuationStateHooks.ContinueWith(typedTask, (t, s) => acc += t.Result + (int)s!, 5, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);

                acc += await SimContinuationStateHooks.ContinueWith(typedTask, (t, s) => t.Result + (int)s!, 1);
                acc += await SimContinuationStateHooks.ContinueWith(typedTask, (t, s) => t.Result + (int)s!, 2, CancellationToken.None);
                acc += await SimContinuationStateHooks.ContinueWith(typedTask, (t, s) => t.Result + (int)s!, 3, TaskContinuationOptions.None);
                acc += await SimContinuationStateHooks.ContinueWith(typedTask, (t, s) => t.Result + (int)s!, 4, TaskScheduler.Default);
                acc += await SimContinuationStateHooks.ContinueWith(typedTask, (t, s) => t.Result + (int)s!, 5, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);

                var factory = new TaskFactory<int>();
                acc += await SimContinuationStateHooks.StartNew(factory, () => 1);
                acc += await SimContinuationStateHooks.StartNew(factory, () => 2, CancellationToken.None);
                acc += await SimContinuationStateHooks.StartNew(factory, () => 3, TaskCreationOptions.LongRunning);
                acc += await SimContinuationStateHooks.StartNew(factory, () => 4, CancellationToken.None, TaskCreationOptions.None, TaskScheduler.Default);
                acc += await SimContinuationStateHooks.StartNew(factory, s => (int)s!, 5);
                acc += await SimContinuationStateHooks.StartNew(factory, s => (int)s!, 6, CancellationToken.None);
                acc += await SimContinuationStateHooks.StartNew(factory, s => (int)s!, 7, TaskCreationOptions.RunContinuationsAsynchronously);
                acc += await SimContinuationStateHooks.StartNew(factory, s => (int)s!, 8, CancellationToken.None, TaskCreationOptions.None, TaskScheduler.Default);

                var seq = YieldValuesAsync().WithCancellation(CancellationToken.None);
                await foreach (var value in SimContinuationStateHooks.ConfigureAwait(in seq, false))
                {
                    acc += value;
                }

                return acc;
            });

        Assert.Equal(161, simResult);

        // Pass-through outside simulation
        var outSum = 0;
        var completed = Task.CompletedTask;
        await SimContinuationStateHooks.ContinueWith(completed, (_, s) => outSum += (int)s!, 1);
        await SimContinuationStateHooks.ContinueWith(completed, (_, s) => outSum += (int)s!, 1, CancellationToken.None);
        await SimContinuationStateHooks.ContinueWith(completed, (_, s) => outSum += (int)s!, 1, TaskContinuationOptions.None);
        await SimContinuationStateHooks.ContinueWith(completed, (_, s) => outSum += (int)s!, 1, TaskScheduler.Default);
        await SimContinuationStateHooks.ContinueWith(completed, (_, s) => outSum += (int)s!, 1, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
        outSum += await SimContinuationStateHooks.ContinueWith(completed, (_, s) => (int)s!, 1);
        outSum += await SimContinuationStateHooks.ContinueWith(completed, (_, s) => (int)s!, 1, CancellationToken.None);
        outSum += await SimContinuationStateHooks.ContinueWith(completed, (_, s) => (int)s!, 1, TaskContinuationOptions.None);
        outSum += await SimContinuationStateHooks.ContinueWith(completed, (_, s) => (int)s!, 1, TaskScheduler.Default);
        outSum += await SimContinuationStateHooks.ContinueWith(completed, (_, s) => (int)s!, 1, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);

        var tInt = Task.FromResult(1);
        await SimContinuationStateHooks.ContinueWith(tInt, (t, s) => outSum += t.Result + (int)s!, 0);
        await SimContinuationStateHooks.ContinueWith(tInt, (t, s) => outSum += t.Result + (int)s!, 0, CancellationToken.None);
        await SimContinuationStateHooks.ContinueWith(tInt, (t, s) => outSum += t.Result + (int)s!, 0, TaskContinuationOptions.None);
        await SimContinuationStateHooks.ContinueWith(tInt, (t, s) => outSum += t.Result + (int)s!, 0, TaskScheduler.Default);
        await SimContinuationStateHooks.ContinueWith(tInt, (t, s) => outSum += t.Result + (int)s!, 0, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
        outSum += await SimContinuationStateHooks.ContinueWith(tInt, (t, s) => t.Result + (int)s!, 0);
        outSum += await SimContinuationStateHooks.ContinueWith(tInt, (t, s) => t.Result + (int)s!, 0, CancellationToken.None);
        outSum += await SimContinuationStateHooks.ContinueWith(tInt, (t, s) => t.Result + (int)s!, 0, TaskContinuationOptions.None);
        outSum += await SimContinuationStateHooks.ContinueWith(tInt, (t, s) => t.Result + (int)s!, 0, TaskScheduler.Default);
        outSum += await SimContinuationStateHooks.ContinueWith(tInt, (t, s) => t.Result + (int)s!, 0, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);

        var outFactory = new TaskFactory<int>();
        outSum += await SimContinuationStateHooks.StartNew(outFactory, () => 1);
        outSum += await SimContinuationStateHooks.StartNew(outFactory, () => 1, CancellationToken.None);
        outSum += await SimContinuationStateHooks.StartNew(outFactory, () => 1, TaskCreationOptions.None);
        outSum += await SimContinuationStateHooks.StartNew(outFactory, () => 1, CancellationToken.None, TaskCreationOptions.None, TaskScheduler.Default);
        outSum += await SimContinuationStateHooks.StartNew(outFactory, s => (int)s!, 1);
        outSum += await SimContinuationStateHooks.StartNew(outFactory, s => (int)s!, 1, CancellationToken.None);
        outSum += await SimContinuationStateHooks.StartNew(outFactory, s => (int)s!, 1, TaskCreationOptions.None);
        outSum += await SimContinuationStateHooks.StartNew(outFactory, s => (int)s!, 1, CancellationToken.None, TaskCreationOptions.None, TaskScheduler.Default);

        Assert.Equal(28, outSum);
    }

    [Fact]
    public void SimCryptoRandomHooks_AndTimeProviderFrequency_AndTimerDisposeWaitHandle_AreDeterministic()
    {
        var cachedSystem = TimeProvider.System;
        var result = SimRunner.AssertDeterministic(
            seed: 77,
            runs: 3,
            scenario: async sim =>
            {
                var freq = SimTimeHooks.GetTimestampFrequency(cachedSystem);
                var n1 = SimCryptoRandomHooks.GetInt32(100);
                var n2 = SimCryptoRandomHooks.GetInt32(10, 20);
                var items = SimCryptoRandomHooks.GetItems("ABCD".AsSpan(), 6);
                var destBuf = new char[4];
                SimCryptoRandomHooks.GetItems("XY".AsSpan(), destBuf.AsSpan());
                var destStr = new string(destBuf);
                var hexUpper = SimCryptoRandomHooks.GetHexString(8, lowercase: false);
                var hexLower = SimCryptoRandomHooks.GetHexString(8, lowercase: true);
                var hexBuf = new char[6];
                SimCryptoRandomHooks.GetHexString(hexBuf.AsSpan(), lowercase: true);
                var hexBufStr = new string(hexBuf);
                var randStr = SimCryptoRandomHooks.GetString("abc".AsSpan(), 5);
                var shuffled = (int[])ShuffleTemplate.Clone();
                SimCryptoRandomHooks.Shuffle(shuffled.AsSpan());

                Assert.Throws<ArgumentOutOfRangeException>(() => SimCryptoRandomHooks.GetInt32(0));
                Assert.Throws<ArgumentException>(() => SimCryptoRandomHooks.GetInt32(5, 5));
                Assert.Throws<ArgumentException>(() => SimCryptoRandomHooks.GetItems(ReadOnlySpan<int>.Empty, 2));
                Assert.Throws<ArgumentException>(() => SimCryptoRandomHooks.GetString(ReadOnlySpan<char>.Empty, 2));
                Assert.Equal(string.Empty, SimCryptoRandomHooks.GetHexString(0));
                Assert.Equal(string.Empty, SimCryptoRandomHooks.GetString("a".AsSpan(), 0));

                var fired = 0;
                var timer = SimTimerHooks.CreateTimer(_ => fired++, null, 50, 50);
                using var waitHandle = new ManualResetEvent(false);
                Assert.True(SimTimerHooks.Dispose(timer, waitHandle));
                await sim.DelayAsync(TimeSpan.FromMilliseconds(200));

                return (freq, n1, n2, new string(items), destStr, hexUpper, hexLower, hexBufStr, randStr, string.Join(",", shuffled), fired);
            });

        Assert.Equal(TimeSpan.TicksPerSecond, result.freq);
        Assert.Equal(0, result.fired);

        // Pass-through outside simulation
        Assert.Equal(TimeProvider.System.TimestampFrequency, SimTimeHooks.GetTimestampFrequency(cachedSystem));
        Assert.InRange(SimCryptoRandomHooks.GetInt32(10), 0, 9);
        Assert.InRange(SimCryptoRandomHooks.GetInt32(5, 10), 5, 9);
        Assert.Equal(3, SimCryptoRandomHooks.GetItems("ab".AsSpan(), 3).Length);
        Span<char> outItems = stackalloc char[2];
        SimCryptoRandomHooks.GetItems("ab".AsSpan(), outItems);
        Assert.Equal(4, SimCryptoRandomHooks.GetHexString(4, lowercase: true).Length);
        Span<char> outHex = stackalloc char[4];
        SimCryptoRandomHooks.GetHexString(outHex, lowercase: false);
        Assert.Equal(3, SimCryptoRandomHooks.GetString("xyz".AsSpan(), 3).Length);
        var arr = new[] { 1, 2, 3 };
        SimCryptoRandomHooks.Shuffle(arr.AsSpan());
        using var realTimer = new Timer(_ => { }, null, Timeout.Infinite, Timeout.Infinite);
        using var realWh = new ManualResetEvent(false);
        Assert.True(SimTimerHooks.Dispose(realTimer, realWh));
    }

    [Fact]
    public async Task ExpandedNetworkSocketTcpUdpHooks_WorkInAndOutOfSimulation()
    {
        var world = new SimWorld(seed: 55);
        world.Run(async sim =>
        {
            var serverReady = new TaskCompletionSource();
            var tcpDone = new TaskCompletionSource();
            var sockReady = new TaskCompletionSource();
            var sockDone = new TaskCompletionSource();
            var clientDone = new TaskCompletionSource();
            IPAddress serverAddress = IPAddress.Loopback;

            sim.AddHost("srv", async host =>
            {
                serverAddress = host.Address;
                var tcpListener = SimTcpHooks.CreateTcpListener(9100);
                SimTcpHooks.StartListener(tcpListener);
                serverReady.TrySetResult();

                for (var i = 0; i < 4; i++)
                {
                    var accepted = await SimTcpHooks.AcceptTcpClientAsync(tcpListener);
                    SimTcpHooks.DisposeClient(accepted);
                }

                SimTcpHooks.DisposeListener(tcpListener);
                tcpDone.TrySetResult();

                var sockListener = SimSocketHooks.CreateSocket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
                SimSocketHooks.Bind(sockListener, new IPEndPoint(host.Address, 9200));
                SimSocketHooks.Listen(sockListener);
                sockReady.TrySetResult();

                var serverSock = await SimSocketHooks.AcceptAsync(sockListener);
                await sim.DelayAsync(TimeSpan.FromMilliseconds(50));
                Assert.True(SimSocketOptionHooks.GetAvailable(serverSock) >= 3);
                Assert.True(SimSocketOptionHooks.Poll(serverSock, 0, SelectMode.SelectRead));
                var b1 = new byte[2];
                var b2 = new byte[4];
                var total = await SimSocketHooks.ReceiveAsync(serverSock, new List<ArraySegment<byte>> { new(b1), new(b2) });
                Assert.Equal(3, total);
                await SimSocketHooks.SendAsync(serverSock, new ArraySegment<byte>("ok"u8.ToArray()));
                SimSocketHooks.Close(serverSock);

                for (var i = 0; i < 3; i++)
                {
                    var s = await SimSocketHooks.AcceptAsync(sockListener);
                    SimSocketHooks.Close(s);
                }

                SimSocketHooks.Close(sockListener);
                sockDone.TrySetResult();
            });

            sim.AddHost("cli", async host =>
            {
                await serverReady.Task;

                // DNS overloads
                Assert.Equal("cli", SimNetworkHooks.GetHostName());
                var byName = SimNetworkHooks.GetHostEntry("srv");
                Assert.Single(byName.AddressList);
                var byIp = SimNetworkHooks.GetHostEntry(serverAddress);
                Assert.Equal("srv", byIp.HostName);
                var byIpAsync = await SimNetworkHooks.GetHostEntryAsync(serverAddress);
                Assert.Equal("srv", byIpAsync.HostName);

                // TcpClient sync/async overloads
                var c1 = SimTcpHooks.CreateTcpClient(new IPEndPoint(host.Address, 0));
                SimTcpHooks.Connect(c1, new IPEndPoint(serverAddress, 9100));
                Assert.True(SimTcpHooks.GetConnected(c1));
                SimTcpHooks.DisposeClient(c1);

                var c2 = SimTcpHooks.CreateTcpClient("srv", 9100);
                Assert.True(SimTcpHooks.GetConnected(c2));
                SimTcpHooks.DisposeClient(c2);

                var c3 = SimTcpHooks.CreateTcpClient();
                await SimTcpHooks.ConnectAsync(c3, new IPEndPoint(serverAddress, 9100));
                SimTcpHooks.DisposeClient(c3);

                var c4 = SimTcpHooks.CreateTcpClient();
                await SimTcpHooks.ConnectAsync(c4, [serverAddress], 9100);
                SimTcpHooks.DisposeClient(c4);

                Assert.Throws<ArgumentException>(() => SimTcpHooks.Connect(SimTcpHooks.CreateTcpClient(), [], 9100));
                await tcpDone.Task;

                // Socket new overloads
                await sockReady.Task;
                var clientSock = SimSocketHooks.CreateSocket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
                await SimSocketHooks.ConnectAsync(clientSock, [serverAddress], 9200);
                Assert.NotNull(SimSocketOptionHooks.GetRemoteEndPoint(clientSock));
                Assert.NotNull(SimSocketOptionHooks.GetLocalEndPoint(clientSock));
                Assert.True(SimSocketOptionHooks.Poll(clientSock, 0, SelectMode.SelectWrite));
                Assert.True(SimSocketOptionHooks.Poll(clientSock, TimeSpan.Zero, SelectMode.SelectWrite));
                Assert.False(SimSocketOptionHooks.Poll(clientSock, 0, SelectMode.SelectError));

                var optBuf = new byte[4];
                SimSocketOptionHooks.GetSocketOption(clientSock, SocketOptionLevel.Socket, SocketOptionName.Error, optBuf);
                Assert.Equal(4, SimSocketOptionHooks.GetSocketOption(clientSock, SocketOptionLevel.Socket, SocketOptionName.Error, 4).Length);

                var writeList = new ArrayList { clientSock };
                SimSocketOptionHooks.Select(null, writeList, null, TimeSpan.Zero);
                Assert.Single(writeList);

                await SimSocketHooks.SendAsync(clientSock, new IListSegmentHelper([new ArraySegment<byte>("hi"u8.ToArray()), new ArraySegment<byte>("!"u8.ToArray())]).List);
                var resp = new byte[2];
                Assert.Equal(2, await SimSocketHooks.ReceiveAsync(clientSock, new ArraySegment<byte>(resp)));
                SimSocketHooks.Close(clientSock, 10);

                var s1 = SimSocketHooks.CreateSocket(SocketType.Stream, ProtocolType.Tcp);
                SimSocketHooks.Connect(s1, serverAddress, 9200);
                SimSocketHooks.Close(s1);
                var s2 = SimSocketHooks.CreateSocket(SocketType.Stream, ProtocolType.Tcp);
                SimSocketHooks.Connect(s2, "srv", 9200);
                SimSocketHooks.Close(s2);
                var s3 = SimSocketHooks.CreateSocket(SocketType.Stream, ProtocolType.Tcp);
                SimSocketHooks.Connect(s3, [serverAddress], 9200);
                SimSocketHooks.Close(s3);

                await sockDone.Task;

                // UDP multicast overloads
                var udp = SimUdpHooks.CreateUdpClient(9300);
                var group = IPAddress.Parse("239.0.0.1");
                SimUdpHooks.JoinMulticastGroup(udp, group, host.Address);
                SimUdpHooks.JoinMulticastGroup(udp, 0, group);
                SimUdpHooks.DropMulticastGroup(udp, group, 0);
                SimUdpHooks.Dispose(udp);

                clientDone.TrySetResult();
            });

            await clientDone.Task;
        });

        // Outside-simulation DNS pass-through
        Assert.False(string.IsNullOrEmpty(SimNetworkHooks.GetHostName()));
        Assert.NotNull(SimNetworkHooks.GetHostEntry("localhost"));
        Assert.NotNull(SimNetworkHooks.GetHostEntry(IPAddress.Loopback));
        Assert.NotNull(await SimNetworkHooks.GetHostEntryAsync(IPAddress.Loopback));
    }

    [Fact]
    public async Task ExpandedFileAndDirectoryHooks_WorkInAndOutOfSimulation()
    {
        var world = new SimWorld(seed: 12);
        world.Run(async sim =>
        {
            var done = new TaskCompletionSource();
            sim.AddHost("fs-node", async _host =>
            {
                // Async File ReadOnlyMemory<char>, Open(FileStreamOptions), Create(int, FileOptions)
                await SimFileHooks.WriteAllTextAsync("a.txt", "hello".AsMemory(), CancellationToken.None);
                await SimFileHooks.AppendAllTextAsync("a.txt", " world".AsMemory(), Encoding.UTF8, CancellationToken.None);
                await SimFileHooks.WriteAllTextAsync("b.txt", "utf8".AsMemory(), Encoding.UTF8, CancellationToken.None);
                await SimFileHooks.AppendAllTextAsync("b.txt", "!".AsMemory(), CancellationToken.None);
                Assert.Equal("hello world", SimSyncFileHooks.ReadAllText("a.txt"));
                Assert.Equal("utf8!", SimSyncFileHooks.ReadAllText("b.txt", Encoding.UTF8));

                using (var s1 = SimFileHooks.Open("c.bin", new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.ReadWrite }))
                {
                    s1.Write([1, 2, 3]);
                }

                using (var s2 = SimFileHooks.Create("d.bin", 4096))
                {
                    s2.Write([4, 5]);
                }

                using (var s3 = SimFileHooks.Create("e.bin", 4096, FileOptions.None))
                {
                    s3.Write([6]);
                }

                Assert.Equal([1, 2, 3], SimSyncFileHooks.ReadAllBytes("c.bin"));
                Assert.Equal([4, 5], SimSyncFileHooks.ReadAllBytes("d.bin"));
                Assert.Equal([6], SimSyncFileHooks.ReadAllBytes("e.bin"));

                // Sync File & Directory operations
                _ = SimSyncFileHooks.CreateDirectory("logs/sub");
                Assert.True(SimSyncFileHooks.DirectoryExists("logs/sub"));
                SimSyncFileHooks.WriteAllBytes("logs/one.log", [7, 8]);
                SimSyncFileHooks.WriteAllText("logs/two.txt", "line1\nline2");
                SimSyncFileHooks.WriteAllLines("logs/sub/three.log", ["a", "b"]);
                Assert.Equal(["line1", "line2"], SimSyncFileHooks.ReadAllLines("logs/two.txt"));

                SimSyncFileHooks.Copy("logs/two.txt", "logs/two-copy.txt");
                Assert.Throws<IOException>(() => SimSyncFileHooks.Copy("logs/two.txt", "logs/two-copy.txt", overwrite: false));
                SimSyncFileHooks.Copy("logs/two.txt", "logs/two-copy.txt", overwrite: true);
                SimSyncFileHooks.Move("logs/two-copy.txt", "logs/two-moved.txt");
                Assert.False(SimFileHooks.Exists("logs/two-copy.txt"));
                Assert.True(SimFileHooks.Exists("logs/two-moved.txt"));

                Assert.Equal(["logs/one.log"], SimSyncFileHooks.GetFiles("logs", "*.log"));
                Assert.Equal(["logs/one.log", "logs/sub/three.log"], SimSyncFileHooks.EnumerateFiles("logs", "*.log", SearchOption.AllDirectories).ToArray());
                Assert.Equal(3, SimSyncFileHooks.GetFiles("logs").Length);
                Assert.Equal(3, SimSyncFileHooks.EnumerateFiles("logs").Count());
                Assert.Equal(["logs/one.log"], SimSyncFileHooks.EnumerateFiles("logs", "o?e.log").ToArray());

                Assert.Throws<IOException>(() => SimSyncFileHooks.DeleteDirectory("logs"));
                SimSyncFileHooks.DeleteDirectory("logs", recursive: true);
                Assert.False(SimSyncFileHooks.DirectoryExists("logs"));
                done.TrySetResult();
            });
            await done.Task;
        });

        // Outside-simulation pass-through
        var tempDir = Path.Combine(Path.GetTempPath(), $"fl-sync-fs-{Guid.NewGuid():N}");
        try
        {
            _ = SimSyncFileHooks.CreateDirectory(tempDir);
            Assert.True(SimSyncFileHooks.DirectoryExists(tempDir));
            var p1 = Path.Combine(tempDir, "f1.txt");
            var p2 = Path.Combine(tempDir, "f2.txt");
            var p3 = Path.Combine(tempDir, "f3.txt");
            SimSyncFileHooks.WriteAllText(p1, "hi");
            Assert.Equal("hi", SimSyncFileHooks.ReadAllText(p1));
            SimSyncFileHooks.WriteAllBytes(p2, [9, 10]);
            Assert.Equal([9, 10], SimSyncFileHooks.ReadAllBytes(p2));
            SimSyncFileHooks.WriteAllLines(p1, ["x", "y"]);
            Assert.Equal(["x", "y"], SimSyncFileHooks.ReadAllLines(p1));
            SimSyncFileHooks.Copy(p1, p3);
            SimSyncFileHooks.Move(p3, Path.Combine(tempDir, "f4.txt"));
            Assert.NotEmpty(SimSyncFileHooks.GetFiles(tempDir));
            Assert.NotEmpty(SimSyncFileHooks.EnumerateFiles(tempDir, "*.txt"));
            await SimFileHooks.WriteAllTextAsync(p1, "mem".AsMemory(), CancellationToken.None);
            await SimFileHooks.AppendAllTextAsync(p1, "!".AsMemory(), Encoding.UTF8, CancellationToken.None);
            using (var openStream = SimFileHooks.Open(p1, new FileStreamOptions { Mode = FileMode.Open, Access = FileAccess.Read }))
            {
                Assert.True(openStream.CanRead);
            }

            using (var c1 = SimFileHooks.Create(Path.Combine(tempDir, "c1.bin"), 1024))
            {
                Assert.True(c1.CanWrite);
            }

            using (var c2 = SimFileHooks.Create(Path.Combine(tempDir, "c2.bin"), 1024, FileOptions.None))
            {
                Assert.True(c2.CanWrite);
            }
            SimSyncFileHooks.DeleteDirectory(tempDir, recursive: true);
            Assert.False(SimSyncFileHooks.DirectoryExists(tempDir));
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    private static async IAsyncEnumerable<int> YieldValuesAsync()
    {
        await Task.Yield();
        yield return 10;
        yield return 20;
    }

    private sealed class IListSegmentHelper(IList<ArraySegment<byte>> list)
    {
        public IList<ArraySegment<byte>> List { get; } = list;
    }
}
