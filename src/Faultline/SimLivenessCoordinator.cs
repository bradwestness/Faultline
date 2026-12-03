using System.Globalization;

namespace Faultline;

internal enum SimEventKind
{
    Timer,
    Io,
    Internal,
}

internal sealed class SimEventHandle(SimEventKind kind)
{
    public SimEventKind Kind { get; } = kind;

    public bool IsConsumed { get; private set; }

    public bool TryConsume()
    {
        if (IsConsumed)
        {
            return false;
        }

        IsConsumed = true;
        return true;
    }
}

/// <summary>
/// Coordinates bounded-progress and quiescence liveness watchers for <see cref="SimEngine"/>.
/// </summary>
internal sealed class SimLivenessCoordinator(SimEngine engine)
{
    private sealed class ProgressWatcher(
        SimHost? host,
        Func<bool> condition,
        string? description,
        TimeSpan? boundedDuration,
        bool failOnQuiescence)
    {
        public SimHost? Host { get; } = host;

        public Func<bool> Condition { get; } = condition;

        public string? Description { get; } = description;

        public TimeSpan? BoundedDuration { get; } = boundedDuration;

        public bool FailOnQuiescence { get; } = failOnQuiescence;

        public TaskCompletionSource Completion { get; } = new();

        public SimEventHandle? DeadlineHandle { get; set; }

        public bool IsDone { get; set; }
    }

    private readonly List<ProgressWatcher> _progressWatchers = [];
    private readonly List<TaskCompletionSource> _quiescenceWaiters = [];

    public bool HasActiveWatchers => _progressWatchers.Count > 0 || _quiescenceWaiters.Count > 0;

    public bool HasQuiescenceWatchers
    {
        get
        {
            if (_quiescenceWaiters.Count > 0)
            {
                return true;
            }

            foreach (var watcher in _progressWatchers)
            {
                if (!watcher.IsDone && watcher.FailOnQuiescence)
                {
                    return true;
                }
            }

            return false;
        }
    }

    public Task AssertProgressAsync(Func<bool> condition, TimeSpan within, string? description)
    {
        ArgumentNullException.ThrowIfNull(condition);
        ArgumentOutOfRangeException.ThrowIfLessThan(within, TimeSpan.Zero);

        if (condition())
        {
            return Task.CompletedTask;
        }

        if (within == TimeSpan.Zero)
        {
            throw CreateTimeoutException(description, within);
        }

        var host = SimContext.CurrentHost;
        var watcher = new ProgressWatcher(host, condition, description, within, failOnQuiescence: false);
        _progressWatchers.Add(watcher);

        watcher.DeadlineHandle = engine.ScheduleTimer(
            within,
            host,
            () => OnDeadlineReached(watcher),
            SimEventKind.Internal);

        return watcher.Completion.Task;
    }

    public Task AssertProgressBeforeQuiescenceAsync(Func<bool> condition, string? description)
    {
        ArgumentNullException.ThrowIfNull(condition);

        if (condition())
        {
            return Task.CompletedTask;
        }

        var host = SimContext.CurrentHost;
        var watcher = new ProgressWatcher(host, condition, description, boundedDuration: null, failOnQuiescence: true);
        _progressWatchers.Add(watcher);
        return watcher.Completion.Task;
    }

    public Task WaitForQuiescenceAsync()
    {
        var tcs = new TaskCompletionSource();
        _quiescenceWaiters.Add(tcs);
        return tcs.Task;
    }

    public void EvaluateProgressWatchers()
    {
        if (_progressWatchers.Count == 0)
        {
            return;
        }

        for (var i = 0; i < _progressWatchers.Count; i++)
        {
            var watcher = _progressWatchers[i];
            if (watcher.IsDone)
            {
                continue;
            }

            if (TryEvaluateCondition(watcher, out var satisfied, out var error))
            {
                if (satisfied)
                {
                    CompleteWatcherSuccess(watcher);
                }
            }
            else if (error is not null)
            {
                CompleteWatcherFailure(watcher, error);
            }
        }

        _progressWatchers.RemoveAll(static w => w.IsDone);
    }

    public bool NotifyQuiescence()
    {
        var wokeAny = false;

        if (_quiescenceWaiters.Count > 0)
        {
            var waiters = _quiescenceWaiters.ToArray();
            _quiescenceWaiters.Clear();
            foreach (var waiter in waiters)
            {
                SimEngine.CompleteDeterministically(() => waiter.TrySetResult());
                wokeAny = true;
            }
        }

        if (_progressWatchers.Count > 0)
        {
            var snapshot = _progressWatchers.ToArray();
            foreach (var watcher in snapshot)
            {
                if (watcher.IsDone || !watcher.FailOnQuiescence)
                {
                    continue;
                }

                if (TryEvaluateCondition(watcher, out var satisfied, out var error))
                {
                    if (satisfied)
                    {
                        CompleteWatcherSuccess(watcher);
                    }
                    else
                    {
                        var ex = CreateQuiescenceException(watcher.Description);
                        CompleteWatcherFailure(watcher, ex);
                    }
                }
                else if (error is not null)
                {
                    CompleteWatcherFailure(watcher, error);
                }

                wokeAny = true;
            }

            _progressWatchers.RemoveAll(static w => w.IsDone);
        }

        return wokeAny;
    }

    private void OnDeadlineReached(ProgressWatcher watcher)
    {
        if (watcher.IsDone)
        {
            return;
        }

        if (TryEvaluateCondition(watcher, out var satisfied, out var error))
        {
            if (satisfied)
            {
                CompleteWatcherSuccess(watcher);
            }
            else
            {
                var ex = CreateTimeoutException(watcher.Description, watcher.BoundedDuration ?? TimeSpan.Zero);
                CompleteWatcherFailure(watcher, ex);
            }
        }
        else if (error is not null)
        {
            CompleteWatcherFailure(watcher, error);
        }

        _progressWatchers.RemoveAll(static w => w.IsDone);
    }

    private bool TryEvaluateCondition(ProgressWatcher watcher, out bool satisfied, out Exception? error)
    {
        var result = false;
        Exception? caught = null;

        engine.ExecuteWithContext(watcher.Host, () =>
        {
            try
            {
                result = watcher.Condition();
            }
            catch (Exception ex)
            {
                caught = ex;
            }
        });

        satisfied = result;
        error = caught;
        return caught is null;
    }

    private void CompleteWatcherSuccess(ProgressWatcher watcher)
    {
        watcher.IsDone = true;
        if (watcher.DeadlineHandle is { } handle)
        {
            engine.CancelScheduledEvent(handle);
        }

        SimEngine.CompleteDeterministically(() => watcher.Completion.TrySetResult());
    }

    private void CompleteWatcherFailure(ProgressWatcher watcher, Exception exception)
    {
        watcher.IsDone = true;
        if (watcher.DeadlineHandle is { } handle)
        {
            engine.CancelScheduledEvent(handle);
        }

        SimEngine.CompleteDeterministically(() => watcher.Completion.TrySetException(exception));
    }

    private SimLivenessException CreateTimeoutException(string? description, TimeSpan within)
    {
        var label = string.IsNullOrWhiteSpace(description)
            ? "Progress condition was not satisfied"
            : $"Progress condition '{description}' was not satisfied";

        var pendingTimers = engine.PendingTimerCount;
        var detail = string.Create(
            CultureInfo.InvariantCulture,
            $"{label} within {within} of virtual time (pending timers: {pendingTimers}).");

        engine.RecordTrace(SimContext.CurrentHost?.Name, "liveness", detail);

        return new SimLivenessException(
            detail,
            engine.Seed,
            engine.CurrentTime,
            engine.StepCount,
            description,
            within,
            pendingTimers,
            engine.Trace?.FormatTail());
    }

    private SimLivenessException CreateQuiescenceException(string? description)
    {
        var label = string.IsNullOrWhiteSpace(description)
            ? "Simulation reached quiescence with unmet progress condition"
            : $"Simulation reached quiescence while '{description}' was still unmet";

        var pendingTimers = engine.PendingTimerCount;
        var timerSummary = pendingTimers == 0
            ? "no pending timers"
            : string.Create(CultureInfo.InvariantCulture, $"{pendingTimers} idle timer(s) remaining");

        var detail = $"{label} ({timerSummary}).";
        engine.RecordTrace(SimContext.CurrentHost?.Name, "liveness", detail);

        return new SimLivenessException(
            detail,
            engine.Seed,
            engine.CurrentTime,
            engine.StepCount,
            description,
            boundedDuration: null,
            pendingTimers,
            engine.Trace?.FormatTail());
    }
}
