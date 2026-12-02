using System.Diagnostics;

namespace Faultline.Interception;

/// <summary>
/// Interception targets for BCL time and timer APIs.
/// When running outside a Faultline simulation, calls transparently pass through to the real BCL.
/// </summary>
public static class SimTimeHooks
{
    public static DateTime GetUtcNow()
        => SimContext.CurrentHost?.Clock.UtcNow
        ?? SimContext.CurrentEngine?.Clock.UtcNow
        ?? DateTime.UtcNow;

    public static DateTime GetNow() => GetUtcNow();

    public static DateTimeOffset GetDateTimeOffsetUtcNow()
        => SimContext.CurrentHost?.Clock.GetUtcNow()
        ?? SimContext.CurrentEngine?.Clock.GetUtcNow()
        ?? DateTimeOffset.UtcNow;

    public static DateTimeOffset GetDateTimeOffsetNow() => GetDateTimeOffsetUtcNow();

    public static long GetTimestamp()
        => SimContext.CurrentHost?.Clock.GetTimestamp()
        ?? SimContext.CurrentEngine?.Clock.GetTimestamp()
        ?? Stopwatch.GetTimestamp();

    public static long GetTickCount64()
        => SimContext.CurrentEngine is { } engine
            ? (long)engine.Elapsed.TotalMilliseconds
            : Environment.TickCount64;

    public static TimeProvider GetSystemTimeProvider()
        => (TimeProvider?)SimContext.CurrentHost?.Clock
        ?? (TimeProvider?)SimContext.CurrentEngine?.Clock
        ?? TimeProvider.System;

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
}
