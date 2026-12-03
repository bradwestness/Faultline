using System.Net;
using System.Net.Sockets;
using System.Text;
using Faultline.Interception;
using Faultline.TestSubject;

namespace Faultline.Tests;

public sealed class UdpClientInterceptionTests
{
    [Fact]
    public void UnmodifiedUdpClient_UnicastAndConnectedSend_RouteOverSimNetwork()
    {
        var received = new List<string>();
        var world = new SimWorld(seed: 1001);

        world.Run(async sim =>
        {
            var srv = sim.AddHost("srv");
            var serverTask = srv.RunTaskAsync(async () =>
            {
                var msgs = await UnmodifiedUdpGossip.ReceiveManyAsync(7000, expectedCount: 2, srv.ShutdownToken);
                received.AddRange(msgs);
            });

            var client = sim.AddHost("cli");
            await sim.WaitForQuiescenceAsync();

            var sent1 = await client.RunTaskAsync(() =>
                UnmodifiedUdpGossip.SendUnicastAsync("srv", 7000, "hello-unicast", CancellationToken.None));
            var sent2 = await client.RunTaskAsync(() =>
                UnmodifiedUdpGossip.SendConnectedAsync("srv", 7000, "hello-connected", CancellationToken.None));

            Assert.Equal("hello-unicast".Length, sent1);
            Assert.Equal("hello-connected".Length, sent2);

            await sim.AssertProgressAsync(serverTask, TimeSpan.FromSeconds(1), "server receives both datagrams");
        });

        Assert.Equal(2, received.Count);
        Assert.Contains("hello-unicast", received);
        Assert.Contains("hello-connected", received);
    }

    [Fact]
    public void UnmodifiedUdpClient_MulticastGossip_FansOutRespectsPartitionsAndLoopback()
    {
        var group = IPAddress.Parse("239.255.1.10");
        var peerAReceived = new List<string>();
        var peerBReceived = new List<string>();
        var peerCReceived = new List<string>();

        var world = new SimWorld(seed: 2026);
        world.Run(async sim =>
        {
            var hostA = sim.AddHost("peer-a");
            var hostB = sim.AddHost("peer-b");
            var hostC = sim.AddHost("peer-c");

            // Partition peer-a -> peer-c so peer-c misses multicast from peer-a!
            sim.Network.PartitionOneWay("peer-a", "peer-c");

            var taskA = hostA.RunTaskAsync(async () =>
            {
                var msgs = await UnmodifiedUdpGossip.JoinAndReceiveMulticastAsync(group, 7777, expectedCount: 1, loopback: true, hostA.ShutdownToken);
                peerAReceived.AddRange(msgs);
            });

            var taskB = hostB.RunTaskAsync(async () =>
            {
                var msgs = await UnmodifiedUdpGossip.JoinAndReceiveMulticastAsync(group, 7777, expectedCount: 1, loopback: false, hostB.ShutdownToken);
                peerBReceived.AddRange(msgs);
            });

            var taskC = hostC.RunTaskAsync(async () =>
            {
                using var cts = new CancellationTokenSource();
                SimTimeHooks.CancelAfter(cts, TimeSpan.FromMilliseconds(200));
                try
                {
                    var msgs = await UnmodifiedUdpGossip.JoinAndReceiveMulticastAsync(group, 7777, expectedCount: 1, loopback: false, cts.Token);
                    peerCReceived.AddRange(msgs);
                }
                catch (OperationCanceledException)
                {
                    // Expected: peer-c was partitioned from peer-a.
                }
            });

            await sim.WaitForQuiescenceAsync();

            await hostA.RunTaskAsync(() =>
                UnmodifiedUdpGossip.BroadcastMulticastAsync(group, 7777, "gossip-v1", CancellationToken.None));

            await sim.AssertProgressAsync(Task.WhenAll(taskA, taskB, taskC), TimeSpan.FromSeconds(1), "gossip completes");
        });

        Assert.Equal(["gossip-v1"], peerAReceived);
        Assert.Equal(["gossip-v1"], peerBReceived);
        Assert.Empty(peerCReceived);
    }

    [Fact]
    public void SimUdpHooks_DirectOverloadsAndMulticastValidation_WorkDeterministically()
    {
        var world = new SimWorld(seed: 77);

        world.Run(async sim =>
        {
            var a = sim.AddHost("a");
            var b = sim.AddHost("b");

            var recvTask = b.RunTaskAsync(async () =>
            {
                var receiver = SimUdpHooks.CreateUdpClient(8100, AddressFamily.InterNetwork);
                try
                {
                    var r1 = await SimUdpHooks.ReceiveAsync(receiver);
                    var r2 = await SimUdpHooks.ReceiveAsync(receiver, CancellationToken.None);
                    var r3 = await SimUdpHooks.ReceiveAsync(receiver, CancellationToken.None);
                    return (
                        Encoding.UTF8.GetString(r1.Buffer),
                        Encoding.UTF8.GetString(r2.Buffer),
                        Encoding.UTF8.GetString(r3.Buffer),
                        r1.RemoteEndPoint.Address);
                }
                finally
                {
                    SimUdpHooks.Close(receiver);
                }
            });

            await sim.WaitForQuiescenceAsync();

            await a.RunTaskAsync(async () =>
            {
                var sender = SimUdpHooks.CreateUdpClient();
                try
                {
                    SimUdpHooks.SetMulticastLoopback(sender, false);
                    Assert.False(SimUdpHooks.GetMulticastLoopback(sender));

                    // Non-multicast IP rejected.
                    Assert.Throws<SocketException>(() => SimUdpHooks.JoinMulticastGroup(sender, IPAddress.Parse("10.0.0.2")));

                    // Unconnected send without target throws.
                    await Assert.ThrowsAsync<InvalidOperationException>(() => SimUdpHooks.SendAsync(sender, new byte[] { 1 }, 1));

                    // byte[] overloads (hostname, IPEndPoint, connected).
                    var b1 = Encoding.UTF8.GetBytes("m1");
                    await SimUdpHooks.SendAsync(sender, b1, b1.Length, "b", 8100);

                    var b2 = Encoding.UTF8.GetBytes("m2");
                    await SimUdpHooks.SendAsync(sender, b2, b2.Length, new IPEndPoint(b.Address, 8100));

                    SimUdpHooks.Connect(sender, b.Address, 8100);
                    var b3 = Encoding.UTF8.GetBytes("m3");
                    await SimUdpHooks.SendAsync(sender, b3, b3.Length);

                    // Connect overloads with IPEndPoint and hostname.
                    SimUdpHooks.Connect(sender, new IPEndPoint(b.Address, 8100));
                    SimUdpHooks.Connect(sender, "b", 8100);

                    // TTL multicast join + drop.
                    var mcast = IPAddress.Parse("239.0.0.5");
                    SimUdpHooks.JoinMulticastGroup(sender, mcast, timeToLive: 2);
                    SimUdpHooks.DropMulticastGroup(sender, mcast);
                }
                finally
                {
                    SimUdpHooks.Dispose(sender);
                }
            });

            var result = await sim.AssertProgressAsync(recvTask, TimeSpan.FromSeconds(1));
            var ordered = new[] { result.Item1, result.Item2, result.Item3 }.Order().ToArray();
            Assert.Equal(["m1", "m2", "m3"], ordered);
            Assert.Equal(a.Address, result.Item4);
        });
    }

    [Fact]
    public void SimUdpHooks_OutsideSimulation_PassesThroughToRealUdpClient()
    {
        using var client = SimUdpHooks.CreateUdpClient(0);
        SimUdpHooks.SetMulticastLoopback(client, true);
        Assert.True(SimUdpHooks.GetMulticastLoopback(client));
        SimUdpHooks.Close(client);

        using var c2 = SimUdpHooks.CreateUdpClient();
        using var c3 = SimUdpHooks.CreateUdpClient(AddressFamily.InterNetwork);
        using var c4 = SimUdpHooks.CreateUdpClient(0, AddressFamily.InterNetwork);
        using var c5 = SimUdpHooks.CreateUdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        SimUdpHooks.Dispose(c2);
        SimUdpHooks.Dispose(c3);
        SimUdpHooks.Dispose(c4);
        SimUdpHooks.Dispose(c5);
    }
}
