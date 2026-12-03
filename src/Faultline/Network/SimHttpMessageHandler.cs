using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Faultline.Network;

/// <summary>
/// A 100% deterministic, single-threaded HTTP/1.1 &amp; HTTP/2 (h2c) <see cref="HttpMessageHandler"/> that executes
/// requests directly over <see cref="SimNetwork"/> and <see cref="SimStream"/> without spawning
/// background <see cref="ThreadPool"/> connection-pool threads or real wall-clock timers.
/// </summary>
public sealed class SimHttpMessageHandler(SimWorld world, SimHost? originHost = null) : HttpMessageHandler
{
    private readonly record struct Http2PoolKey(string CallerHost, string TargetHost, int TargetPort);

    private readonly Dictionary<Http2PoolKey, Task<SimHttp2ClientConnection>> _http2Connections = [];

    internal Task<HttpResponseMessage> SendSimulatedAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
        => SendAsync(request, cancellationToken);

    protected override Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.RequestUri is null)
        {
            throw new InvalidOperationException("RequestUri must be specified.");
        }

        var caller = SimContext.CurrentHost ?? originHost
            ?? throw new InvalidOperationException(
                "Cannot send a simulated HTTP request outside a SimHost. Run the client inside sim.AddHost(...).");

        var tcs = new TaskCompletionSource<HttpResponseMessage>();
        if (request.Version.Major >= 2)
        {
            _ = ExecuteSendHttp2Async(caller, request, request.RequestUri, tcs, cancellationToken);
        }
        else
        {
            _ = ExecuteSendAsync(caller, request, request.RequestUri, tcs, cancellationToken);
        }

        return tcs.Task;
    }

    private async Task ExecuteSendHttp2Async(
        SimHost caller,
        HttpRequestMessage request,
        Uri uri,
        TaskCompletionSource<HttpResponseMessage> tcs,
        CancellationToken cancellationToken)
    {
        try
        {
            var conn = await GetOrConnectHttp2Async(caller, uri, cancellationToken);
            var response = await conn.SendAsync(request, uri, cancellationToken);
            SimEngine.CompleteDeterministically(() => tcs.TrySetResult(response));
        }
        catch (OperationCanceledException oce)
        {
            SimEngine.CompleteDeterministically(() => tcs.TrySetCanceled(oce.CancellationToken));
        }
        catch (SocketException ex)
        {
            SimEngine.CompleteDeterministically(() => tcs.TrySetException(new HttpRequestException(ex.Message, ex)));
        }
        catch (IOException ex)
        {
            SimEngine.CompleteDeterministically(() => tcs.TrySetException(new HttpRequestException(ex.Message, ex)));
        }
        catch (Exception ex)
        {
            SimEngine.CompleteDeterministically(() => tcs.TrySetException(ex));
        }
    }

    private async Task<SimHttp2ClientConnection> GetOrConnectHttp2Async(
        SimHost caller,
        Uri uri,
        CancellationToken cancellationToken)
    {
        var key = new Http2PoolKey(caller.Name, uri.Host, uri.Port);
        if (!_http2Connections.TryGetValue(key, out var connTask) || connTask.IsFaulted || connTask.IsCanceled)
        {
            connTask = SimHttp2ClientConnection.ConnectAsync(world, caller, uri.Host, uri.Port, cancellationToken);
            _http2Connections[key] = connTask;
        }

        var conn = await connTask;
        if (!conn.IsOpen)
        {
            connTask = SimHttp2ClientConnection.ConnectAsync(world, caller, uri.Host, uri.Port, cancellationToken);
            _http2Connections[key] = connTask;
            conn = await connTask;
        }

        return conn;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            foreach (var connTask in _http2Connections.Values)
            {
                if (connTask.IsCompletedSuccessfully)
                {
                    connTask.Result.Dispose();
                }
            }

            _http2Connections.Clear();
        }

        base.Dispose(disposing);
    }

    private async Task ExecuteSendAsync(
        SimHost caller,
        HttpRequestMessage request,
        Uri uri,
        TaskCompletionSource<HttpResponseMessage> tcs,
        CancellationToken cancellationToken)
    {
        try
        {
            using var stream = await world.Network.ConnectAsync(caller, uri.Host, uri.Port, cancellationToken);
            var requestBytes = await BuildRequestBytesAsync(request, uri, cancellationToken);
            await stream.WriteAsync(requestBytes, cancellationToken);

            var responseBytes = await ReadAllBytesAsync(stream, cancellationToken);
            var response = ParseResponse(responseBytes, request);
            SimEngine.CompleteDeterministically(() => tcs.TrySetResult(response));
        }
        catch (OperationCanceledException oce)
        {
            SimEngine.CompleteDeterministically(() => tcs.TrySetCanceled(oce.CancellationToken));
        }
        catch (SocketException ex)
        {
            SimEngine.CompleteDeterministically(() => tcs.TrySetException(new HttpRequestException(ex.Message, ex)));
        }
        catch (IOException ex)
        {
            SimEngine.CompleteDeterministically(() => tcs.TrySetException(new HttpRequestException(ex.Message, ex)));
        }
        catch (Exception ex)
        {
            SimEngine.CompleteDeterministically(() => tcs.TrySetException(ex));
        }
    }

    private static async Task<byte[]> BuildRequestBytesAsync(
        HttpRequestMessage request,
        Uri uri,
        CancellationToken cancellationToken)
    {
        var body = request.Content is not null
            ? await request.Content.ReadAsByteArrayAsync(cancellationToken)
            : [];

        var sb = new StringBuilder();
        sb.Append(request.Method.Method).Append(' ').Append(uri.PathAndQuery).Append(" HTTP/1.1\r\n");
        sb.Append("Host: ").Append(uri.IsDefaultPort ? uri.Host : $"{uri.Host}:{uri.Port}").Append("\r\n");
        sb.Append("Connection: close\r\n");

        foreach (var header in request.Headers)
        {
            sb.Append(header.Key).Append(": ").Append(string.Join(", ", header.Value)).Append("\r\n");
        }

        if (request.Content is not null)
        {
            foreach (var header in request.Content.Headers)
            {
                sb.Append(header.Key).Append(": ").Append(string.Join(", ", header.Value)).Append("\r\n");
            }

            if (!request.Content.Headers.Contains("Content-Length"))
            {
                sb.Append("Content-Length: ").Append(body.Length).Append("\r\n");
            }
        }

        sb.Append("\r\n");
        var headerBytes = Encoding.ASCII.GetBytes(sb.ToString());
        if (body.Length == 0)
        {
            return headerBytes;
        }

        var combined = new byte[headerBytes.Length + body.Length];
        headerBytes.CopyTo(combined, 0);
        body.CopyTo(combined, headerBytes.Length);
        return combined;
    }

    private static async Task<byte[]> ReadAllBytesAsync(SimStream stream, CancellationToken cancellationToken)
    {
        using var ms = new MemoryStream();
        var buffer = new byte[4096];
        while (true)
        {
            var read = await stream.ReadAsync(buffer, cancellationToken);
            if (read == 0)
            {
                break;
            }

            ms.Write(buffer, 0, read);
        }

        return ms.ToArray();
    }

    private static HttpResponseMessage ParseResponse(byte[] rawBytes, HttpRequestMessage request)
    {
        var separatorIndex = FindHeaderBodySeparator(rawBytes);
        if (separatorIndex < 0)
        {
            throw new HttpRequestException("Malformed HTTP/1.1 response: missing header terminator.");
        }

        var headerText = Encoding.ASCII.GetString(rawBytes, 0, separatorIndex);
        var lines = headerText.Split("\r\n", StringSplitOptions.None);
        var statusParts = lines[0].Split(' ', 3);
        if (statusParts.Length < 2 ||
            !int.TryParse(statusParts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var statusCode) ||
            !Enum.IsDefined(typeof(HttpStatusCode), statusCode))
        {
            throw new HttpRequestException($"Malformed HTTP/1.1 status line: '{lines[0]}'.");
        }

        var bodyStart = separatorIndex + 4;
        var bodyBytes = rawBytes[bodyStart..];
#pragma warning disable FE0429 // Validated with Enum.IsDefined(typeof(HttpStatusCode), statusCode) above
        var response = new HttpResponseMessage((HttpStatusCode)statusCode)
#pragma warning restore FE0429
        {
            RequestMessage = request,
            ReasonPhrase = statusParts.Length == 3 ? statusParts[2] : null,
            Content = new ByteArrayContent(bodyBytes),
        };

        for (var i = 1; i < lines.Length; i++)
        {
            var colon = lines[i].IndexOf(':', StringComparison.Ordinal);
            if (colon <= 0)
            {
                continue;
            }

            var name = lines[i][..colon].Trim();
            var value = lines[i][(colon + 1)..].Trim();
            if (!response.Headers.TryAddWithoutValidation(name, value))
            {
                response.Content.Headers.TryAddWithoutValidation(name, value);
            }
        }

        return response;
    }

    private static int FindHeaderBodySeparator(ReadOnlySpan<byte> data)
    {
        for (var i = 0; i <= data.Length - 4; i++)
        {
            if (data[i] == '\r' && data[i + 1] == '\n' && data[i + 2] == '\r' && data[i + 3] == '\n')
            {
                return i;
            }
        }

        return -1;
    }
}
