using System.Buffers;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Faultline;
using Faultline.AspNetCore;
using Faultline.Network;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Connections;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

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

    [Fact]
    public async Task SimHttp2Codecs_InteroperateWithRealKestrelHttp2ServerAndTrailers()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(kestrel =>
        {
            kestrel.Listen(IPAddress.Loopback, 0, listen =>
            {
                listen.Protocols = HttpProtocols.Http2;
            });
        });

        await using var app = builder.Build();
        app.MapPost("/grpc.Echo/Say", async (HttpContext ctx) =>
        {
            using var reader = new StreamReader(ctx.Request.Body, Encoding.UTF8);
            var body = await reader.ReadToEndAsync();
            ctx.Response.ContentType = "application/grpc";
            ctx.Response.DeclareTrailer("grpc-status");
            await ctx.Response.WriteAsync($"kestrel-h2:{body}");
            ctx.Response.AppendTrailer("grpc-status", "0");
        });

        await app.StartAsync();
        try
        {
            var address = new Uri(app.Urls.First());
            using var tcp = new TcpClient();
            await tcp.ConnectAsync(address.Host, address.Port);
            await using var netStream = tcp.GetStream();

            // Send HTTP/2 preface + SETTINGS + POST /grpc.Echo/Say + DATA("hello") with END_STREAM.
            await netStream.WriteAsync(SimHttp2FrameCodec.ConnectionPreface.ToArray());
            await SimHttp2FrameCodec.WriteFrameAsync(netStream, SimHttp2FrameCodec.CreateSettingsFrame());

            var reqHeaders = SimHpackCodec.EncodeHeaders([
                new(":method", "POST"),
                new(":scheme", "http"),
                new(":authority", $"{address.Host}:{address.Port}"),
                new(":path", "/grpc.Echo/Say"),
                new("content-type", "application/grpc"),
                new("te", "trailers"),
            ]);
            await SimHttp2FrameCodec.WriteFrameAsync(
                netStream,
                new SimHttp2Frame(SimHttp2FrameType.Headers, SimHttp2FrameOptions.EndHeaders, StreamId: 1, [.. reqHeaders]));
            await SimHttp2FrameCodec.WriteFrameAsync(
                netStream,
                new SimHttp2Frame(SimHttp2FrameType.Data, SimHttp2FrameOptions.EndStreamOrAck, StreamId: 1, [.. "hello"u8]));

            var hpack = new SimHpackCodec();
            string? status = null;
            string? grpcStatus = null;
            var bodyBytes = new List<byte>();
            var headersSeen = false;

            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            while (true)
            {
                var frameOpt = await SimHttp2FrameCodec.ReadFrameAsync(netStream, cts.Token);
                Assert.NotNull(frameOpt);
                var frame = frameOpt.Value;

                if (frame.Type == SimHttp2FrameType.Settings && (frame.Flags & SimHttp2FrameOptions.EndStreamOrAck) == 0)
                {
                    await SimHttp2FrameCodec.WriteFrameAsync(netStream, SimHttp2FrameCodec.CreateSettingsFrame(ack: true), cts.Token);
                }
                else if (frame.Type == SimHttp2FrameType.Headers && frame.StreamId == 1)
                {
                    var decoded = hpack.DecodeHeaders(SimHttp2FrameCodec.UnwrapHeaderBlockFragment(frame));
                    if (!headersSeen)
                    {
                        headersSeen = true;
                        status = decoded.FirstOrDefault(h => h.Key == ":status").Value;
                    }
                    else
                    {
                        grpcStatus = decoded.FirstOrDefault(h => h.Key == "grpc-status").Value;
                    }

                    if ((frame.Flags & SimHttp2FrameOptions.EndStreamOrAck) != 0)
                    {
                        break;
                    }
                }
                else if (frame.Type == SimHttp2FrameType.Data && frame.StreamId == 1)
                {
                    bodyBytes.AddRange(SimHttp2FrameCodec.UnwrapDataPayload(frame).ToArray());
                    if ((frame.Flags & SimHttp2FrameOptions.EndStreamOrAck) != 0)
                    {
                        break;
                    }
                }
            }

            Assert.Equal("200", status);
            Assert.Equal("kestrel-h2:hello", Encoding.UTF8.GetString([.. bodyBytes]));
            Assert.Equal("0", grpcStatus);
        }
        finally
        {
            await app.StopAsync();
        }
    }

    private sealed class CustomEndPoint : EndPoint;
}
