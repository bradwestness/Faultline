using System.Diagnostics;

namespace Faultline.TestSubject;

/// <summary>
/// Completely ordinary C# code with ZERO dependency on Faultline.
/// Uses standard BCL APIs: DateTime.UtcNow, Task.Delay, Task.Run, Random.Shared, new Random(), Guid.NewGuid().
/// </summary>
public static class UnmodifiedWorker
{
    public sealed record Snapshot(
        DateTime UtcNow,
        DateTimeOffset OffsetNow,
        long Timestamp,
        int SharedRandomValue,
        int NewRandomValue,
        Guid IdV4,
        Guid IdV7);

    public static async Task<Snapshot> SleepAndSampleAsync(TimeSpan sleepDuration)
    {
        await Task.Delay(sleepDuration);

        var localRng = new Random();
        return new Snapshot(
            DateTime.UtcNow,
            DateTimeOffset.UtcNow,
            Stopwatch.GetTimestamp(),
            Random.Shared.Next(1, 1_000_000),
            localRng.Next(1, 1_000_000),
            Guid.NewGuid(),
            Guid.CreateVersion7());
    }

    public static async Task<List<string>> RunConcurrentWorkersAsync(int workerCount, int stepsPerWorker)
    {
        var log = new List<string>();
        var tasks = new List<Task>(workerCount);

        for (var w = 0; w < workerCount; w++)
        {
            var workerId = w;
            tasks.Add(Task.Run(async () =>
            {
                for (var s = 0; s < stepsPerWorker; s++)
                {
                    var delayMs = Random.Shared.Next(5, 50);
                    await Task.Delay(delayMs);
                    var value = await Task.Run(() => Random.Shared.Next(1000));
                    log.Add($"{DateTime.UtcNow:O}|W{workerId}:S{s}={value}|{Guid.NewGuid()}");
                }
            }));
        }

        await Task.WhenAll(tasks);
        return log;
    }

    public static async Task<List<string>> RaceTwoBackgroundTasksAsync()
    {
        var order = new List<string>();

        var t1 = Task.Run(async () =>
        {
            for (var i = 0; i < 4; i++)
            {
                await Task.Delay(0);
                order.Add($"A{i}");
            }
        });

        var t2 = Task.Run(async () =>
        {
            for (var i = 0; i < 4; i++)
            {
                await Task.Delay(0);
                order.Add($"B{i}");
            }
        });

        await Task.WhenAll(t1, t2);
        return order;
    }

    public static async Task<(List<int> Order, int PeakConcurrency)> ProcessBatchWithParallelForEachAsync(
        IEnumerable<int> items,
        int maxDegreeOfParallelism,
        CancellationToken cancellationToken = default)
    {
        var order = new List<int>();
        var inFlight = 0;
        var peak = 0;

        var options = new ParallelOptions
        {
            MaxDegreeOfParallelism = maxDegreeOfParallelism,
            CancellationToken = cancellationToken,
        };

        await Parallel.ForEachAsync(items, options, async (item, ct) =>
        {
            var current = ++inFlight;
            if (current > peak)
            {
                peak = current;
            }

            try
            {
                await Task.Delay(TimeSpan.FromMilliseconds(5 + Random.Shared.Next(20)), ct);
                order.Add(item);
            }
            finally
            {
                inFlight--;
            }
        });

        return (order, peak);
    }

    public static async Task<List<int>> ProcessAsyncStreamWithParallelForEachAsync(
        int count,
        int maxDegreeOfParallelism,
        CancellationToken cancellationToken = default)
    {
        var order = new List<int>();
        var options = new ParallelOptions
        {
            MaxDegreeOfParallelism = maxDegreeOfParallelism,
            CancellationToken = cancellationToken,
        };

        await Parallel.ForEachAsync(GenerateAsync(count, cancellationToken), options, async (item, ct) =>
        {
            await Task.Delay(TimeSpan.FromMilliseconds(5 + Random.Shared.Next(15)), ct);
            order.Add(item);
        });

        return order;
    }

    private static async IAsyncEnumerable<int> GenerateAsync(
        int count,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        for (var i = 0; i < count; i++)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(2), cancellationToken);
            yield return i;
        }
    }
}
