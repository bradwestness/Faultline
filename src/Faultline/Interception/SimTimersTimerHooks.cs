using System.Runtime.CompilerServices;
using System.Timers;

namespace Faultline.Interception;

/// <summary>
/// Interception targets for <see cref="System.Timers.Timer"/>.
/// Schedules <see cref="System.Timers.Timer.Elapsed"/> callbacks deterministically on
/// <see cref="SimEngine"/> when running inside a Faultline simulation without activating OS timer threads.
/// </summary>
public static class SimTimersTimerHooks
{
    private sealed class SimTimersTimerState(SimEngine engine, SimHost? host, System.Timers.Timer owner, double intervalMs)
    {
        private int _generation;
        private bool _disposed;
        private bool _enabled;
        private bool _initializing;
        private bool _delayedEnable;
        private bool _autoReset = true;
        private double _intervalMs = intervalMs;
        private SimEventHandle? _pendingHandle;
        private ElapsedEventHandler? _elapsed;

        public double Interval
        {
            get => _intervalMs;
            set
            {
                if (value <= 0 || Math.Ceiling(value) > int.MaxValue || double.IsNaN(value) || double.IsInfinity(value))
                {
                    throw new ArgumentException("Interval must be positive and less than or equal to Int32.MaxValue.", nameof(value));
                }

                _intervalMs = value;
                if (_enabled && !_disposed)
                {
                    Reschedule();
                }
            }
        }

        public bool AutoReset
        {
            get => _autoReset;
            set
            {
                if (_autoReset == value)
                {
                    return;
                }

                _autoReset = value;
                if (_enabled && !_disposed)
                {
                    Reschedule();
                }
            }
        }

        public bool Enabled
        {
            get => _enabled;
            set
            {
                if (_disposed)
                {
                    ObjectDisposedException.ThrowIf(value, typeof(System.Timers.Timer));
                    _enabled = false;
                    return;
                }

                if (_initializing)
                {
                    _delayedEnable = value;
                    return;
                }

                if (_enabled == value)
                {
                    return;
                }

                _enabled = value;
                if (value)
                {
                    Reschedule();
                }
                else
                {
                    CancelPending();
                }
            }
        }

        public void BeginInit()
        {
            Close();
            _initializing = true;
        }

        public void EndInit()
        {
            _initializing = false;
            Enabled = _delayedEnable;
        }

        public void AddElapsed(ElapsedEventHandler? handler) => _elapsed += handler;

        public void RemoveElapsed(ElapsedEventHandler? handler) => _elapsed -= handler;

        public void Close()
        {
            _enabled = false;
            CancelPending();
        }

        public void Dispose()
        {
            _disposed = true;
            _enabled = false;
            CancelPending();
        }

        private void CancelPending()
        {
            _generation++;
            engine.CancelScheduledEvent(_pendingHandle);
            _pendingHandle = null;
        }

        private void Reschedule()
        {
            engine.CancelScheduledEvent(_pendingHandle);
            _pendingHandle = null;
            var gen = ++_generation;
            ScheduleNext(gen);
        }

        private void ScheduleNext(int gen)
        {
            var delay = TimeSpan.FromMilliseconds(Math.Ceiling(_intervalMs));
            _pendingHandle = engine.ScheduleTimer(delay, host, () =>
            {
                if (_disposed || !_enabled || _generation != gen)
                {
                    return;
                }

                if (host is not null && (!host.IsRunning || host.ShutdownToken.IsCancellationRequested))
                {
                    return;
                }

                if (_autoReset)
                {
                    ScheduleNext(gen);
                }
                else
                {
                    _enabled = false;
                    _pendingHandle = null;
                }

                var handler = _elapsed;
                if (handler is not null)
                {
                    var signalTime = (host?.Clock ?? engine.Clock).UtcNow;
                    try
                    {
                        handler(owner, new ElapsedEventArgs(signalTime));
                    }
                    catch (Exception ex)
                    {
                        engine.RecordTrace(host?.Name, "timer", $"System.Timers.Timer.Elapsed suppressed {ex.GetType().Name}: {ex.Message}");
                    }
                }
            });
        }
    }

    private static readonly ConditionalWeakTable<System.Timers.Timer, SimTimersTimerState> Timers = [];

    public static System.Timers.Timer CreateTimer()
        => CreateTimerCore(100.0);

    public static System.Timers.Timer CreateTimer(double interval)
        => CreateTimerCore(interval);

    public static System.Timers.Timer CreateTimer(TimeSpan interval)
    {
        if (SimContext.CurrentEngine is not { } engine)
        {
            return new System.Timers.Timer(interval);
        }

        var roundedMs = Math.Ceiling(interval.TotalMilliseconds);
        if (roundedMs <= 0 || roundedMs > int.MaxValue)
        {
            throw new ArgumentException("Interval must be positive and less than or equal to Int32.MaxValue milliseconds.", nameof(interval));
        }

        return CreateSimulatedTimer(engine, roundedMs);
    }

    public static double GetInterval(System.Timers.Timer timer)
    {
        ArgumentNullException.ThrowIfNull(timer);
        return Timers.TryGetValue(timer, out var state) ? state.Interval : timer.Interval;
    }

    public static void SetInterval(System.Timers.Timer timer, double value)
    {
        ArgumentNullException.ThrowIfNull(timer);
        if (Timers.TryGetValue(timer, out var state))
        {
            state.Interval = value;
            return;
        }

        timer.Interval = value;
    }

    public static bool GetAutoReset(System.Timers.Timer timer)
    {
        ArgumentNullException.ThrowIfNull(timer);
        return Timers.TryGetValue(timer, out var state) ? state.AutoReset : timer.AutoReset;
    }

    public static void SetAutoReset(System.Timers.Timer timer, bool value)
    {
        ArgumentNullException.ThrowIfNull(timer);
        if (Timers.TryGetValue(timer, out var state))
        {
            state.AutoReset = value;
            return;
        }

        timer.AutoReset = value;
    }

    public static bool GetEnabled(System.Timers.Timer timer)
    {
        ArgumentNullException.ThrowIfNull(timer);
        return Timers.TryGetValue(timer, out var state) ? state.Enabled : timer.Enabled;
    }

    public static void SetEnabled(System.Timers.Timer timer, bool value)
    {
        ArgumentNullException.ThrowIfNull(timer);
        if (Timers.TryGetValue(timer, out var state))
        {
            state.Enabled = value;
            return;
        }

        timer.Enabled = value;
    }

    public static void Start(System.Timers.Timer timer)
    {
        ArgumentNullException.ThrowIfNull(timer);
        if (Timers.TryGetValue(timer, out var state))
        {
            state.Enabled = true;
            return;
        }

        timer.Start();
    }

    public static void Stop(System.Timers.Timer timer)
    {
        ArgumentNullException.ThrowIfNull(timer);
        if (Timers.TryGetValue(timer, out var state))
        {
            state.Enabled = false;
            return;
        }

        timer.Stop();
    }

    public static void Close(System.Timers.Timer timer)
    {
        ArgumentNullException.ThrowIfNull(timer);
        if (Timers.TryGetValue(timer, out var state))
        {
            state.Close();
            return;
        }

        timer.Close();
    }

    public static void BeginInit(System.Timers.Timer timer)
    {
        ArgumentNullException.ThrowIfNull(timer);
        if (Timers.TryGetValue(timer, out var state))
        {
            state.BeginInit();
            return;
        }

        timer.BeginInit();
    }

    public static void EndInit(System.Timers.Timer timer)
    {
        ArgumentNullException.ThrowIfNull(timer);
        if (Timers.TryGetValue(timer, out var state))
        {
            state.EndInit();
            return;
        }

        timer.EndInit();
    }

    public static void AddElapsed(System.Timers.Timer timer, ElapsedEventHandler? handler)
    {
        ArgumentNullException.ThrowIfNull(timer);
        if (Timers.TryGetValue(timer, out var state))
        {
            state.AddElapsed(handler);
            return;
        }

        timer.Elapsed += handler;
    }

    public static void RemoveElapsed(System.Timers.Timer timer, ElapsedEventHandler? handler)
    {
        ArgumentNullException.ThrowIfNull(timer);
        if (Timers.TryGetValue(timer, out var state))
        {
            state.RemoveElapsed(handler);
            return;
        }

        timer.Elapsed -= handler;
    }

    private static System.Timers.Timer CreateTimerCore(double intervalMs)
    {
        if (SimContext.CurrentEngine is not { } engine)
        {
            return new System.Timers.Timer(intervalMs);
        }

        if (intervalMs <= 0 || Math.Ceiling(intervalMs) > int.MaxValue || double.IsNaN(intervalMs) || double.IsInfinity(intervalMs))
        {
            throw new ArgumentException("Interval must be positive and less than or equal to Int32.MaxValue.", nameof(intervalMs));
        }

        return CreateSimulatedTimer(engine, intervalMs);
    }

    private static System.Timers.Timer CreateSimulatedTimer(SimEngine engine, double intervalMs)
    {
        var dormant = new System.Timers.Timer { AutoReset = false, Enabled = false };
        var state = new SimTimersTimerState(engine, SimContext.CurrentHost, dormant, intervalMs);
        dormant.Disposed += (_, _) => state.Dispose();
        Timers.Add(dormant, state);
        return dormant;
    }
}
