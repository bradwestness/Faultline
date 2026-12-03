using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading.Channels;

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

    public static async Task<(TimeSpan ElapsedSingle, TimeSpan ElapsedPair)> MeasureVirtualStopwatchAsync(TimeSpan delay)
    {
        var start = Stopwatch.GetTimestamp();
        await Task.Delay(delay);
        var end = Stopwatch.GetTimestamp();
        return (Stopwatch.GetElapsedTime(start), Stopwatch.GetElapsedTime(start, end));
    }

    public static Task WaitTaskWithTokenAsync(Task target, CancellationToken ct)
        => target.WaitAsync(ct);

    public static Task WaitTaskWithTimeoutAsync(Task target, TimeSpan timeout)
        => target.WaitAsync(timeout);

    public static Task WaitTaskWithTimeProviderAsync(Task target, TimeSpan timeout, TimeProvider timeProvider)
        => target.WaitAsync(timeout, timeProvider);

    public static Task WaitTaskWithTimeProviderAndTokenAsync(Task target, TimeSpan timeout, TimeProvider timeProvider, CancellationToken ct)
        => target.WaitAsync(timeout, timeProvider, ct);

    public static Task<int> WaitGenericTaskWithTokenAsync(Task<int> target, CancellationToken ct)
        => target.WaitAsync(ct);

    public static Task<int> WaitGenericTaskWithTimeoutAsync(Task<int> target, TimeSpan timeout, CancellationToken ct)
        => target.WaitAsync(timeout, ct);

    public static Task<int> WaitGenericTaskWithTimeProviderAsync(Task<int> target, TimeSpan timeout, TimeProvider timeProvider)
        => target.WaitAsync(timeout, timeProvider);

    public static Task<int> WaitGenericTaskWithTimeProviderAndTokenAsync(Task<int> target, TimeSpan timeout, TimeProvider timeProvider, CancellationToken ct)
        => target.WaitAsync(timeout, timeProvider, ct);

    public static Task DelayInfiniteTimeSpanAsync(CancellationToken ct)
        => Task.Delay(Timeout.InfiniteTimeSpan, ct);

    public static Task DelayInfiniteMsAsync(CancellationToken ct)
        => Task.Delay(Timeout.Infinite, ct);

    public static Task DelayWithTimeProviderAsync(TimeSpan delay, TimeProvider timeProvider, CancellationToken ct)
        => Task.Delay(delay, timeProvider, ct);

    public static CancellationTokenSource CreateCtsWithTimeProvider(TimeSpan delay, TimeProvider timeProvider)
        => new(delay, timeProvider);

    public static CancellationTokenSource CreateInfiniteCts()
        => new(Timeout.InfiniteTimeSpan);

    public static void ResetCtsCancelAfter(CancellationTokenSource cts, TimeSpan delay)
        => cts.CancelAfter(delay);

    public static async Task<int> TickPeriodicTimerWithTimeProviderAsync(TimeSpan period, TimeProvider timeProvider, int ticks)
    {
        using var timer = new PeriodicTimer(period, timeProvider);
        var count = 0;
        while (count < ticks && await timer.WaitForNextTickAsync())
        {
            count++;
        }

        return count;
    }

    public static async Task<(DateTimeOffset UtcBefore, DateTimeOffset UtcAfter, DateTimeOffset LocalAfter, TimeSpan Elapsed, bool TimerFired)>
        ExerciseCachedTimeProviderInstanceAsync(TimeProvider timeProvider, TimeSpan advance)
    {
        var utcBefore = timeProvider.GetUtcNow();
        var startTs = timeProvider.GetTimestamp();
        var fired = false;
        using var timer = timeProvider.CreateTimer(_ => fired = true, null, advance, Timeout.InfiniteTimeSpan);
        await Task.Delay(advance, timeProvider);
        var utcAfter = timeProvider.GetUtcNow();
        var localAfter = timeProvider.GetLocalNow();
        var elapsed = timeProvider.GetElapsedTime(startTs);
        return (utcBefore, utcAfter, localAfter, elapsed, fired);
    }

    public static async Task<(List<int> Items, List<int> ThreadIds)> ReadChannelAllConfigureAwaitFalseAsync(
        ChannelReader<int> reader,
        CancellationToken ct)
    {
        var items = new List<int>();
        var threads = new List<int>();
        await foreach (var item in reader.ReadAllAsync(ct).ConfigureAwait(false))
        {
            threads.Add(Environment.CurrentManagedThreadId);
            items.Add(item);
        }

        return (items, threads);
    }

    public static async Task<(List<int> Results, List<int> ThreadIds)> RunWhenEachConfigureAwaitFalseAsync(params Task<int>[] tasks)
    {
        var results = new List<int>();
        var threads = new List<int>();
        await foreach (var completed in Task.WhenEach(tasks).ConfigureAwait(false))
        {
            threads.Add(Environment.CurrentManagedThreadId);
            results.Add(await completed.ConfigureAwait(false));
        }

        return (results, threads);
    }

    public static async Task<int> RunAsyncDisposableConfigureAwaitFalseAsync(IAsyncDisposable resource)
    {
        await using (resource.ConfigureAwait(false))
        {
            await Task.Delay(5).ConfigureAwait(false);
        }

        return Environment.CurrentManagedThreadId;
    }

    public static async Task<(int Value, List<int> ThreadIds)> RunContinueWithAndThreadPoolAsync()
    {
        var threads = new List<int>();
        var tcs = new TaskCompletionSource<int>();

        ThreadPool.QueueUserWorkItem(
            static state =>
            {
                state.Threads.Add(Environment.CurrentManagedThreadId);
                state.Tcs.TrySetResult(21);
            },
            (Threads: threads, Tcs: tcs),
            preferLocal: false);

        var doubled = await tcs.Task.ContinueWith(t =>
        {
            threads.Add(Environment.CurrentManagedThreadId);
            return t.Result * 2;
        });

        var longRunningResult = await Task.Factory.StartNew(
            state =>
            {
                threads.Add(Environment.CurrentManagedThreadId);
                return (int)state! + 1;
            },
            doubled,
            CancellationToken.None,
            TaskCreationOptions.LongRunning,
            TaskScheduler.Default);

        var voidContinued = new TaskCompletionSource();
        _ = Task.Delay(5).ContinueWith(
            _ =>
            {
                threads.Add(Environment.CurrentManagedThreadId);
                voidContinued.TrySetResult();
            },
            TaskScheduler.Default);
        await voidContinued.Task;

        return (longRunningResult, threads);
    }

    public static async Task<(TimeSpan First, TimeSpan Paused, TimeSpan AfterRestart, long Ms, long Ticks, bool RunningBeforeStop, bool RunningAfterStop)>
        MeasureVirtualStopwatchInstanceAsync()
    {
        var sw = Stopwatch.StartNew();
        await Task.Delay(TimeSpan.FromMinutes(2));
        var first = sw.Elapsed;
        var runningBeforeStop = sw.IsRunning;
        sw.Stop();
        var runningAfterStop = sw.IsRunning;
        await Task.Delay(TimeSpan.FromMinutes(3));
        var paused = sw.Elapsed;
        sw.Restart();
        await Task.Delay(TimeSpan.FromSeconds(15));
        var afterRestart = sw.Elapsed;
        var ms = sw.ElapsedMilliseconds;
        var ticks = sw.ElapsedTicks;
        sw.Reset();
        var manual = new Stopwatch();
        manual.Start();
        await Task.Delay(TimeSpan.FromSeconds(1));
        manual.Stop();
        return (first, paused, afterRestart + manual.Elapsed, ms, ticks, runningBeforeStop, runningAfterStop);
    }

    public static async Task<(string[] Lines, string Text, byte[] Bytes)> ExerciseFileAsyncOverloadsAsync(string basePath)
    {
        await File.WriteAllLinesAsync(basePath + ".lines", ["alpha", "beta"], CancellationToken.None);
        await File.AppendAllLinesAsync(basePath + ".lines", ["gamma"], CancellationToken.None);
        var lines = await File.ReadAllLinesAsync(basePath + ".lines", CancellationToken.None);

        await File.WriteAllTextAsync(basePath + ".txt", "hello ", Encoding.UTF8, CancellationToken.None);
        await File.AppendAllTextAsync(basePath + ".txt", "world", Encoding.UTF8, CancellationToken.None);
        var text = await File.ReadAllTextAsync(basePath + ".txt", Encoding.UTF8, CancellationToken.None);

        ReadOnlyMemory<byte> payload = new byte[] { 1, 2, 3, 4 };
        await File.WriteAllBytesAsync(basePath + ".bin", payload, CancellationToken.None);
        var bytes = await File.ReadAllBytesAsync(basePath + ".bin", CancellationToken.None);

        return (lines, text, bytes);
    }

    public static async Task<(string Body, IPAddress[] V4Addresses, IPAddress[] V6Addresses, string EntryHost)>
        ExerciseHttpClientHandlerAndDnsFamilyAsync(string hostName, int port)
    {
        var v4 = await Dns.GetHostAddressesAsync(hostName, AddressFamily.InterNetwork, CancellationToken.None);
        var v6 = await Dns.GetHostAddressesAsync(hostName, AddressFamily.InterNetworkV6, CancellationToken.None);
        var entry = await Dns.GetHostEntryAsync(hostName, AddressFamily.InterNetwork, CancellationToken.None);

        using var handler = new HttpClientHandler();
        using var client = new HttpClient(handler);
        var body = await client.GetStringAsync(new Uri($"http://{hostName}:{port}/ping"));
        return (body, v4, v6, entry.HostName);
    }

    public sealed class PassthroughTimeProvider : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => base.GetUtcNow();
    }

    public static Task CancelCtsAsync(CancellationTokenSource cts)
        => cts.CancelAsync();

    public static Task WaitSemaphoreAsync(SemaphoreSlim sem)
        => sem.WaitAsync();

    public static Task WaitSemaphoreWithTokenAsync(SemaphoreSlim sem, CancellationToken ct)
        => sem.WaitAsync(ct);

    public static Task<bool> WaitSemaphoreWithTimeoutAsync(SemaphoreSlim sem, TimeSpan timeout, CancellationToken ct)
        => sem.WaitAsync(timeout, ct);

    public static Task<bool> WaitSemaphoreWithMsTimeoutAsync(SemaphoreSlim sem, int millisecondsTimeout)
        => sem.WaitAsync(millisecondsTimeout);

    public static int ReleaseSemaphore(SemaphoreSlim sem)
        => sem.Release();

    public static int ReleaseSemaphoreCount(SemaphoreSlim sem, int releaseCount)
        => sem.Release(releaseCount);

    public static async Task<(bool HasSyncCtxAfterTask, bool HasSyncCtxAfterGenericTask, bool HasSyncCtxAfterValueTask, bool HasSyncCtxAfterGenericValueTask, string Result)>
        RunConfigureAwaitFalseChainAsync()
    {
        await Task.Delay(TimeSpan.FromMilliseconds(5)).ConfigureAwait(false);
        var s1 = SynchronizationContext.Current is not null;

        var num = await GetNumberAsync().ConfigureAwait(false);
        var s2 = SynchronizationContext.Current is not null;

        await DelayValueTaskAsync().ConfigureAwait(false);
        var s3 = SynchronizationContext.Current is not null;

        var text = await GetTextValueTaskAsync(num).ConfigureAwait(false);
        var s4 = SynchronizationContext.Current is not null;

        return (s1, s2, s3, s4, text);
    }

    private static async Task<int> GetNumberAsync()
    {
        await Task.Delay(TimeSpan.FromMilliseconds(5)).ConfigureAwait(ConfigureAwaitOptions.None);
        return 42;
    }

    private static async ValueTask DelayValueTaskAsync()
    {
        await Task.Delay(TimeSpan.FromMilliseconds(5)).ConfigureAwait(false);
    }

    private static async ValueTask<string> GetTextValueTaskAsync(int value)
    {
        await Task.Delay(TimeSpan.FromMilliseconds(5)).ConfigureAwait(false);
        return $"v={value}";
    }
}
