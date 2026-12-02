namespace Faultline;

/// <summary>
/// Virtual <see cref="TimeProvider"/> backed by <see cref="SimEngine"/>'s discrete-event clock,
/// with optional per-host clock offset.
/// </summary>
public sealed class SimClock : TimeProvider
{
    private readonly SimEngine _engine;
    private readonly SimHost? _host;

    internal SimClock(SimEngine engine, SimHost? host, TimeSpan offset = default)
    {
        _engine = engine;
        _host = host;
        Offset = offset;
    }

    public TimeSpan Offset { get; set; }

    public DateTime UtcNow => GetUtcNow().UtcDateTime;

    public override long TimestampFrequency => TimeSpan.TicksPerSecond;

    public override DateTimeOffset GetUtcNow() => _engine.CurrentTime + Offset;

    public override long GetTimestamp() => (_engine.CurrentTime - _engine.StartTime + Offset).Ticks;

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        ArgumentNullException.ThrowIfNull(callback);
        return new SimTimer(_engine, _host, callback, state, dueTime, period);
    }

    private sealed class SimTimer : ITimer
    {
        private readonly SimEngine _engine;
        private readonly SimHost? _host;
        private readonly TimerCallback _callback;
        private readonly object? _state;
        private TimeSpan _period;
        private long _generation;
        private bool _disposed;

        public SimTimer(SimEngine engine, SimHost? host, TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            _engine = engine;
            _host = host;
            _callback = callback;
            _state = state;
            _period = period;
            Schedule(dueTime);
        }

        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            if (_disposed)
            {
                return false;
            }

            _period = period;
            _generation++;
            Schedule(dueTime);
            return true;
        }

        public void Dispose()
        {
            _disposed = true;
            _generation++;
        }

        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }

        private void Schedule(TimeSpan dueTime)
        {
            if (dueTime == Timeout.InfiniteTimeSpan)
            {
                return;
            }

            ArgumentOutOfRangeException.ThrowIfLessThan(dueTime, TimeSpan.Zero);

            var expectedGen = _generation;
            _engine.ScheduleTimer(dueTime, _host, () =>
            {
                if (_disposed || _generation != expectedGen)
                {
                    return;
                }

                if (_period != Timeout.InfiniteTimeSpan && _period > TimeSpan.Zero)
                {
                    Schedule(_period);
                }

                _callback(_state);
            });
        }
    }
}
