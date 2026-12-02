using System.Diagnostics;

namespace Faultline.Interception;

/// <summary>
/// Interception targets for BCL time and timer APIs.
/// When running outside a Faultline simulation, calls transparently pass through to the real BCL.
/// </summary>
public static class SimTimeHooks
{
#pragma warning disable FE0445 // Intentional BCL pass-through outside simulation
    public static DateTime GetUtcNow()
        => SimContext.CurrentHost?.Clock.UtcNow
        ?? SimContext.CurrentEngine?.Clock.UtcNow
        ?? DateTime.UtcNow;

    public static DateTime GetNow() => GetUtcNow();

    public static DateTime GetToday() => GetUtcNow().Date;

    public static DateTimeOffset GetDateTimeOffsetUtcNow()
        => SimContext.CurrentHost?.Clock.GetUtcNow()
        ?? SimContext.CurrentEngine?.Clock.GetUtcNow()
        ?? DateTimeOffset.UtcNow;
#pragma warning restore FE0445

    public static DateTimeOffset GetDateTimeOffsetNow() => GetDateTimeOffsetUtcNow();

    public static long GetTimestamp()
        => SimContext.CurrentHost?.Clock.GetTimestamp()
        ?? SimContext.CurrentEngine?.Clock.GetTimestamp()
        ?? Stopwatch.GetTimestamp();

#pragma warning disable FE0415 // Intentional millisecond truncation matching Environment.TickCount64/TickCount
    public static long GetTickCount64()
        => SimContext.CurrentEngine is { } engine
            ? (long)engine.Elapsed.TotalMilliseconds
            : Environment.TickCount64;

    public static int GetTickCount() => unchecked((int)GetTickCount64());
#pragma warning restore FE0415

    public static TimeProvider GetSystemTimeProvider()
        => (TimeProvider?)SimContext.CurrentHost?.Clock
        ?? (TimeProvider?)SimContext.CurrentEngine?.Clock
        ?? TimeProvider.System;

    public static PeriodicTimer CreatePeriodicTimer(TimeSpan period)
        => new(period, GetSystemTimeProvider());

    public static CancellationTokenSource CreateCancellationTokenSource(int millisecondsDelay)
        => CreateCancellationTokenSource(TimeSpan.FromMilliseconds(millisecondsDelay));

    public static CancellationTokenSource CreateCancellationTokenSource(TimeSpan delay)
    {
        if (!SimContext.IsSimulating)
        {
            return new CancellationTokenSource(delay);
        }

        var cts = new CancellationTokenSource();
        CancelAfter(cts, delay);
        return cts;
    }

    public static Task Delay(int millisecondsDelay)
        => Delay(TimeSpan.FromMilliseconds(millisecondsDelay), CancellationToken.None);

    public static Task Delay(int millisecondsDelay, CancellationToken cancellationToken)
        => Delay(TimeSpan.FromMilliseconds(millisecondsDelay), cancellationToken);

    public static Task Delay(TimeSpan delay)
        => Delay(delay, CancellationToken.None);

    public static Task Delay(TimeSpan delay, CancellationToken cancellationToken)
    {
        if (SimContext.CurrentEngine is { } engine)
        {
            return engine.DelayAsync(delay, SimContext.CurrentHost, cancellationToken);
        }

        return Task.Delay(delay, cancellationToken);
    }

    public static void CancelAfter(CancellationTokenSource cts, int millisecondsDelay)
        => CancelAfter(cts, TimeSpan.FromMilliseconds(millisecondsDelay));

    public static void CancelAfter(CancellationTokenSource cts, TimeSpan delay)
    {
        ArgumentNullException.ThrowIfNull(cts);

        if (SimContext.CurrentEngine is { } engine)
        {
            var host = SimContext.CurrentHost;
            engine.ScheduleTimer(delay, host, () =>
            {
                try
                {
                    if (!cts.IsCancellationRequested)
                    {
                        SimEngine.CompleteDeterministically(cts.Cancel);
                    }
                }
                catch (ObjectDisposedException)
                {
                    engine.RecordTrace(host?.Name, "timer", "CancelAfter skipped (CTS disposed)");
                }
            });
            return;
        }

        cts.CancelAfter(delay);
    }
}
