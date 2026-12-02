using System.Text;
using Faultline;
using Faultline.TestSubject;

namespace Faultline.Tests;

public sealed class UdpAndFileInterceptionTests
{
    [Fact]
    public void SimUdpSocket_SupportsDuplicationAndBandwidthThrottling()
    {
        var world = new SimWorld(seed: 601);
        world.Network.SetLatency("sender", "receiver", TimeSpan.FromMilliseconds(10), TimeSpan.FromMilliseconds(10));
        world.Network.SetDuplicateRate("sender", "receiver", 1.0);
        // 1000 bytes/sec => 100-byte payload adds 100ms serialization delay (+10ms base = 110ms)
        world.Network.SetBandwidth("sender", "receiver", bytesPerSecond: 1000);

        var received = new List<(string From, int Port, int Length, TimeSpan ArrivedAt)>();

        world.Run(async sim =>
        {
            var receiver = sim.AddHost("receiver", async host =>
            {
                using var sock = host.BindUdp(5555);
                for (var i = 0; i < 2; i++)
                {
                    var dgram = await sock.ReceiveFromAsync(host.ShutdownToken);
                    received.Add((dgram.FromHost, dgram.FromPort, dgram.Payload.Length, sim.Elapsed));
                }
            });

            var sender = sim.AddHost("sender", async host =>
            {
                using var sock = host.BindUdp(4444);
                await sim.YieldAsync();
                await sock.SendToAsync("receiver", 5555, new byte[100]);
            });

            await sim.DelayAsync(TimeSpan.FromSeconds(1));
            Assert.False(receiver.IsRunning);
            Assert.False(sender.IsRunning);
        });

        Assert.Equal(2, received.Count);
        Assert.All(received, r =>
        {
            Assert.Equal("sender", r.From);
            Assert.Equal(4444, r.Port);
            Assert.Equal(100, r.Length);
            Assert.Equal(TimeSpan.FromMilliseconds(110), r.ArrivedAt);
        });
    }

    [Fact]
    public void SimUdpSocket_CanDeliverDatagramsOutOfOrder_Deterministically()
    {
        static List<string> RunOrder(ulong seed)
        {
            var world = new SimWorld(seed);
            world.Network.SetLatency("a", "b", TimeSpan.FromMilliseconds(5), TimeSpan.FromMilliseconds(100));
            var order = new List<string>();

            world.Run(async sim =>
            {
                sim.AddHost("b", async host =>
                {
                    using var sock = host.BindUdp(6000);
                    for (var i = 0; i < 8; i++)
                    {
                        var d = await sock.ReceiveFromAsync(host.ShutdownToken);
                        order.Add(Encoding.UTF8.GetString(d.Payload.AsSpan()));
                    }
                });

                sim.AddHost("a", async host =>
                {
                    using var sock = host.BindUdp(6001);
                    await sim.YieldAsync();
                    for (var i = 0; i < 8; i++)
                    {
                        await sock.SendToAsync("b", 6000, Encoding.UTF8.GetBytes($"p{i}"));
                    }
                });

                await sim.DelayAsync(TimeSpan.FromSeconds(1));
            });

            return order;
        }

        var first = RunOrder(seed: 700);
        var replay = RunOrder(seed: 700);
        Assert.Equal(first, replay);
        Assert.Equal(8, first.Count);
        Assert.NotEqual(["p0", "p1", "p2", "p3", "p4", "p5", "p6", "p7"], first);
    }

    [Fact]
    public void SimUdpSocket_HandlesPartitionDropCancellationAndCrashCleanup()
    {
        var world = new SimWorld(seed: 705);

        world.Run(async sim =>
        {
            var hostA = sim.AddHost("a");
            var hostB = sim.AddHost("b");

            using var sockA = hostA.BindUdp(7000);
            var sockB = hostB.BindUdp(7001);

            // Partition drops datagrams silently.
            sim.Network.Partition("a", "b");
            await sockA.SendToAsync("b", 7001, new byte[] { 1, 2, 3 });
            await sim.DelayAsync(TimeSpan.FromMilliseconds(50));

            // ReceiveFromAsync respects cancellation.
            using var cts = new CancellationTokenSource();
            var recvTask = sockB.ReceiveFromAsync(cts.Token);
            cts.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => recvTask);

            // Crashing hostB disposes its UDP socket and faults pending waiters.
            var waiting = sockB.ReceiveFromAsync();
            hostB.Crash();
            await Assert.ThrowsAsync<ObjectDisposedException>(() => waiting);
            Assert.False(sockB.IsOpen);
        });
    }

    [Fact]
    public void UnmodifiedSystemIoFile_RoutesToSimFileSystem_WithoutTouchingOsDisk()
    {
        var virtualPath = $"nonexistent-virtual-dir-{Guid.NewGuid():N}/state.txt";
        var bytesPath = $"nonexistent-virtual-dir-{Guid.NewGuid():N}/blob.bin";

        var world = new SimWorld(seed: 800);
        string? readBack = null;
        byte[]? bytesBack = null;
        var existedBeforeDelete = false;
        var existedAfterDelete = true;

        world.Run(async sim =>
        {
            var host = sim.AddHost("node-1", async _ =>
            {
                readBack = await UnmodifiedFileStore.WriteAndReadTextAsync(virtualPath, "hello-virtual-fs");
                bytesBack = await UnmodifiedFileStore.WriteAndReadBytesAsync(bytesPath, [1, 2, 3, 4]);
                existedBeforeDelete = UnmodifiedFileStore.CheckExists(virtualPath);
                UnmodifiedFileStore.RemoveFile(virtualPath);
                await sim.DelayAsync(TimeSpan.FromMilliseconds(20));
                existedAfterDelete = UnmodifiedFileStore.CheckExists(virtualPath);
            });

            await sim.DelayAsync(TimeSpan.FromSeconds(1));
            Assert.True(host.FileSystem.Exists(bytesPath));
        });

        Assert.Equal("hello-virtual-fs", readBack);
        Assert.Equal([1, 2, 3, 4], bytesBack);
        Assert.True(existedBeforeDelete);
        Assert.False(existedAfterDelete);
        Assert.False(File.Exists(virtualPath));
    }

    [Fact]
    public async Task RewrittenFileHooks_FallBackToRealOsFileOutsideSimulation()
    {
        var tempFile = Path.Combine(Path.GetTempPath(), $"faultline-real-file-{Guid.NewGuid():N}.txt");
        try
        {
            var text = await UnmodifiedFileStore.WriteAndReadTextAsync(tempFile, "real-os-disk");
            Assert.Equal("real-os-disk", text);
            Assert.True(UnmodifiedFileStore.CheckExists(tempFile));

            var bytes = await UnmodifiedFileStore.WriteAndReadBytesAsync(tempFile, [9, 8, 7]);
            Assert.Equal([9, 8, 7], bytes);

            UnmodifiedFileStore.RemoveFile(tempFile);
            Assert.False(UnmodifiedFileStore.CheckExists(tempFile));
        }
        finally
        {
            if (File.Exists(tempFile))
            {
                File.Delete(tempFile);
            }
        }
    }
}
