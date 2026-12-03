using System.Diagnostics;
using System.Runtime.CompilerServices;

namespace Faultline.Interception;

/// <summary>
/// Interception targets for <see cref="Stopwatch"/> instances (<see cref="Stopwatch.StartNew"/>,
/// <c>new Stopwatch()</c>, <see cref="Stopwatch.Start"/>, <see cref="Stopwatch.Stop"/>,
/// <see cref="Stopwatch.Reset"/>, <see cref="Stopwatch.Restart"/>, and elapsed properties).
/// Uses <see cref="SimTimeHooks.GetTimestamp()"/> inside a Faultline simulation and transparently
/// passes through to the real <see cref="Stopwatch"/> outside.
/// </summary>
public static class SimStopwatchHooks
{
    private sealed class SimStopwatchState
    {
        private long _accumulatedTicks;
        private long _startTimestamp;
        private bool _isRunning;

        public bool IsRunning => _isRunning;

        public void Start()
        {
            if (!_isRunning)
            {
                _startTimestamp = SimTimeHooks.GetTimestamp();
                _isRunning = true;
            }
        }

        public void Stop()
        {
            if (_isRunning)
            {
                _accumulatedTicks += Math.Max(0L, SimTimeHooks.GetTimestamp() - _startTimestamp);
                _isRunning = false;
            }
        }

        public void Reset()
        {
            _accumulatedTicks = 0;
            _startTimestamp = 0;
            _isRunning = false;
        }

        public void Restart()
        {
            _accumulatedTicks = 0;
            _startTimestamp = SimTimeHooks.GetTimestamp();
            _isRunning = true;
        }

        public long GetElapsedTicks()
            => _isRunning
                ? _accumulatedTicks + Math.Max(0L, SimTimeHooks.GetTimestamp() - _startTimestamp)
                : _accumulatedTicks;

        public TimeSpan GetElapsed() => TimeSpan.FromTicks(GetElapsedTicks());

        public long GetElapsedMilliseconds() => GetElapsedTicks() / TimeSpan.TicksPerMillisecond;
    }

    private static readonly ConditionalWeakTable<Stopwatch, SimStopwatchState> States = [];

    public static Stopwatch CreateStopwatch()
    {
        var sw = new Stopwatch();
        if (SimContext.IsSimulating)
        {
            States.Add(sw, new SimStopwatchState());
        }

        return sw;
    }

    public static Stopwatch StartNewStopwatch()
    {
        if (!SimContext.IsSimulating)
        {
            return Stopwatch.StartNew();
        }

        var sw = new Stopwatch();
        var state = new SimStopwatchState();
        state.Start();
        States.Add(sw, state);
        return sw;
    }

    public static void Start(Stopwatch stopwatch)
    {
        ArgumentNullException.ThrowIfNull(stopwatch);
        if (States.TryGetValue(stopwatch, out var state))
        {
            state.Start();
            return;
        }

        if (SimContext.IsSimulating)
        {
            States.GetOrCreateValue(stopwatch).Start();
            return;
        }

        stopwatch.Start();
    }

    public static void Stop(Stopwatch stopwatch)
    {
        ArgumentNullException.ThrowIfNull(stopwatch);
        if (States.TryGetValue(stopwatch, out var state))
        {
            state.Stop();
            return;
        }

        stopwatch.Stop();
    }

    public static void Reset(Stopwatch stopwatch)
    {
        ArgumentNullException.ThrowIfNull(stopwatch);
        if (States.TryGetValue(stopwatch, out var state))
        {
            state.Reset();
            return;
        }

        stopwatch.Reset();
    }

    public static void Restart(Stopwatch stopwatch)
    {
        ArgumentNullException.ThrowIfNull(stopwatch);
        if (States.TryGetValue(stopwatch, out var state))
        {
            state.Restart();
            return;
        }

        if (SimContext.IsSimulating)
        {
            States.GetOrCreateValue(stopwatch).Restart();
            return;
        }

        stopwatch.Restart();
    }

    public static TimeSpan GetElapsed(Stopwatch stopwatch)
    {
        ArgumentNullException.ThrowIfNull(stopwatch);
        return States.TryGetValue(stopwatch, out var state)
            ? state.GetElapsed()
            : stopwatch.Elapsed;
    }

    public static long GetElapsedTicks(Stopwatch stopwatch)
    {
        ArgumentNullException.ThrowIfNull(stopwatch);
        return States.TryGetValue(stopwatch, out var state)
            ? state.GetElapsedTicks()
            : stopwatch.ElapsedTicks;
    }

    public static long GetElapsedMilliseconds(Stopwatch stopwatch)
    {
        ArgumentNullException.ThrowIfNull(stopwatch);
        return States.TryGetValue(stopwatch, out var state)
            ? state.GetElapsedMilliseconds()
            : stopwatch.ElapsedMilliseconds;
    }

    public static bool GetIsRunning(Stopwatch stopwatch)
    {
        ArgumentNullException.ThrowIfNull(stopwatch);
        return States.TryGetValue(stopwatch, out var state)
            ? state.IsRunning
            : stopwatch.IsRunning;
    }
}
