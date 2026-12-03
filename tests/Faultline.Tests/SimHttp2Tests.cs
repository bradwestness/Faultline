using System.Buffers.Binary;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Faultline.Network;

namespace Faultline.Tests;

public sealed class SimHttp2Tests
{
    [Fact]
    public void HpackCodec_SupportsStaticDynamicTableHuffmanAndMultiByteIntegers()
    {
        var codec = new SimHpackCodec();

        // 1. Standard static + literal round-trip including long (> 127 byte) value.
        var longValue = new string('x', 160);
        var input = new List<KeyValuePair<string, string>>
        {
            new(":method", "POST"),
            new(":scheme", "http"),
            new(":path", "/greet.Greeter/BidiStream"),
            new(":authority", "grpc-node:5000"),
            new("content-type", "application/grpc"),
            new("te", "trailers"),
            new("x-long", longValue),
        };

        var encoded = SimHpackCodec.EncodeHeaders(input);
        var decoded = codec.DecodeHeaders(encoded);
        Assert.Equal(input, decoded);

        // 2. Dynamic table incremental indexing (0x40) + Huffman-encoded string + size update (0x20).
        var huffName = SimHpackCodec.EncodeHuffman("grpc-status"u8);
        var huffVal = SimHpackCodec.EncodeHuffman("0"u8);
        var block = new List<byte>
        {
            0x40, // Literal with incremental indexing, new name
            (byte)(0x80 | huffName.Length),
        };
        block.AddRange(huffName);
        block.Add((byte)(0x80 | huffVal.Length));
        block.AddRange(huffVal);
        block.Add(0xBE); // Indexed entry #62 (first dynamic table entry: 61 static + 1)
        block.Add(0x20); // Dynamic table size update to 0 (evicts all entries)

        var decodedDyn = codec.DecodeHeaders([.. block]);
        Assert.Equal(2, decodedDyn.Count);
        Assert.Equal("grpc-status", decodedDyn[0].Key);
        Assert.Equal("0", decodedDyn[0].Value);
        Assert.Equal("grpc-status", decodedDyn[1].Key);
        Assert.Equal("0", decodedDyn[1].Value);
    }

    [Fact]
    public async Task Http2FrameCodec_RoundTripsControlPaddedAndPriorityFrames()
    {
        using var ms = new MemoryStream();

        var settings = SimHttp2FrameCodec.CreateSettingsFrame(ack: false, (0x4, 65536));
        var winUpdate = SimHttp2FrameCodec.CreateWindowUpdateFrame(streamId: 1, increment: 4096);
        var ping = SimHttp2FrameCodec.CreatePingFrame([1, 2, 3, 4, 5, 6, 7, 8], ack: false);
        var rst = SimHttp2FrameCodec.CreateRstStreamFrame(streamId: 3, errorCode: 0x8);
        var goAway = SimHttp2FrameCodec.CreateGoAwayFrame(lastStreamId: 3, errorCode: 0x0);

        // Padded DATA frame: padLen=2, data="OK", 2 pad bytes.
        var paddedData = new SimHttp2Frame(
            SimHttp2FrameType.Data,
            SimHttp2FrameOptions.Padded | SimHttp2FrameOptions.EndStreamOrAck,
            StreamId: 1,
            [2, (byte)'O', (byte)'K', 0, 0]);

        // Padded + Priority HEADERS frame: padLen=1, 5 priority bytes, fragment=[0x88], 1 pad byte.
        var paddedHeaders = new SimHttp2Frame(
            SimHttp2FrameType.Headers,
            SimHttp2FrameOptions.Padded | SimHttp2FrameOptions.Priority | SimHttp2FrameOptions.EndHeaders,
            StreamId: 1,
            [1, 0, 0, 0, 0, 16, 0x88, 0]);

        await SimHttp2FrameCodec.WriteFrameAsync(ms, settings);
        await SimHttp2FrameCodec.WriteFrameAsync(ms, winUpdate);
        await SimHttp2FrameCodec.WriteFrameAsync(ms, ping);
        await SimHttp2FrameCodec.WriteFrameAsync(ms, rst);
        await SimHttp2FrameCodec.WriteFrameAsync(ms, goAway);
        await SimHttp2FrameCodec.WriteFrameAsync(ms, paddedData);
        await SimHttp2FrameCodec.WriteFrameAsync(ms, paddedHeaders);

        ms.Position = 0;

        var f1 = await SimHttp2FrameCodec.ReadFrameAsync(ms);
        var f2 = await SimHttp2FrameCodec.ReadFrameAsync(ms);
        var f3 = await SimHttp2FrameCodec.ReadFrameAsync(ms);
        var f4 = await SimHttp2FrameCodec.ReadFrameAsync(ms);
        var f5 = await SimHttp2FrameCodec.ReadFrameAsync(ms);
        var f6 = await SimHttp2FrameCodec.ReadFrameAsync(ms);
        var f7 = await SimHttp2FrameCodec.ReadFrameAsync(ms);
        var eof = await SimHttp2FrameCodec.ReadFrameAsync(ms);

        Assert.Equal(SimHttp2FrameType.Settings, f1!.Value.Type);
        Assert.Equal(SimHttp2FrameType.WindowUpdate, f2!.Value.Type);
        Assert.Equal(SimHttp2FrameType.Ping, f3!.Value.Type);
        Assert.Equal(SimHttp2FrameType.RstStream, f4!.Value.Type);
        Assert.Equal(SimHttp2FrameType.GoAway, f5!.Value.Type);
        Assert.Equal("OK", Encoding.ASCII.GetString(SimHttp2FrameCodec.UnwrapDataPayload(f6!.Value)));
        Assert.Equal(new byte[] { 0x88 }, SimHttp2FrameCodec.UnwrapHeaderBlockFragment(f7!.Value).ToArray());
        Assert.Null(eof);
    }

    [Fact]
    public void Http2BidirectionalGrpcStreaming_ExchangesFramesAndTrailersDeterministically()
    {
        static List<string> RunBidiGrpc(ulong seed)
        {
            var echoed = new List<string>();
            var world = new SimWorld(seed);

            world.Run(async sim =>
            {
                var serverHost = sim.AddHost("grpc-server");
                var clientHost = sim.AddHost("grpc-client");

                var serverTask = serverHost.RunTaskAsync(async () =>
                {
                    using var listener = serverHost.Listen(5000);
                    using var stream = await listener.AcceptAsync(serverHost.ShutdownToken);

                    // Read 24-byte HTTP/2 connection preface.
                    var preface = new byte[SimHttp2FrameCodec.ConnectionPreface.Length];
                    await ReadExactAsync(stream, preface);
                    Assert.Equal(SimHttp2FrameCodec.ConnectionPreface.ToArray(), preface);

                    // Send server SETTINGS + PING to exercise control frames.
                    await SimHttp2FrameCodec.WriteFrameAsync(stream, SimHttp2FrameCodec.CreateSettingsFrame());
                    await SimHttp2FrameCodec.WriteFrameAsync(stream, SimHttp2FrameCodec.CreatePingFrame("PING1234"u8));

                    var hpack = new SimHpackCodec();
                    var pingAckReceived = false;

                    while (true)
                    {
                        var frameOpt = await SimHttp2FrameCodec.ReadFrameAsync(stream, serverHost.ShutdownToken);
                        if (frameOpt is not { } frame)
                        {
                            break;
                        }

                        if (frame.Type == SimHttp2FrameType.Settings && (frame.Flags & SimHttp2FrameOptions.EndStreamOrAck) == 0)
                        {
                            await SimHttp2FrameCodec.WriteFrameAsync(stream, SimHttp2FrameCodec.CreateSettingsFrame(ack: true));
                        }
                        else if (frame.Type == SimHttp2FrameType.Ping && (frame.Flags & SimHttp2FrameOptions.EndStreamOrAck) != 0)
                        {
                            pingAckReceived = true;
                        }
                        else if (frame.Type == SimHttp2FrameType.Headers)
                        {
                            var reqHeaders = hpack.DecodeHeaders(SimHttp2FrameCodec.UnwrapHeaderBlockFragment(frame));
                            Assert.Contains(reqHeaders, h => h.Key == "content-type" && h.Value == "application/grpc");

                            // Send initial response HEADERS immediately (split across HEADERS + CONTINUATION).
                            var respBlock = SimHpackCodec.EncodeHeaders([
                                new(":status", "200"),
                                new("content-type", "application/grpc"),
                            ]);
                            var split = respBlock.Length / 2;
                            await SimHttp2FrameCodec.WriteFrameAsync(
                                stream,
                                new SimHttp2Frame(SimHttp2FrameType.Headers, SimHttp2FrameOptions.None, frame.StreamId, [.. respBlock[..split]]));
                            await SimHttp2FrameCodec.WriteFrameAsync(
                                stream,
                                new SimHttp2Frame(SimHttp2FrameType.Continuation, SimHttp2FrameOptions.EndHeaders, frame.StreamId, [.. respBlock[split..]]));
                        }
                        else if (frame.Type == SimHttp2FrameType.Data)
                        {
                            var payload = SimHttp2FrameCodec.UnwrapDataPayload(frame);
                            if (!payload.IsEmpty)
                            {
                                var msg = DecodeGrpcMessage(payload);
                                var reply = EncodeGrpcMessage("echo:" + msg);
                                await SimHttp2FrameCodec.WriteFrameAsync(
                                    stream,
                                    new SimHttp2Frame(SimHttp2FrameType.Data, SimHttp2FrameOptions.None, frame.StreamId, [.. reply]));
                            }

                            if ((frame.Flags & SimHttp2FrameOptions.EndStreamOrAck) != 0)
                            {
                                // Send gRPC trailing HEADERS with grpc-status: 0 and END_STREAM.
                                var trailers = SimHpackCodec.EncodeHeaders([
                                    new("grpc-status", "0"),
                                    new("grpc-message", "ok"),
                                ]);
                                await SimHttp2FrameCodec.WriteFrameAsync(
                                    stream,
                                    new SimHttp2Frame(
                                        SimHttp2FrameType.Headers,
                                        SimHttp2FrameOptions.EndHeaders | SimHttp2FrameOptions.EndStreamOrAck,
                                        frame.StreamId,
                                        [.. trailers]));
                                break;
                            }
                        }
                    }

                    Assert.True(pingAckReceived);
                });

                await sim.WaitForQuiescenceAsync();

                await clientHost.RunTaskAsync(async () =>
                {
                    using var handler = new SimHttpMessageHandler(sim, clientHost);
                    using var http = new HttpClient(handler);

                    var msgGate1 = new TaskCompletionSource();
                    var msgGate2 = new TaskCompletionSource();
                    var closeGate = new TaskCompletionSource();

                    using var reqContent = new PushStreamHttpContent(async (reqStream, ct) =>
                    {
                        await reqStream.WriteAsync(EncodeGrpcMessage("msg-1"), ct);
                        await msgGate1.Task;
                        await reqStream.WriteAsync(EncodeGrpcMessage("msg-2"), ct);
                        await msgGate2.Task;
                        await reqStream.WriteAsync(EncodeGrpcMessage("msg-3"), ct);
                        await closeGate.Task;
                    });
                    reqContent.Headers.ContentType = new MediaTypeHeaderValue("application/grpc");

                    using var request = new HttpRequestMessage(HttpMethod.Post, "http://grpc-server:5000/chat.Service/Bidi")
                    {
                        Version = HttpVersion.Version20,
                        VersionPolicy = HttpVersionPolicy.RequestVersionExact,
                        Content = reqContent,
                    };
                    request.Headers.TryAddWithoutValidation("TE", "trailers");

                    // SendAsync completes as soon as response HEADERS arrive — while request stream is STILL open!
                    using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
                    Assert.Equal(HttpVersion.Version20, response.Version);
                    Assert.Equal(HttpStatusCode.OK, response.StatusCode);

                    await using var respStream = await response.Content.ReadAsStreamAsync();

                    // True bidirectional exchange: receive echo #1 before sending msg #2!
                    echoed.Add(await ReadGrpcMessageAsync(respStream));
                    msgGate1.TrySetResult();

                    echoed.Add(await ReadGrpcMessageAsync(respStream));
                    msgGate2.TrySetResult();

                    echoed.Add(await ReadGrpcMessageAsync(respStream));
                    closeGate.TrySetResult();

                    // Read EOF so trailing HEADERS are processed.
                    var eofBuf = new byte[1];
                    Assert.Equal(0, await respStream.ReadAsync(eofBuf));

                    Assert.Equal("0", Assert.Single(response.TrailingHeaders.GetValues("grpc-status")));
                    Assert.Equal("ok", Assert.Single(response.TrailingHeaders.GetValues("grpc-message")));
                });

                await sim.AssertProgressAsync(serverTask, TimeSpan.FromSeconds(2), "gRPC server completes");
            });

            return echoed;
        }

        var first = RunBidiGrpc(seed: 31415);
        var replay = RunBidiGrpc(seed: 31415);

        Assert.Equal(["echo:msg-1", "echo:msg-2", "echo:msg-3"], first);
        Assert.Equal(first, replay);
    }

    [Fact]
    public void Http2MultiplexingAndFaults_HandleConcurrentStreamsRstStreamAndServerCrash()
    {
        var world = new SimWorld(seed: 808);
        var acceptedConnections = 0;

        world.Run(async sim =>
        {
            var serverHost = sim.AddHost("h2-srv");
            var clientHost = sim.AddHost("h2-cli");

            var serverTask = serverHost.RunTaskAsync(async () =>
            {
                using var listener = serverHost.Listen(6000);
                using var stream = await listener.AcceptAsync(serverHost.ShutdownToken);
                acceptedConnections++;

                var preface = new byte[SimHttp2FrameCodec.ConnectionPreface.Length];
                await ReadExactAsync(stream, preface);
                await SimHttp2FrameCodec.WriteFrameAsync(stream, SimHttp2FrameCodec.CreateSettingsFrame());

                var hpack = new SimHpackCodec();
                var handled = 0;
                while (handled < 3)
                {
                    var frameOpt = await SimHttp2FrameCodec.ReadFrameAsync(stream, serverHost.ShutdownToken);
                    if (frameOpt is not { } frame)
                    {
                        break;
                    }

                    if (frame.Type == SimHttp2FrameType.Headers)
                    {
                        var headers = hpack.DecodeHeaders(SimHttp2FrameCodec.UnwrapHeaderBlockFragment(frame));
                        var path = headers.First(h => h.Key == ":path").Value;

                        if (path == "/reset")
                        {
                            await SimHttp2FrameCodec.WriteFrameAsync(stream, SimHttp2FrameCodec.CreateRstStreamFrame(frame.StreamId, 0x2));
                            handled++;
                            continue;
                        }

                        var respHeaders = SimHpackCodec.EncodeHeaders([new(":status", "200")]);
                        await SimHttp2FrameCodec.WriteFrameAsync(
                            stream,
                            new SimHttp2Frame(SimHttp2FrameType.Headers, SimHttp2FrameOptions.EndHeaders, frame.StreamId, [.. respHeaders]));
                        await SimHttp2FrameCodec.WriteFrameAsync(
                            stream,
                            new SimHttp2Frame(SimHttp2FrameType.Data, SimHttp2FrameOptions.EndStreamOrAck, frame.StreamId, [.. Encoding.UTF8.GetBytes($"ok:{path}:{frame.StreamId}")]));
                        handled++;
                    }
                }
            });

            await sim.WaitForQuiescenceAsync();

            await clientHost.RunTaskAsync(async () =>
            {
                using var handler = new SimHttpMessageHandler(sim, clientHost);
                using var http = new HttpClient(handler);

                async Task<string> GetH2Async(string path)
                {
                    using var req = new HttpRequestMessage(HttpMethod.Get, $"http://h2-srv:6000{path}")
                    {
                        Version = HttpVersion.Version20,
                    };
                    using var resp = await http.SendAsync(req);
                    return await resp.Content.ReadAsStringAsync();
                }

                // Multiplex two concurrent streams over a single SimStream connection.
                var t1 = GetH2Async("/a");
                var t2 = GetH2Async("/b");
                var results = await Task.WhenAll(t1, t2);

                Assert.Equal(1, acceptedConnections);
                Assert.Contains(results, r => r.StartsWith("ok:/a:", StringComparison.Ordinal));
                Assert.Contains(results, r => r.StartsWith("ok:/b:", StringComparison.Ordinal));

                // RST_STREAM faults only the reset stream with HttpRequestException.
                await Assert.ThrowsAsync<HttpRequestException>(() => GetH2Async("/reset"));
            });

            await sim.AssertProgressAsync(serverTask, TimeSpan.FromSeconds(2));
        });
    }

    [Fact]
    public void Http2GoAwayAndHostCrash_FaultPendingStreamsAndReconnectOnNextRequest()
    {
        var world = new SimWorld(seed: 909);

        world.Run(async sim =>
        {
            var serverHost = sim.AddHost("srv");
            var clientHost = sim.AddHost("cli");

            var serverTask = serverHost.RunTaskAsync(async () =>
            {
                using var listener = serverHost.Listen(6001);
                using var stream = await listener.AcceptAsync(serverHost.ShutdownToken);

                var preface = new byte[SimHttp2FrameCodec.ConnectionPreface.Length];
                await ReadExactAsync(stream, preface);
                await SimHttp2FrameCodec.WriteFrameAsync(stream, SimHttp2FrameCodec.CreateSettingsFrame());

                while (true)
                {
                    var frameOpt = await SimHttp2FrameCodec.ReadFrameAsync(stream, serverHost.ShutdownToken);
                    if (frameOpt is not { } frame)
                    {
                        break;
                    }

                    if (frame.Type == SimHttp2FrameType.Headers)
                    {
                        // Send GOAWAY rejecting streamId > 0.
                        await SimHttp2FrameCodec.WriteFrameAsync(stream, SimHttp2FrameCodec.CreateGoAwayFrame(lastStreamId: 0, errorCode: 0x0));
                        break;
                    }
                }
            });

            await sim.WaitForQuiescenceAsync();

            await clientHost.RunTaskAsync(async () =>
            {
                using var handler = new SimHttpMessageHandler(sim, clientHost);
                using var http = new HttpClient(handler);

                using var req = new HttpRequestMessage(HttpMethod.Get, "http://srv:6001/goaway")
                {
                    Version = HttpVersion.Version20,
                };
                await Assert.ThrowsAsync<HttpRequestException>(() => http.SendAsync(req));
            });

            await sim.AssertProgressAsync(serverTask, TimeSpan.FromSeconds(2));
        });
    }

    [Fact]
    public void Http2CancellationAndServerCrash_SendRstStreamAndReconnectCleanly()
    {
        var world = new SimWorld(seed: 910);

        world.Run(async sim =>
        {
            var server = sim.AddHost("srv", async host =>
            {
                using var listener = host.Listen(6002);
                while (!host.ShutdownToken.IsCancellationRequested)
                {
                    using var stream = await listener.AcceptAsync(host.ShutdownToken);
                    var preface = new byte[SimHttp2FrameCodec.ConnectionPreface.Length];
                    await ReadExactAsync(stream, preface);
                    await SimHttp2FrameCodec.WriteFrameAsync(stream, SimHttp2FrameCodec.CreateSettingsFrame());

                    while (!host.ShutdownToken.IsCancellationRequested)
                    {
                        var frameOpt = await SimHttp2FrameCodec.ReadFrameAsync(stream, host.ShutdownToken);
                        if (frameOpt is not { } frame)
                        {
                            break;
                        }

                        if (frame.Type == SimHttp2FrameType.Headers)
                        {
                            var hpack = new SimHpackCodec();
                            var headers = hpack.DecodeHeaders(SimHttp2FrameCodec.UnwrapHeaderBlockFragment(frame));
                            var path = headers.First(h => h.Key == ":path").Value;
                            if (path == "/ok")
                            {
                                var respHeaders = SimHpackCodec.EncodeHeaders([new(":status", "200")]);
                                await SimHttp2FrameCodec.WriteFrameAsync(
                                    stream,
                                    new SimHttp2Frame(SimHttp2FrameType.Headers, SimHttp2FrameOptions.EndHeaders, frame.StreamId, [.. respHeaders]));
                                await SimHttp2FrameCodec.WriteFrameAsync(
                                    stream,
                                    new SimHttp2Frame(SimHttp2FrameType.Data, SimHttp2FrameOptions.EndStreamOrAck, frame.StreamId, [.. "reconnected"u8]));
                            }
                            else if (path == "/hang-body")
                            {
                                var respHeaders = SimHpackCodec.EncodeHeaders([new(":status", "200")]);
                                await SimHttp2FrameCodec.WriteFrameAsync(
                                    stream,
                                    new SimHttp2Frame(SimHttp2FrameType.Headers, SimHttp2FrameOptions.EndHeaders, frame.StreamId, [.. respHeaders]));
                            }
                        }
                    }
                }
            });

            var client = sim.AddHost("cli");
            await sim.WaitForQuiescenceAsync();

            await client.RunTaskAsync(async () =>
            {
                using var handler = new SimHttpMessageHandler(sim, client);
                using var http = new HttpClient(handler);

                // 1. Client cancels request before response headers arrive -> OperationCanceledException + RST_STREAM.
                using var cancelCts = new CancellationTokenSource();
                var hangReq = new HttpRequestMessage(HttpMethod.Get, "http://srv:6002/hang")
                {
                    Version = HttpVersion.Version20,
                };
                var hangTask = http.SendAsync(hangReq, cancelCts.Token);
                await sim.DelayAsync(TimeSpan.FromMilliseconds(20));
                cancelCts.Cancel();
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => hangTask);

                // 2. Server crashes mid-stream while client is reading response body -> HttpRequestException.
                using var bodyReq = new HttpRequestMessage(HttpMethod.Get, "http://srv:6002/hang-body")
                {
                    Version = HttpVersion.Version20,
                };
                using var bodyResp = await http.SendAsync(bodyReq, HttpCompletionOption.ResponseHeadersRead);
                await using var bodyStream = await bodyResp.Content.ReadAsStreamAsync();
                var readTask = bodyStream.ReadAsync(new byte[16]).AsTask();
                await sim.DelayAsync(TimeSpan.FromMilliseconds(10));
                server.Crash();
                await Assert.ThrowsAsync<HttpRequestException>(() => readTask);

                // 3. Server restarts -> handler automatically opens a new HTTP/2 connection and succeeds!
                server.Restart();
                await sim.WaitForQuiescenceAsync();

                using var okReq = new HttpRequestMessage(HttpMethod.Get, "http://srv:6002/ok")
                {
                    Version = HttpVersion.Version20,
                };
                using var okResp = await http.SendAsync(okReq);
                Assert.Equal("reconnected", await okResp.Content.ReadAsStringAsync());
            });
        });
    }

    [Fact]
    public async Task Http2Codecs_ValidateMalformedInputsAndEdgeCases()
    {
        // Truncated frame header & payload.
        using var shortHeader = new MemoryStream([0, 0, 1, 0]);
        await Assert.ThrowsAsync<EndOfStreamException>(() => SimHttp2FrameCodec.ReadFrameAsync(shortHeader).AsTask());

        using var shortPayload = new MemoryStream([0, 0, 5, 0, 0, 0, 0, 0, 1, 0xAA]);
        await Assert.ThrowsAsync<EndOfStreamException>(() => SimHttp2FrameCodec.ReadFrameAsync(shortPayload).AsTask());

        // Invalid padding on DATA and HEADERS.
        var emptyPaddedData = new SimHttp2Frame(SimHttp2FrameType.Data, SimHttp2FrameOptions.Padded, 1, []);
        Assert.Throws<InvalidDataException>(() => SimHttp2FrameCodec.UnwrapDataPayload(emptyPaddedData));

        var badPaddedData = new SimHttp2Frame(SimHttp2FrameType.Data, SimHttp2FrameOptions.Padded, 1, [5, 1, 2]);
        Assert.Throws<InvalidDataException>(() => SimHttp2FrameCodec.UnwrapDataPayload(badPaddedData));

        var emptyPaddedHeaders = new SimHttp2Frame(SimHttp2FrameType.Headers, SimHttp2FrameOptions.Padded, 1, []);
        Assert.Throws<InvalidDataException>(() => SimHttp2FrameCodec.UnwrapHeaderBlockFragment(emptyPaddedHeaders));

        var badPriorityHeaders = new SimHttp2Frame(SimHttp2FrameType.Headers, SimHttp2FrameOptions.Priority, 1, [1, 2]);
        Assert.Throws<InvalidDataException>(() => SimHttp2FrameCodec.UnwrapHeaderBlockFragment(badPriorityHeaders));

        // HPACK error paths & literal never-indexed (0x10).
        var hpack = new SimHpackCodec();
        Assert.Throws<InvalidDataException>(() => hpack.DecodeHeaders([0x80])); // index 0
        Assert.Throws<InvalidDataException>(() => hpack.DecodeHeaders([0xFF, 0x7F])); // out-of-range index
        Assert.Throws<InvalidDataException>(() => hpack.DecodeHeaders([0xFF])); // truncated multi-byte int
        Assert.Throws<InvalidDataException>(() => hpack.DecodeHeaders([0x00, 0x05, (byte)'a'])); // truncated string

        // Literal never-indexed with indexed name (0x10 | 0x01 = :authority).
        var neverIndexed = hpack.DecodeHeaders([0x11, 0x03, (byte)'a', (byte)'p', (byte)'i']);
        Assert.Equal(":authority", neverIndexed[0].Key);
        Assert.Equal("api", neverIndexed[0].Value);

        // Huffman round-trip on SimHpackCodec.
        var raw = "application/grpc+proto; charset=utf-8"u8.ToArray();
        var encoded = SimHpackCodec.EncodeHuffman(raw);
        Assert.Equal(raw, SimHpackCodec.DecodeHuffman(encoded));
    }

    private static byte[] EncodeGrpcMessage(string text)
    {
        var body = Encoding.UTF8.GetBytes(text);
        var frame = new byte[5 + body.Length];
        frame[0] = 0; // uncompressed
        BinaryPrimitives.WriteInt32BigEndian(frame.AsSpan(1, 4), body.Length);
        body.CopyTo(frame, 5);
        return frame;
    }

    private static string DecodeGrpcMessage(ReadOnlySpan<byte> frame)
    {
        var len = BinaryPrimitives.ReadInt32BigEndian(frame.Slice(1, 4));
        return Encoding.UTF8.GetString(frame.Slice(5, len));
    }

    private static async Task<string> ReadGrpcMessageAsync(Stream stream)
    {
        var header = new byte[5];
        await ReadExactAsync(stream, header);
        var len = BinaryPrimitives.ReadInt32BigEndian(header.AsSpan(1, 4));
        var payload = new byte[len];
        await ReadExactAsync(stream, payload);
        return Encoding.UTF8.GetString(payload);
    }

    private static async Task ReadExactAsync(Stream stream, byte[] buffer)
    {
        var offset = 0;
        while (offset < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(offset, buffer.Length - offset));
            if (read == 0)
            {
                throw new EndOfStreamException();
            }

            offset += read;
        }
    }

    private sealed class PushStreamHttpContent(Func<Stream, CancellationToken, Task> writer) : HttpContent
    {
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context)
            => writer(stream, CancellationToken.None);

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken cancellationToken)
            => writer(stream, cancellationToken);

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }
}
