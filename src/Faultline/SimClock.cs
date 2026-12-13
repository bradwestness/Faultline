namespace Faultline;

/// <summary>
/// Virtual <see cref="TimeProvider"/> backed by <see cref="SimEngine"/>'s discrete-event clock,
/// with optional per-host static clock offset and linear ppm drift rate.
/// </summary>
public sealed class SimClock : TimeProvider
{
    private const double PartsPerMillion = 1_000_000.0;

    private readonly SimEngine _engine;
    private readonly SimHost? _host;

    internal SimClock(SimEngine engine, SimHost? host, TimeSpan offset = default, double driftPpm = 0.0)
    {
        _engine = engine;
        _host = host;
        Offset = offset;
        DriftPpm = driftPpm;
    }

    public TimeSpan Offset { get; set; }

    /// <summary>
    /// Linear clock drift rate in parts per million (ppm) relative to global virtual time.
    /// Positive values run faster than global time (e.g., +1000 ppm = +0.1% = +3.6s/hour);
    /// negative values run slower.
    /// </summary>
    public double DriftPpm { get; set; }

    public DateTime UtcNow => GetUtcNow().UtcDateTime;

    public override long TimestampFrequency => TimeSpan.TicksPerSecond;

    public override DateTimeOffset GetUtcNow()
        => _engine.CurrentTime + Offset + TimeSpan.FromTicks(ComputeDriftTicks());

    public override long GetTimestamp()
        => (_engine.CurrentTime - _engine.StartTime + Offset).Ticks + ComputeDriftTicks();

    private long ComputeDriftTicks()
    {
        if (Math.Abs(DriftPpm) < 1e-12)
        {
            return 0;
        }

        var elapsedTicks = (_engine.CurrentTime - _engine.StartTime).Ticks;
#pragma warning disable FE0415 // Bounded linear drift conversion from rounded double ticks
        return (long)Math.Round(elapsedTicks * (DriftPpm / PartsPerMillion), MidpointRounding.ToEven);
#pragma warning restore FE0415
    }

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
        private readonly long _resourceKey;
        private TimeSpan _period;
        private long _generation;
        private bool _disposed;
        private SimEventHandle? _pendingHandle;

        public SimTimer(SimEngine engine, SimHost? host, TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            ValidateTimerIntervals(dueTime, period);
            _engine = engine;
            _host = host;
            _callback = callback;
            _state = state;
            _resourceKey = SimResourceKeys.ForTimerInstance(engine.AllocateResourceId());
            _period = period;
            _engine.RecordResourceAccess(_resourceKey, isWrite: true);
            Schedule(dueTime);
        }

        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            ValidateTimerIntervals(dueTime, period);
            _engine.RecordResourceAccess(_resourceKey, isWrite: true);
            if (_disposed)
            {
                return false;
            }

            _period = period;
            _engine.CancelScheduledEvent(_pendingHandle);
            _pendingHandle = null;
            _generation++;
            Schedule(dueTime);
            return true;
        }

        private static void ValidateTimerIntervals(TimeSpan dueTime, TimeSpan period)
        {
            if (dueTime != Timeout.InfiniteTimeSpan && dueTime < TimeSpan.Zero)
            {
                throw new ArgumentOutOfRangeException(nameof(dueTime), dueTime, "dueTime must be non-negative or Timeout.InfiniteTimeSpan.");
            }

            if (period != Timeout.InfiniteTimeSpan && period < TimeSpan.Zero)
            {
                throw new ArgumentOutOfRangeException(nameof(period), period, "period must be non-negative or Timeout.InfiniteTimeSpan.");
            }
        }

        public void Dispose()
        {
            _engine.RecordResourceAccess(_resourceKey, isWrite: true);
            _disposed = true;
            _generation++;
            _engine.CancelScheduledEvent(_pendingHandle);
            _pendingHandle = null;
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
            _pendingHandle = _engine.ScheduleTimer(dueTime, _host, () =>
            {
                _engine.RecordResourceAccess(_resourceKey, isWrite: true);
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
