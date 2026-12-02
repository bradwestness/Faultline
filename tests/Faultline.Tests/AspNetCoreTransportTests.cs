using System.Buffers;
using System.Net;
using System.Text;
using Faultline;
using Faultline.AspNetCore;
using Microsoft.AspNetCore.Connections;
using Microsoft.Extensions.DependencyInjection;

namespace Faultline.Tests;

public sealed class AspNetCoreTransportTests
{
    [Fact]
    public void SimConnectionListenerFactory_AcceptsAndPipesDuplexTrafficOverSimNetwork()
    {
        var world = new SimWorld(seed: 900);
        string? reply = null;
        string? connId = null;

        world.Run(async sim =>
        {
            var serverHost = sim.AddHost("kestrel-node");
            var services = new ServiceCollection();
            services.AddFaultlineTransport(serverHost);
            using var provider = services.BuildServiceProvider();

            var factory = provider.GetRequiredService<IConnectionListenerFactory>();
            await using var listener = await factory.BindAsync(new IPEndPoint(IPAddress.Loopback, 8080));
            Assert.Equal(8080, ((IPEndPoint)listener.EndPoint).Port);

            var serverDone = new TaskCompletionSource();
            _ = serverHost.RunTaskAsync(async () =>
            {
                await using var conn = await listener.AcceptAsync();
                Assert.NotNull(conn);
                connId = conn.ConnectionId;
                Assert.NotNull(conn.Features);
                conn.Items["tag"] = "ok";
                Assert.Equal("ok", conn.Items["tag"]);

                var readResult = await conn.Transport.Input.ReadAsync();
                var text = Encoding.UTF8.GetString(readResult.Buffer.ToArray());
                conn.Transport.Input.AdvanceTo(readResult.Buffer.End);

                var outBytes = Encoding.UTF8.GetBytes("kestrel:" + text);
                await conn.Transport.Output.WriteAsync(outBytes);
                await conn.Transport.Output.FlushAsync();
                serverDone.TrySetResult();
            });

            var client = sim.AddHost("client");
            await sim.YieldAsync();

            using var stream = await client.ConnectAsync("kestrel-node", 8080);
            await stream.WriteAsync(Encoding.UTF8.GetBytes("ping"));
            var buf = new byte[64];
            var n = await stream.ReadAsync(buf);
            reply = Encoding.UTF8.GetString(buf, 0, n);

            await serverDone.Task;
            await listener.UnbindAsync();

            // Subsequent AcceptAsync after UnbindAsync returns null per Kestrel contract.
            Assert.Null(await listener.AcceptAsync());
        });

        Assert.Equal("kestrel:ping", reply);
        Assert.Equal("kestrel-node:8080-1", connId);
    }

    [Fact]
    public void SimConnectionListenerFactory_HandlesDnsEndPointAbortAndUnsupportedEndPoints()
    {
        var world = new SimWorld(seed: 901);

        world.Run(async sim =>
        {
            var host = sim.AddHost("dns-node");
            var factory = new SimConnectionListenerFactory(host);

            await Assert.ThrowsAsync<NotSupportedException>(
                async () => await factory.BindAsync(new CustomEndPoint()));

            await using var listener = await factory.BindAsync(new DnsEndPoint("dns-node", 9090));

            using var cts = new CancellationTokenSource();
            cts.Cancel();
            Assert.Null(await listener.AcceptAsync(cts.Token));

            var client = sim.AddHost("cli");
            _ = client.ConnectAsync("dns-node", 9090);
            await using var conn = await listener.AcceptAsync();
            Assert.NotNull(conn);

            conn.Abort(new ConnectionAbortedException("test abort"));
            Assert.True(conn.ConnectionClosed.IsCancellationRequested);
        });
    }

    private sealed class CustomEndPoint : EndPoint;
}
