using System.Runtime.CompilerServices;

namespace Faultline.Interception;

/// <summary>
/// Interception targets for <see cref="Timer"/>.
/// Schedules timer callbacks deterministically on <see cref="SimEngine"/> when running inside a
/// Faultline simulation without activating real OS timer threads.
/// </summary>
public static class SimTimerHooks
{
    private sealed class SimTimerState(SimEngine engine, SimHost? host, TimerCallback callback, object? state)
    {
        private int _generation;
        private bool _disposed;
        private SimEventHandle? _pendingHandle;

        public bool Change(long dueTimeMs, long periodMs)
        {
            if (_disposed)
            {
                return false;
            }

            engine.CancelScheduledEvent(_pendingHandle);
            _pendingHandle = null;

            var gen = ++_generation;
            if (dueTimeMs == Timeout.Infinite)
            {
                return true;
            }

            if (dueTimeMs < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(dueTimeMs), "dueTime must be non-negative or Timeout.Infinite.");
            }

            ScheduleNext(gen, TimeSpan.FromMilliseconds(dueTimeMs), periodMs);
            return true;
        }

        public void Dispose()
        {
            _disposed = true;
            _generation++;
            engine.CancelScheduledEvent(_pendingHandle);
            _pendingHandle = null;
        }

        private void ScheduleNext(int gen, TimeSpan delay, long periodMs)
        {
            _pendingHandle = engine.ScheduleTimer(delay, host, () =>
            {
                if (_disposed || _generation != gen)
                {
                    return;
                }

                if (host is not null && (!host.IsRunning || host.ShutdownToken.IsCancellationRequested))
                {
                    return;
                }

                if (periodMs >= 0)
                {
                    ScheduleNext(gen, TimeSpan.FromMilliseconds(periodMs), periodMs);
                }

                callback(state);
            });
        }
    }

    private static readonly ConditionalWeakTable<Timer, SimTimerState> Timers = [];

    public static Timer CreateTimer(TimerCallback callback)
        => CreateTimer(callback, state: null, Timeout.Infinite, Timeout.Infinite);

    public static Timer CreateTimer(TimerCallback callback, object? state, int dueTime, int period)
        => CreateTimerCore(callback, state, dueTime, period);

    public static Timer CreateTimer(TimerCallback callback, object? state, long dueTime, long period)
        => CreateTimerCore(callback, state, dueTime, period);

    public static Timer CreateTimer(TimerCallback callback, object? state, uint dueTime, uint period)
        => CreateTimerCore(
            callback,
            state,
            dueTime == uint.MaxValue ? Timeout.Infinite : dueTime,
            period == uint.MaxValue ? Timeout.Infinite : period);

    public static Timer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        => CreateTimerCore(callback, state, ToMilliseconds(dueTime), ToMilliseconds(period));

    public static bool Change(Timer timer, int dueTime, int period)
        => ChangeCore(timer, dueTime, period, () => timer.Change(dueTime, period));

    public static bool Change(Timer timer, long dueTime, long period)
        => ChangeCore(timer, dueTime, period, () => timer.Change(dueTime, period));

    public static bool Change(Timer timer, uint dueTime, uint period)
        => ChangeCore(
            timer,
            dueTime == uint.MaxValue ? Timeout.Infinite : dueTime,
            period == uint.MaxValue ? Timeout.Infinite : period,
            () => timer.Change(dueTime, period));

    public static bool Change(Timer timer, TimeSpan dueTime, TimeSpan period)
        => ChangeCore(timer, ToMilliseconds(dueTime), ToMilliseconds(period), () => timer.Change(dueTime, period));

    public static void Dispose(Timer timer)
    {
        ArgumentNullException.ThrowIfNull(timer);
        if (Timers.TryGetValue(timer, out var state))
        {
            state.Dispose();
        }

        timer.Dispose();
    }

    public static bool Dispose(Timer timer, WaitHandle notifyObject)
    {
        ArgumentNullException.ThrowIfNull(timer);
        ArgumentNullException.ThrowIfNull(notifyObject);
        if (Timers.TryGetValue(timer, out var state))
        {
            state.Dispose();
        }

        return timer.Dispose(notifyObject);
    }

    public static ValueTask DisposeAsync(Timer timer)
    {
        ArgumentNullException.ThrowIfNull(timer);
        if (Timers.TryGetValue(timer, out var state))
        {
            state.Dispose();
        }

        return timer.DisposeAsync();
    }

    private static Timer CreateTimerCore(TimerCallback callback, object? state, long dueTimeMs, long periodMs)
    {
        ArgumentNullException.ThrowIfNull(callback);

        if (SimContext.CurrentEngine is not { } engine)
        {
            return new Timer(callback, state, dueTimeMs, periodMs);
        }

        var dormant = new Timer(static _ => { }, null, Timeout.Infinite, Timeout.Infinite);
        var simState = new SimTimerState(engine, SimContext.CurrentHost, callback, state);
        Timers.Add(dormant, simState);
        simState.Change(dueTimeMs, periodMs);
        return dormant;
    }

    private static bool ChangeCore(Timer timer, long dueTimeMs, long periodMs, Func<bool> fallback)
    {
        ArgumentNullException.ThrowIfNull(timer);
        return Timers.TryGetValue(timer, out var state)
            ? state.Change(dueTimeMs, periodMs)
            : fallback();
    }

    private static long ToMilliseconds(TimeSpan time)
        => time == Timeout.InfiniteTimeSpan
            ? Timeout.Infinite
            : time.Ticks / TimeSpan.TicksPerMillisecond;
}
