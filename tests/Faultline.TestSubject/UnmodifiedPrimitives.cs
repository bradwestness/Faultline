using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Faultline.TestSubject;

/// <summary>
/// Zero-Faultline-dependency code using FileStream, System.Threading.Timer,
/// TcpClient/TcpListener, and raw Socket for end-to-end IL rewriting verification.
/// </summary>
public static class UnmodifiedPrimitives
{
    public static async Task<string> WriteAndReadFileStreamAsync(string path, string content, bool flushToDisk)
    {
        await using (var writeStream = new FileStream(path, FileMode.Create, FileAccess.ReadWrite, FileShare.None, 4096, useAsync: true))
        {
            var bytes = Encoding.UTF8.GetBytes(content);
            await writeStream.WriteAsync(bytes);
            if (flushToDisk)
            {
                await writeStream.FlushAsync();
            }
        }

        await using var readStream = new FileStream(path, FileMode.Open, FileAccess.Read);
        var buffer = new byte[128];
        var read = await readStream.ReadAsync(buffer);
        return Encoding.UTF8.GetString(buffer, 0, read);
    }

    public static async Task<int> RunPeriodicTimerAsync(int dueMs, int periodMs, int waitMs)
    {
        var count = 0;
        using var timer = new Timer(_ => count++, null, dueMs, periodMs);
        await Task.Delay(waitMs);
        timer.Change(Timeout.Infinite, Timeout.Infinite);
        await Task.Delay(periodMs * 3);
        return count;
    }

    public static async Task RunTcpEchoServerAsync(int port, CancellationToken cancellationToken)
    {
        var listener = new TcpListener(IPAddress.Any, port);
        listener.Start();
        try
        {
            using var client = await listener.AcceptTcpClientAsync(cancellationToken);
            using var stream = client.GetStream();
            var buffer = new byte[256];
            var read = await stream.ReadAsync(buffer, cancellationToken);
            if (read > 0)
            {
                await stream.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
            }
        }
        finally
        {
            listener.Stop();
            listener.Dispose();
        }
    }

    public static async Task<string> SendTcpEchoAsync(string host, int port, string payload, CancellationToken cancellationToken)
    {
        using var client = new TcpClient();
        await client.ConnectAsync(host, port, cancellationToken);
        using var stream = client.GetStream();
        var bytes = Encoding.UTF8.GetBytes(payload);
        await stream.WriteAsync(bytes, cancellationToken);
        var buffer = new byte[256];
        var read = await stream.ReadAsync(buffer, cancellationToken);
        return Encoding.UTF8.GetString(buffer, 0, read);
    }

    public static async Task RunRawSocketEchoServerAsync(int port, CancellationToken cancellationToken)
    {
        using var listener = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        listener.Bind(new IPEndPoint(IPAddress.Any, port));
        listener.Listen(16);

        using var accepted = await listener.AcceptAsync(cancellationToken);
        var buffer = new byte[256];
        var read = await accepted.ReceiveAsync(buffer, SocketFlags.None, cancellationToken);
        if (read > 0)
        {
            _ = await accepted.SendAsync(buffer.AsMemory(0, read), SocketFlags.None, cancellationToken);
        }

        accepted.Shutdown(SocketShutdown.Both);
    }

    public static async Task<string> SendRawSocketEchoAsync(string host, int port, string payload, CancellationToken cancellationToken)
    {
        using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        await socket.ConnectAsync(host, port, cancellationToken);
        var bytes = Encoding.UTF8.GetBytes(payload);
        _ = await socket.SendAsync(bytes, SocketFlags.None, cancellationToken);
        var buffer = new byte[256];
        var read = await socket.ReceiveAsync(buffer, SocketFlags.None, cancellationToken);
        socket.Shutdown(SocketShutdown.Both);
        return Encoding.UTF8.GetString(buffer, 0, read);
    }
}
