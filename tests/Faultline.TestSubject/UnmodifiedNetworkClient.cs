using System.Net;
using System.Security.Cryptography;

namespace Faultline.TestSubject;

/// <summary>
/// Unmodified C# client code with ZERO dependency on Faultline, using standard
/// <see cref="HttpClient"/> and <see cref="CancellationTokenSource.CancelAfter(TimeSpan)"/>.
/// </summary>
public static class UnmodifiedNetworkClient
{
    public static async Task<string> FetchAsync(string url)
    {
        using var client = new HttpClient();
        return await client.GetStringAsync(url);
    }

    public static async Task<bool> WaitUntilCancelledAfterAsync(TimeSpan timeout)
    {
        using var cts = new CancellationTokenSource();
        cts.CancelAfter(timeout);

        try
        {
            await Task.Delay(TimeSpan.FromHours(1), cts.Token);
            return false;
        }
        catch (OperationCanceledException)
        {
            return true;
        }
    }

    public static async Task<bool> WaitUntilCtorCancelledAsync(TimeSpan timeout)
    {
        using var cts = new CancellationTokenSource(timeout);
        try
        {
            await Task.Delay(TimeSpan.FromHours(1), cts.Token);
            return false;
        }
        catch (OperationCanceledException)
        {
            return true;
        }
    }

    public static async Task<List<DateTime>> TickPeriodicTimerAsync(TimeSpan period, int tickCount)
    {
        var timestamps = new List<DateTime>(tickCount);
        using var timer = new PeriodicTimer(period);
        for (var i = 0; i < tickCount; i++)
        {
            if (await timer.WaitForNextTickAsync())
            {
                timestamps.Add(DateTime.UtcNow);
            }
        }

        return timestamps;
    }

    public static (byte[] Filled, byte[] Generated, DateTime Today, int TickCount) SampleCryptoAndClock()
    {
        var filled = new byte[16];
        RandomNumberGenerator.Fill(filled);
        var generated = RandomNumberGenerator.GetBytes(16);
        return (filled, generated, DateTime.Today, Environment.TickCount);
    }

    public static async Task<(IPAddress[] Addresses, string EntryHost, int Computed)> ResolveDnsAndStartNewAsync(string hostName)
    {
        var addresses = await Dns.GetHostAddressesAsync(hostName);
        var entry = await Dns.GetHostEntryAsync(hostName);

        var sideEffect = 0;
        await Task.Factory.StartNew(() => sideEffect = 21);
        var computed = await Task.Factory.StartNew(() => sideEffect * 2);

        return (addresses, entry.HostName, computed);
    }

    public static async Task<int> YieldAfterClearingSyncContextAsync()
    {
        SynchronizationContext.SetSynchronizationContext(null);
        await Task.Yield();
        return Environment.CurrentManagedThreadId;
    }

    public static async Task<(int StateContinuation, int FactoryResult, int AsyncEnumSum, long Frequency, int RngInt, string Hex, string HostName, string SyncFileText)> ExerciseTier1AndTier2Async()
    {
        var stateContinuation = await Task.FromResult(10)
            .ContinueWith(static (t, s) => t.Result + (int)s!, 32, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);

        var typedFactory = new TaskFactory<int>();
        var factoryResult = await typedFactory.StartNew(static s => (int)s! * 2, 21);

        var sum = 0;
        await foreach (var item in GenerateNumbersAsync().WithCancellation(CancellationToken.None).ConfigureAwait(false))
        {
            sum += item;
        }

        var cachedProvider = TimeProvider.System;
        var frequency = cachedProvider.TimestampFrequency;
        var rngInt = RandomNumberGenerator.GetInt32(10, 1000);
        var hex = RandomNumberGenerator.GetHexString(8, lowercase: true);
        var hostName = Dns.GetHostName();

        Directory.CreateDirectory("tier2-dir");
        File.WriteAllText("tier2-dir/data.txt", "hello-tier2");
        var syncText = File.ReadAllText("tier2-dir/data.txt");

        return (stateContinuation, factoryResult, sum, frequency, rngInt, hex, hostName, syncText);
    }

    private static async IAsyncEnumerable<int> GenerateNumbersAsync()
    {
        await Task.Delay(TimeSpan.FromMilliseconds(5)).ConfigureAwait(false);
        yield return 1;
        await Task.Delay(TimeSpan.FromMilliseconds(5)).ConfigureAwait(false);
        yield return 2;
    }
}
