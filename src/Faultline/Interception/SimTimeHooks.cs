using System.Diagnostics;
using System.Runtime.CompilerServices;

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

    public static TimeSpan GetElapsedTime(long startingTimestamp)
    {
        if (SimContext.CurrentHost is { } host)
        {
            return host.Clock.GetElapsedTime(startingTimestamp);
        }

        if (SimContext.CurrentEngine is { } engine)
        {
            return engine.Clock.GetElapsedTime(startingTimestamp);
        }

        return Stopwatch.GetElapsedTime(startingTimestamp);
    }

    public static TimeSpan GetElapsedTime(long startingTimestamp, long endingTimestamp)
    {
        if (SimContext.CurrentHost is { } host)
        {
            return host.Clock.GetElapsedTime(startingTimestamp, endingTimestamp);
        }

        if (SimContext.CurrentEngine is { } engine)
        {
            return engine.Clock.GetElapsedTime(startingTimestamp, endingTimestamp);
        }

        return Stopwatch.GetElapsedTime(startingTimestamp, endingTimestamp);
    }

#pragma warning disable FE0415 // Intentional millisecond truncation matching Environment.TickCount64/TickCount
    public static long GetTickCount64()
        => SimContext.CurrentEngine is { } engine
            ? (long)engine.Elapsed.TotalMilliseconds
            : Environment.TickCount64;

    public static int GetTickCount() => unchecked((int)GetTickCount64());
#pragma warning restore FE0415

    private sealed class CancelTimerHolder
    {
        public SimEngine? Engine { get; set; }

        public SimEventHandle? Handle { get; set; }
    }

    private static readonly ConditionalWeakTable<CancellationTokenSource, CancelTimerHolder> CancelTimers = [];

    public static TimeProvider GetSystemTimeProvider()
        => (TimeProvider?)SimContext.CurrentHost?.Clock
        ?? (TimeProvider?)SimContext.CurrentEngine?.Clock
        ?? TimeProvider.System;

    public static DateTimeOffset GetUtcNow(TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(timeProvider);
        return ResolveTimeProvider(timeProvider).GetUtcNow();
    }

    public static DateTimeOffset GetLocalNow(TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(timeProvider);
        return ResolveTimeProvider(timeProvider).GetLocalNow();
    }

    public static long GetTimestamp(TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(timeProvider);
        return ResolveTimeProvider(timeProvider).GetTimestamp();
    }

    public static long GetTimestampFrequency(TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(timeProvider);
        return ResolveTimeProvider(timeProvider).TimestampFrequency;
    }

    public static TimeSpan GetElapsedTime(TimeProvider timeProvider, long startingTimestamp)
    {
        ArgumentNullException.ThrowIfNull(timeProvider);
        return ResolveTimeProvider(timeProvider).GetElapsedTime(startingTimestamp);
    }

    public static TimeSpan GetElapsedTime(TimeProvider timeProvider, long startingTimestamp, long endingTimestamp)
    {
        ArgumentNullException.ThrowIfNull(timeProvider);
        return ResolveTimeProvider(timeProvider).GetElapsedTime(startingTimestamp, endingTimestamp);
    }

    public static ITimer CreateTimer(TimeProvider timeProvider, TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        ArgumentNullException.ThrowIfNull(timeProvider);
        return ResolveTimeProvider(timeProvider).CreateTimer(callback, state, dueTime, period);
    }

    public static PeriodicTimer CreatePeriodicTimer(TimeSpan period)
        => new(period, GetSystemTimeProvider());

    public static PeriodicTimer CreatePeriodicTimer(TimeSpan period, TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(timeProvider);
        return new PeriodicTimer(period, ResolveTimeProvider(timeProvider));
    }

    public static CancellationTokenSource CreateCancellationTokenSource(int millisecondsDelay)
        => CreateCancellationTokenSource(TimeSpan.FromMilliseconds(millisecondsDelay));

    public static CancellationTokenSource CreateCancellationTokenSource(TimeSpan delay)
    {
        if (!SimContext.IsSimulating)
        {
            return new CancellationTokenSource(delay);
        }

        ValidateCtsDelay(delay, nameof(delay));

        var cts = new CancellationTokenSource();
        if (delay != Timeout.InfiniteTimeSpan)
        {
            CancelAfter(cts, delay);
        }

        return cts;
    }

    public static CancellationTokenSource CreateCancellationTokenSource(TimeSpan delay, TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(timeProvider);

        if (SimContext.IsSimulating
            && (ReferenceEquals(timeProvider, TimeProvider.System) || timeProvider is SimClock))
        {
            return CreateCancellationTokenSource(delay);
        }

        return new CancellationTokenSource(delay, timeProvider);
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

    public static Task Delay(TimeSpan delay, TimeProvider timeProvider)
        => Delay(delay, timeProvider, CancellationToken.None);

    public static Task Delay(TimeSpan delay, TimeProvider timeProvider, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(timeProvider);

        if (SimContext.CurrentEngine is { } engine
            && (ReferenceEquals(timeProvider, TimeProvider.System) || timeProvider is SimClock))
        {
            return engine.DelayAsync(delay, SimContext.CurrentHost, cancellationToken);
        }

        return Task.Delay(delay, timeProvider, cancellationToken);
    }

    public static void CancelAfter(CancellationTokenSource cts, int millisecondsDelay)
        => CancelAfter(cts, TimeSpan.FromMilliseconds(millisecondsDelay));

    public static void CancelAfter(CancellationTokenSource cts, TimeSpan delay)
    {
        ArgumentNullException.ThrowIfNull(cts);

        if (SimContext.CurrentEngine is { } engine)
        {
            _ = cts.Token;

            if (CancelTimers.TryGetValue(cts, out var existing))
            {
                existing.Engine?.CancelScheduledEvent(existing.Handle);
                existing.Handle = null;
            }

            ValidateCtsDelay(delay, nameof(delay));
            if (delay == Timeout.InfiniteTimeSpan)
            {
                return;
            }
            if (cts.IsCancellationRequested)
            {
                return;
            }

            var host = SimContext.CurrentHost;
            var holder = existing ?? CancelTimers.GetOrCreateValue(cts);
            holder.Engine = engine;
            holder.Handle = engine.ScheduleTimer(delay, host, () =>
            {
                holder.Handle = null;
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

    private const double MaxSupportedCtsTimeoutMilliseconds = 4_294_967_294d; // 0xfffffffe (uint.MaxValue - 1)

    private static void ValidateCtsDelay(TimeSpan delay, string paramName)
    {
        if (delay == Timeout.InfiniteTimeSpan)
        {
            return;
        }

        if (delay < TimeSpan.Zero || delay.TotalMilliseconds > MaxSupportedCtsTimeoutMilliseconds)
        {
            throw new ArgumentOutOfRangeException(
                paramName,
                delay,
                "CancellationTokenSource timeout must be Timeout.InfiniteTimeSpan or between 0 and 4294967294 milliseconds.");
        }
    }

    public static Task CancelAsync(CancellationTokenSource cts)
    {
        ArgumentNullException.ThrowIfNull(cts);

        if (!SimContext.IsSimulating)
        {
            return cts.CancelAsync();
        }

        if (CancelTimers.TryGetValue(cts, out var existing))
        {
            existing.Engine?.CancelScheduledEvent(existing.Handle);
            existing.Handle = null;
        }

        try
        {
            SimEngine.CompleteDeterministically(cts.Cancel);
            return Task.CompletedTask;
        }
        catch (Exception ex)
        {
            return Task.FromException(ex);
        }
    }

    public static Task WaitAsync(Task task, CancellationToken cancellationToken)
        => SimTaskWaiter.WaitAsync(task, Timeout.InfiniteTimeSpan, timeProvider: null, cancellationToken);

    public static Task WaitAsync(Task task, TimeSpan timeout)
        => SimTaskWaiter.WaitAsync(task, timeout, timeProvider: null, CancellationToken.None);

    public static Task WaitAsync(Task task, TimeSpan timeout, CancellationToken cancellationToken)
        => SimTaskWaiter.WaitAsync(task, timeout, timeProvider: null, cancellationToken);

    public static Task WaitAsync(Task task, TimeSpan timeout, TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(timeProvider);
        return SimTaskWaiter.WaitAsync(task, timeout, timeProvider, CancellationToken.None);
    }

    public static Task WaitAsync(Task task, TimeSpan timeout, TimeProvider timeProvider, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(timeProvider);
        return SimTaskWaiter.WaitAsync(task, timeout, timeProvider, cancellationToken);
    }

    public static Task<TResult> WaitAsync<TResult>(Task<TResult> task, CancellationToken cancellationToken)
        => SimTaskWaiter.WaitAsync(task, Timeout.InfiniteTimeSpan, timeProvider: null, cancellationToken);

    public static Task<TResult> WaitAsync<TResult>(Task<TResult> task, TimeSpan timeout)
        => SimTaskWaiter.WaitAsync(task, timeout, timeProvider: null, CancellationToken.None);

    public static Task<TResult> WaitAsync<TResult>(Task<TResult> task, TimeSpan timeout, CancellationToken cancellationToken)
        => SimTaskWaiter.WaitAsync(task, timeout, timeProvider: null, cancellationToken);

    public static Task<TResult> WaitAsync<TResult>(Task<TResult> task, TimeSpan timeout, TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(timeProvider);
        return SimTaskWaiter.WaitAsync(task, timeout, timeProvider, CancellationToken.None);
    }

    public static Task<TResult> WaitAsync<TResult>(Task<TResult> task, TimeSpan timeout, TimeProvider timeProvider, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(timeProvider);
        return SimTaskWaiter.WaitAsync(task, timeout, timeProvider, cancellationToken);
    }

    public static Task WaitAsync(SemaphoreSlim semaphore)
        => SimSemaphoreCoordinator.WaitVoidAsync(semaphore, CancellationToken.None);

    public static Task WaitAsync(SemaphoreSlim semaphore, CancellationToken cancellationToken)
        => SimSemaphoreCoordinator.WaitVoidAsync(semaphore, cancellationToken);

    public static Task<bool> WaitAsync(SemaphoreSlim semaphore, int millisecondsTimeout)
        => SimSemaphoreCoordinator.WaitBoolAsync(semaphore, millisecondsTimeout, CancellationToken.None);

    public static Task<bool> WaitAsync(SemaphoreSlim semaphore, TimeSpan timeout)
        => SimSemaphoreCoordinator.WaitBoolAsync(semaphore, timeout, CancellationToken.None);

    public static Task<bool> WaitAsync(SemaphoreSlim semaphore, int millisecondsTimeout, CancellationToken cancellationToken)
        => SimSemaphoreCoordinator.WaitBoolAsync(semaphore, millisecondsTimeout, cancellationToken);

    public static Task<bool> WaitAsync(SemaphoreSlim semaphore, TimeSpan timeout, CancellationToken cancellationToken)
        => SimSemaphoreCoordinator.WaitBoolAsync(semaphore, timeout, cancellationToken);

    public static int Release(SemaphoreSlim semaphore)
        => SimSemaphoreCoordinator.Release(semaphore, releaseCount: 1);

    public static int Release(SemaphoreSlim semaphore, int releaseCount)
        => SimSemaphoreCoordinator.Release(semaphore, releaseCount);

    private static TimeProvider ResolveTimeProvider(TimeProvider timeProvider)
        => SimContext.IsSimulating && ReferenceEquals(timeProvider, TimeProvider.System)
            ? GetSystemTimeProvider()
            : timeProvider;
}
