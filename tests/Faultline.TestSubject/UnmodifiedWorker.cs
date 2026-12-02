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
}
