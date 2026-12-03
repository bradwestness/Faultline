using System.Buffers.Binary;
using System.Globalization;
using System.Net;
using System.Reflection;

namespace Faultline.Network;

/// <summary>
/// Single-threaded, deterministic HTTP/2 (h2c) client connection over <see cref="SimStream"/>.
/// Supports stream multiplexing, full bidirectional streaming, HPACK headers/trailers (including
/// gRPC <c>grpc-status</c>), flow-control <c>WINDOW_UPDATE</c>, <c>PING</c>, <c>RST_STREAM</c>, and <c>GOAWAY</c>.
/// </summary>
internal sealed class SimHttp2ClientConnection : IDisposable
{
    private sealed class StreamState(
        int streamId,
        HttpRequestMessage request,
        SimHttp2ResponseStream responseStream,
        TaskCompletionSource<HttpResponseMessage> headersReady)
    {
        public int StreamId { get; } = streamId;

        public HttpRequestMessage Request { get; } = request;

        public SimHttp2ResponseStream ResponseStream { get; } = responseStream;

        public TaskCompletionSource<HttpResponseMessage> HeadersReady { get; } = headersReady;

        public HttpResponseMessage? Response { get; set; }

        public bool HeadersReceived { get; set; }

        public List<byte>? PendingHeaderBlock { get; set; }

        public bool PendingHeaderBlockEndStream { get; set; }
    }

    private const ushort SettingInitialWindowSize = 0x4;
    private const uint ClientInitialWindowSize = 1_048_576;

    private static readonly MethodInfo? SerializeToStreamMethod = typeof(HttpContent).GetMethod(
        "SerializeToStreamAsync",
        BindingFlags.Instance | BindingFlags.NonPublic,
        binder: null,
        [typeof(Stream), typeof(TransportContext), typeof(CancellationToken)],
        modifiers: null);

    private readonly SimEngine _engine;
    private readonly SimHost _host;
    private readonly SimStream _stream;
    private readonly SimHpackCodec _hpack = new();
    private readonly Dictionary<int, StreamState> _streams = [];
    private int _nextStreamId = 1;
    private bool _closed;

    private SimHttp2ClientConnection(SimEngine engine, SimHost host, SimStream stream)
    {
        _engine = engine;
        _host = host;
        _stream = stream;
    }

    public bool IsOpen => !_closed;

    public static async Task<SimHttp2ClientConnection> ConnectAsync(
        SimWorld world,
        SimHost caller,
        string host,
        int port,
        CancellationToken cancellationToken)
    {
        var stream = await world.Network.ConnectAsync(caller, host, port, cancellationToken);
        var conn = new SimHttp2ClientConnection(world.Engine, caller, stream);

        // Send RFC 9113 client connection preface + initial SETTINGS frame.
        await stream.WriteAsync(SimHttp2FrameCodec.ConnectionPreface.ToArray(), cancellationToken);
        var settings = SimHttp2FrameCodec.CreateSettingsFrame(
            ack: false,
            (SettingInitialWindowSize, ClientInitialWindowSize));
        await SimHttp2FrameCodec.WriteFrameAsync(stream, settings, cancellationToken);

        _ = caller.RunTaskAsync(conn.ReadLoopAsync);
        return conn;
    }

    public async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        Uri uri,
        CancellationToken cancellationToken)
    {
        if (_closed)
        {
            throw new HttpRequestException("Simulated HTTP/2 connection is closed.");
        }

        var streamId = _nextStreamId;
        _nextStreamId += 2;

        var responseStream = new SimHttp2ResponseStream(_engine, _host);
        var headersReady = new TaskCompletionSource<HttpResponseMessage>();
        var state = new StreamState(streamId, request, responseStream, headersReady);
        _streams.Add(streamId, state);

        CancellationTokenRegistration ctr = default;
        if (cancellationToken.CanBeCanceled)
        {
            ctr = cancellationToken.Register(() =>
                _engine.EnqueueReady(_host, () =>
                {
                    var oce = new OperationCanceledException(cancellationToken);
                    responseStream.Fault(oce);
                    SimEngine.CompleteDeterministically(() => headersReady.TrySetCanceled(cancellationToken));
                    if (!_closed)
                    {
                        _ = SimHttp2FrameCodec.WriteFrameAsync(
                            _stream,
                            SimHttp2FrameCodec.CreateRstStreamFrame(streamId, errorCode: 0x8),
                            CancellationToken.None).AsTask();
                    }
                }));
        }

        try
        {
            var headerBlock = EncodeRequestHeaders(request, uri);
            var hasBody = request.Content is not null;
            var flags = SimHttp2FrameOptions.EndHeaders | (hasBody ? SimHttp2FrameOptions.None : SimHttp2FrameOptions.EndStreamOrAck);

            await SimHttp2FrameCodec.WriteFrameAsync(
                _stream,
                new SimHttp2Frame(SimHttp2FrameType.Headers, flags, streamId, [.. headerBlock]),
                cancellationToken);

            if (hasBody && request.Content is { } content)
            {
                // Pump request body concurrently so bidirectional streaming works while awaiting response headers/data.
                _ = _host.RunTaskAsync(() => PumpRequestBodyAsync(streamId, content));
            }

            return await headersReady.Task;
        }
        finally
        {
            ctr.Dispose();
        }
    }

    private async Task PumpRequestBodyAsync(int streamId, HttpContent content)
    {
        try
        {
            using var writer = new SimHttp2RequestStream((chunk, ct) => WriteDataChunksAsync(streamId, chunk, ct));
            if (SerializeToStreamMethod is not null)
            {
                var task = (Task?)SerializeToStreamMethod.Invoke(content, [writer, null, CancellationToken.None]);
                if (task is not null)
                {
                    await task;
                }
            }
            else
            {
                await content.CopyToAsync(writer);
            }

            if (!_closed)
            {
                await SimHttp2FrameCodec.WriteFrameAsync(
                    _stream,
                    new SimHttp2Frame(SimHttp2FrameType.Data, SimHttp2FrameOptions.EndStreamOrAck, streamId, []),
                    CancellationToken.None);
            }
        }
        catch (OperationCanceledException)
        {
            _engine.RecordTrace(_host.Name, "http2", $"stream {streamId} body pump cancelled");
        }
        catch (Exception ex)
        {
            if (_streams.TryGetValue(streamId, out var state))
            {
                state.ResponseStream.Fault(ex);
                SimEngine.CompleteDeterministically(() => state.HeadersReady.TrySetException(ex));
            }
        }
    }

    private async ValueTask WriteDataChunksAsync(int streamId, ReadOnlyMemory<byte> data, CancellationToken cancellationToken)
    {
        var offset = 0;
        while (offset < data.Length && !_closed)
        {
            var size = Math.Min(SimHttp2FrameCodec.DefaultMaxFrameSize, data.Length - offset);
            var payload = data.Slice(offset, size).ToArray();
            await SimHttp2FrameCodec.WriteFrameAsync(
                _stream,
                new SimHttp2Frame(SimHttp2FrameType.Data, SimHttp2FrameOptions.None, streamId, [.. payload]),
                cancellationToken);
            offset += size;
        }
    }

    private async Task ReadLoopAsync()
    {
        try
        {
            while (!_closed)
            {
                var frameOpt = await SimHttp2FrameCodec.ReadFrameAsync(_stream, _host.ShutdownToken);
                if (frameOpt is not { } frame)
                {
                    CloseAll(new HttpRequestException("Simulated HTTP/2 connection closed by peer."));
                    return;
                }

                await HandleFrameAsync(frame);
            }
        }
        catch (OperationCanceledException)
        {
            CloseAll(new HttpRequestException("Simulated HTTP/2 host shut down."));
        }
        catch (Exception ex)
        {
            CloseAll(new HttpRequestException(ex.Message, ex));
        }
    }

    private async Task HandleFrameAsync(SimHttp2Frame frame)
    {
        _engine.RecordTrace(_host.Name, "http2", $"recv {frame.Type} stream={frame.StreamId} flags={frame.Flags} len={frame.Payload.Length}");
        switch (frame.Type)
        {
            case SimHttp2FrameType.Settings:
                if ((frame.Flags & SimHttp2FrameOptions.EndStreamOrAck) == 0)
                {
                    await SimHttp2FrameCodec.WriteFrameAsync(_stream, SimHttp2FrameCodec.CreateSettingsFrame(ack: true));
                }

                break;

            case SimHttp2FrameType.Ping:
                if ((frame.Flags & SimHttp2FrameOptions.EndStreamOrAck) == 0)
                {
                    await SimHttp2FrameCodec.WriteFrameAsync(_stream, SimHttp2FrameCodec.CreatePingFrame(frame.Payload.AsSpan(), ack: true));
                }

                break;

            case SimHttp2FrameType.Headers:
                HandleHeadersFrame(frame);
                break;

            case SimHttp2FrameType.Continuation:
                HandleContinuationFrame(frame);
                break;

            case SimHttp2FrameType.Data:
                await HandleDataFrameAsync(frame);
                break;

            case SimHttp2FrameType.RstStream:
                HandleRstStreamFrame(frame);
                break;

            case SimHttp2FrameType.GoAway:
                var lastId = frame.Payload.Length >= 4
                    ? BinaryPrimitives.ReadInt32BigEndian(frame.Payload.AsSpan(0, 4)) & 0x7FFF_FFFF
                    : 0;
                CloseStreamsAbove(lastId, new HttpRequestException("Simulated HTTP/2 peer sent GOAWAY."));
                break;

            case SimHttp2FrameType.WindowUpdate:
            case SimHttp2FrameType.Priority:
            case SimHttp2FrameType.PushPromise:
                break;
        }
    }

    private void HandleHeadersFrame(SimHttp2Frame frame)
    {
        if (!_streams.TryGetValue(frame.StreamId, out var state))
        {
            return;
        }

        var fragment = SimHttp2FrameCodec.UnwrapHeaderBlockFragment(frame);
        var endStream = (frame.Flags & SimHttp2FrameOptions.EndStreamOrAck) != 0;

        if ((frame.Flags & SimHttp2FrameOptions.EndHeaders) != 0)
        {
            ApplyHeaderBlock(state, fragment, endStream);
        }
        else
        {
            state.PendingHeaderBlock = [.. fragment];
            state.PendingHeaderBlockEndStream = endStream;
        }
    }

    private void HandleContinuationFrame(SimHttp2Frame frame)
    {
        if (!_streams.TryGetValue(frame.StreamId, out var state) || state.PendingHeaderBlock is null)
        {
            return;
        }

        state.PendingHeaderBlock.AddRange(frame.Payload);
        if ((frame.Flags & SimHttp2FrameOptions.EndHeaders) != 0)
        {
            var block = state.PendingHeaderBlock.ToArray();
            var endStream = state.PendingHeaderBlockEndStream;
            state.PendingHeaderBlock = null;
            ApplyHeaderBlock(state, block, endStream);
        }
    }

    private void ApplyHeaderBlock(StreamState state, ReadOnlySpan<byte> headerBlock, bool endStream)
    {
        var headers = _hpack.DecodeHeaders(headerBlock);

        if (!state.HeadersReceived)
        {
            state.HeadersReceived = true;
            var statusCode = HttpStatusCode.OK;
            var response = new HttpResponseMessage(statusCode)
            {
                Version = HttpVersion.Version20,
                RequestMessage = state.Request,
                Content = new SimHttp2ResponseContent(state.ResponseStream),
            };

            foreach (var (name, value) in headers)
            {
                if (string.Equals(name, ":status", StringComparison.Ordinal))
                {
                    if (int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
                        && Enum.IsDefined(typeof(HttpStatusCode), parsed))
                    {
                        response.StatusCode = (HttpStatusCode)parsed;
                    }
                }
                else if (!name.StartsWith(':'))
                {
                    if (!response.Headers.TryAddWithoutValidation(name, value))
                    {
                        response.Content.Headers.TryAddWithoutValidation(name, value);
                    }
                }
            }

            state.Response = response;
            if (endStream)
            {
                state.ResponseStream.Complete();
                _streams.Remove(state.StreamId);
            }

            SimEngine.CompleteDeterministically(() => state.HeadersReady.TrySetResult(response));
        }
        else
        {
            // Trailing HEADERS frame (e.g., gRPC grpc-status / grpc-message).
            if (state.Response is { } response)
            {
                foreach (var (name, value) in headers)
                {
                    if (!name.StartsWith(':'))
                    {
                        response.TrailingHeaders.TryAddWithoutValidation(name, value);
                    }
                }
            }

            if (endStream)
            {
                state.ResponseStream.Complete();
                _streams.Remove(state.StreamId);
            }
        }
    }

    private async Task HandleDataFrameAsync(SimHttp2Frame frame)
    {
        if (!_streams.TryGetValue(frame.StreamId, out var state))
        {
            return;
        }

        var data = SimHttp2FrameCodec.UnwrapDataPayload(frame);
        if (!data.IsEmpty)
        {
            state.ResponseStream.PushData(data);
        }

        if (frame.Payload.Length > 0 && !_closed)
        {
            await SimHttp2FrameCodec.WriteFrameAsync(_stream, SimHttp2FrameCodec.CreateWindowUpdateFrame(0, frame.Payload.Length));
            await SimHttp2FrameCodec.WriteFrameAsync(_stream, SimHttp2FrameCodec.CreateWindowUpdateFrame(frame.StreamId, frame.Payload.Length));
        }

        if ((frame.Flags & SimHttp2FrameOptions.EndStreamOrAck) != 0)
        {
            state.ResponseStream.Complete();
            _streams.Remove(frame.StreamId);
        }
    }

    private void HandleRstStreamFrame(SimHttp2Frame frame)
    {
        if (!_streams.Remove(frame.StreamId, out var state))
        {
            return;
        }

        var errorCode = frame.Payload.Length >= 4
            ? BinaryPrimitives.ReadUInt32BigEndian(frame.Payload.AsSpan())
            : 0U;
        var ex = new HttpRequestException($"Simulated HTTP/2 stream {frame.StreamId} reset by peer (error 0x{errorCode:X}).");
        state.ResponseStream.Fault(ex);
        SimEngine.CompleteDeterministically(() => state.HeadersReady.TrySetException(ex));
    }

    private void CloseStreamsAbove(int lastStreamId, Exception error)
    {
        _closed = true;
        foreach (var (id, state) in _streams.ToArray())
        {
            if (id > lastStreamId)
            {
                _streams.Remove(id);
                state.ResponseStream.Fault(error);
                SimEngine.CompleteDeterministically(() => state.HeadersReady.TrySetException(error));
            }
        }
    }

    private void CloseAll(Exception error)
    {
        if (_closed)
        {
            return;
        }

        _closed = true;
        foreach (var state in _streams.Values.ToArray())
        {
            state.ResponseStream.Fault(error);
            SimEngine.CompleteDeterministically(() => state.HeadersReady.TrySetException(error));
        }

        _streams.Clear();
    }

    private static byte[] EncodeRequestHeaders(HttpRequestMessage request, Uri uri)
    {
        var headers = new List<KeyValuePair<string, string>>
        {
            new(":method", request.Method.Method),
            new(":scheme", uri.Scheme),
            new(":authority", uri.IsDefaultPort ? uri.Host : $"{uri.Host}:{uri.Port}"),
            new(":path", uri.PathAndQuery),
        };

        foreach (var header in request.Headers)
        {
            if (string.Equals(header.Key, "Host", StringComparison.OrdinalIgnoreCase)
                || string.Equals(header.Key, "Connection", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            headers.Add(new KeyValuePair<string, string>(header.Key, string.Join(", ", header.Value)));
        }

        if (request.Content is not null)
        {
            foreach (var header in request.Content.Headers)
            {
                headers.Add(new KeyValuePair<string, string>(header.Key, string.Join(", ", header.Value)));
            }
        }

        return SimHpackCodec.EncodeHeaders(headers);
    }

    public void Dispose()
    {
        CloseAll(new ObjectDisposedException(nameof(SimHttp2ClientConnection)));
        _stream.Dispose();
    }
}
