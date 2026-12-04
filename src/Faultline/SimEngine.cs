namespace Faultline;

/// <summary>
/// Single-threaded discrete-event simulation engine driving virtual time,
/// deterministic task scheduling, and deadlock/timeout detection.
/// </summary>
public sealed class SimEngine
{
    private readonly record struct ReadyItem(SimHost? Host, int HostGeneration, Action Callback);
    private readonly record struct TimedEvent(SimHost? Host, int HostGeneration, Action Callback, SimEventHandle Handle);
    private readonly record struct EventKey(long TimestampTicks, long SequenceId) : IComparable<EventKey>
    {
        public int CompareTo(EventKey other)
        {
            var cmp = TimestampTicks.CompareTo(other.TimestampTicks);
            return cmp != 0 ? cmp : SequenceId.CompareTo(other.SequenceId);
        }
    }

    private readonly SimWorldOptions _options;
    private readonly List<ReadyItem> _readyQueue = [];
    private readonly List<Func<bool>> _pendingWaiterDrainers = [];
    private readonly PriorityQueue<TimedEvent, EventKey> _eventQueue = new();
    private readonly SimSynchronizationContext _syncContext;
    private readonly SimTaskScheduler _taskScheduler;
    private readonly TaskFactory _taskFactory;
    private readonly SimLivenessCoordinator _liveness;
    private readonly SimScheduleController? _scheduleController;
    private long _nextSequenceId;
    private int _pendingTimerCount;
    private int _pendingIoCount;
    private int _syncPreemptionDepth;
    private int _syncLockHoldDepth;

    internal SimEngine(SimWorldOptions options)
    {
        _options = options;
        StartTime = options.StartTime;
        CurrentTime = options.StartTime;
        Random = new SimRandom(options.Seed);
        Clock = new SimClock(this, host: null);
        Trace = options.EnableTracing ? new SimTrace(options.TraceCapacity) : null;
        _syncContext = new SimSynchronizationContext(this);
        _taskScheduler = new SimTaskScheduler(this);
        _taskFactory = new TaskFactory(
            CancellationToken.None,
            TaskCreationOptions.DenyChildAttach,
            TaskContinuationOptions.None,
            _taskScheduler);
        _liveness = new SimLivenessCoordinator(this);
        _scheduleController = options.Schedule is { } schedule
            ? new SimScheduleController(this, schedule)
            : null;
        AwaitFaults = new SimAwaitFaultController(this);
    }

    public ulong Seed => _options.Seed;

    public DateTimeOffset StartTime { get; }

    public DateTimeOffset CurrentTime { get; private set; }

    public TimeSpan Elapsed => CurrentTime - StartTime;

    public long StepCount { get; private set; }

    public long SyncPreemptionCount { get; private set; }

    public SimRandom Random { get; }

    public SimClock Clock { get; }

    public SimTrace? Trace { get; }

    public SimAwaitFaultController AwaitFaults { get; }

    public int PendingTimerCount => _pendingTimerCount;

    public int PendingIoCount => _pendingIoCount;

    public bool IsQuiescent => _readyQueue.Count == 0 && _pendingIoCount == 0;

    public SimScheduleId? ActiveSchedule => _scheduleController?.Schedule;

    public IReadOnlyList<SimScheduleDecisionPoint> ObservedDecisionPoints
        => _scheduleController?.ObservedPoints ?? [];

    internal SimWorld? World { get; set; }

    internal void RecordTrace(string? hostName, string category, string detail)
        => Trace?.Record(StepCount, CurrentTime, hostName, category, detail);

    internal TaskScheduler TaskScheduler => _taskScheduler;

    internal SimSynchronizationContext CreateHostSyncContext(SimHost host, int generation)
        => new(this, host, generation);

    internal void EnqueueReady(SimHost? host, Action callback)
        => EnqueueReady(host, ResolveHostGeneration(host), callback);

    internal void EnqueueReady(SimHost? host, int hostGeneration, Action callback)
    {
        if (host is not null && !host.IsCurrentGeneration(hostGeneration))
        {
            return;
        }

        _readyQueue.Add(new ReadyItem(host, hostGeneration, callback));
    }

    internal int DropHostWork(SimHost host, int crashedGeneration)
    {
        var dropped = 0;

        for (var i = _readyQueue.Count - 1; i >= 0; i--)
        {
            var item = _readyQueue[i];
            if (item.Host == host && item.HostGeneration == crashedGeneration)
            {
                _readyQueue.RemoveAt(i);
                dropped++;
            }
        }

        foreach (var (timedEvent, _) in _eventQueue.UnorderedItems)
        {
            if (timedEvent.Host == host
                && timedEvent.HostGeneration == crashedGeneration
                && timedEvent.Handle.TryConsume())
            {
                DecrementPending(timedEvent.Handle.Kind);
                dropped++;
            }
        }

        return dropped;
    }

    internal void RegisterWaiterDrainer(Func<bool> drainer)
    {
        _pendingWaiterDrainers.Add(drainer);
    }

    internal SimEventHandle? ScheduleTimer(
        TimeSpan delay,
        SimHost? host,
        Action callback,
        SimEventKind kind = SimEventKind.Timer)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(delay, TimeSpan.Zero);

        var hostGeneration = ResolveHostGeneration(host);
        if (host is not null && !host.IsCurrentGeneration(hostGeneration))
        {
            return null;
        }

        if (delay == TimeSpan.Zero)
        {
            EnqueueReady(host, hostGeneration, callback);
            return null;
        }

        var maxRemainingTicks = DateTimeOffset.MaxValue.UtcTicks - CurrentTime.UtcTicks;
        var fireAt = delay.Ticks >= maxRemainingTicks
            ? DateTimeOffset.MaxValue.UtcTicks
            : CurrentTime.UtcTicks + delay.Ticks;
        var seq = ++_nextSequenceId;
        var handle = new SimEventHandle(kind);
        IncrementPending(kind);
        _eventQueue.Enqueue(new TimedEvent(host, hostGeneration, callback, handle), new EventKey(fireAt, seq));
        return handle;
    }

    internal void CancelScheduledEvent(SimEventHandle? handle)
    {
        if (handle is not null && handle.TryConsume())
        {
            DecrementPending(handle.Kind);
        }
    }

    public Task DelayAsync(TimeSpan delay, SimHost? host = null, CancellationToken cancellationToken = default)
        => DelayAsync(delay, host, SimEventKind.Timer, cancellationToken);

    internal Task DelayAsync(
        TimeSpan delay,
        SimHost? host,
        SimEventKind kind,
        CancellationToken cancellationToken)
    {
        var isInfinite = delay == Timeout.InfiniteTimeSpan;
        if (!isInfinite)
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(delay, TimeSpan.Zero);
        }

        if (cancellationToken.IsCancellationRequested)
        {
            return Task.FromCanceled(cancellationToken);
        }

        var effectiveHost = host ?? SimContext.CurrentHost;
        var tcs = new TaskCompletionSource();
        CancellationTokenRegistration ctr = default;
        SimEventHandle? timerHandle = null;

        if (cancellationToken.CanBeCanceled)
        {
            ctr = cancellationToken.Register(() =>
            {
                CancelScheduledEvent(timerHandle);
                EnqueueReady(effectiveHost, () => CompleteDeterministically(() => tcs.TrySetCanceled(cancellationToken)));
            });
        }

        if (isInfinite)
        {
            return tcs.Task;
        }

        timerHandle = ScheduleTimer(
            delay,
            effectiveHost,
            () =>
            {
                ctr.Dispose();
                var opName = kind == SimEventKind.Io ? "SimIo.DelayAsync" : "SimEngine.DelayAsync";
                if (AwaitFaults.TryTakeInjectedException(effectiveHost, opName) is { } injected)
                {
                    CompleteDeterministically(() => tcs.TrySetException(injected));
                    return;
                }

                CompleteDeterministically(() => tcs.TrySetResult());
            },
            kind);

        return tcs.Task;
    }

    public Task AssertProgressAsync(Func<bool> condition, TimeSpan within, string? description = null)
        => _liveness.AssertProgressAsync(condition, within, description);

    public Task AssertProgressBeforeQuiescenceAsync(Func<bool> condition, string? description = null)
        => _liveness.AssertProgressBeforeQuiescenceAsync(condition, description);

    public Task WaitForQuiescenceAsync()
        => _liveness.WaitForQuiescenceAsync();

    public Task YieldAsync(SimHost? host = null)
    {
        var effectiveHost = host ?? SimContext.CurrentHost;
        var tcs = new TaskCompletionSource();
        EnqueueReady(effectiveHost, () =>
        {
            if (AwaitFaults.TryTakeInjectedException(effectiveHost, "SimEngine.YieldAsync") is { } injected)
            {
                CompleteDeterministically(() => tcs.TrySetException(injected));
                return;
            }

            CompleteDeterministically(() => tcs.TrySetResult());
        });
        return tcs.Task;
    }

    public Task StartHostTask(SimHost? host, Func<Task> action)
    {
        var tcs = new TaskCompletionSource();
        EnqueueReady(host, () =>
        {
            _ = _taskFactory.StartNew(async () =>
            {
                try
                {
                    await action();
                    CompleteDeterministically(() => tcs.TrySetResult());
                }
                catch (OperationCanceledException oce)
                {
                    CompleteDeterministically(() => tcs.TrySetCanceled(oce.CancellationToken));
                }
                catch (Exception ex)
                {
                    CompleteDeterministically(() => tcs.TrySetException(ex));
                }
            }).Unwrap();
        });
        return tcs.Task;
    }

    public Task<T> StartHostTask<T>(SimHost? host, Func<Task<T>> action)
    {
        var tcs = new TaskCompletionSource<T>();
        EnqueueReady(host, () =>
        {
            _ = _taskFactory.StartNew(async () =>
            {
                try
                {
                    var result = await action();
                    CompleteDeterministically(() => tcs.TrySetResult(result));
                }
                catch (OperationCanceledException oce)
                {
                    CompleteDeterministically(() => tcs.TrySetCanceled(oce.CancellationToken));
                }
                catch (Exception ex)
                {
                    CompleteDeterministically(() => tcs.TrySetException(ex));
                }
            }).Unwrap();
        });
        return tcs.Task;
    }

    public void Run(Func<Task> scenario)
    {
        RunInternal(async () =>
        {
            await scenario();
            return true;
        });
    }

    public T Run<T>(Func<Task<T>> scenario) => RunInternal(scenario);

    private T RunInternal<T>(Func<Task<T>> scenario)
    {
        var previousSyncCtx = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(_syncContext);

        try
        {
            _scheduleController?.RecordStart();
            Task<T> rootTask;
            using (SimContext.Enter(this, host: null))
            {
                rootTask = _taskFactory.StartNew(scenario).Unwrap();
            }

            while (!rootTask.IsCompleted)
            {
                if (!Step())
                {
                    if (!rootTask.IsCompleted)
                    {
                        throw new SimDeadlockException(Seed, CurrentTime, StepCount);
                    }

                    break;
                }
            }

            return rootTask.GetAwaiter().GetResult();
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previousSyncCtx);
        }
    }

    /// <summary>
    /// Executes a single deterministic simulation step. Returns false if no work or timed events remain.
    /// </summary>
    internal bool Step()
    {
        if (StepCount >= _options.MaxSteps)
        {
            throw new SimTimeoutException(
                $"Simulation exceeded maximum step budget ({_options.MaxSteps}).",
                Seed,
                CurrentTime,
                StepCount);
        }

        DrainPendingWaiters();

        while (_readyQueue.Count > 0)
        {
            var index = SelectReadyIndex();
            var item = _readyQueue[index];
            _readyQueue.RemoveAt(index);

            if (item.Host is not null && !item.Host.IsCurrentGeneration(item.HostGeneration))
            {
                continue;
            }

            StepCount++;
            ExecuteWithContext(item.Host, item.HostGeneration, item.Callback);
            DrainPendingWaiters();
            _liveness.EvaluateProgressWatchers();
            return true;
        }

        if (_pendingIoCount == 0 && _liveness.HasQuiescenceWatchers && _liveness.NotifyQuiescence())
        {
            return true;
        }

        return TryAdvanceToNextTimedEvent();
    }

    private int SelectReadyIndex()
    {
        if (_readyQueue.Count <= 1)
        {
            return 0;
        }

        if (_scheduleController is not null)
        {
            return _scheduleController.Choose(_readyQueue.Count, isSyncPreemption: false);
        }

        return _options.SchedulingPolicy == SimSchedulingPolicy.RandomInterleaving
            ? Random.NextInt(_readyQueue.Count)
            : 0;
    }

    private bool TryAdvanceToNextTimedEvent()
    {
        while (_eventQueue.TryDequeue(out var timedEvent, out var key))
        {
            if (!timedEvent.Handle.TryConsume())
            {
                continue;
            }

            DecrementPending(timedEvent.Handle.Kind);

            if (timedEvent.Host is not null && !timedEvent.Host.IsCurrentGeneration(timedEvent.HostGeneration))
            {
                continue;
            }

            var nextTime = new DateTimeOffset(key.TimestampTicks, TimeSpan.Zero);
            if (nextTime - StartTime > _options.MaxSimDuration)
            {
                throw new SimTimeoutException(
                    $"Simulation exceeded maximum virtual duration ({_options.MaxSimDuration}).",
                    Seed,
                    CurrentTime,
                    StepCount);
            }

            if (nextTime > CurrentTime)
            {
                CurrentTime = nextTime;
            }

            if (_options.CoalesceSimultaneousTimers)
            {
                _readyQueue.Add(new ReadyItem(timedEvent.Host, timedEvent.HostGeneration, timedEvent.Callback));
                PromoteDueTimersAt(key.TimestampTicks);
                return ExecuteNextReadyItem();
            }

            StepCount++;
            ExecuteWithContext(timedEvent.Host, timedEvent.HostGeneration, timedEvent.Callback);
            DrainPendingWaiters();
            _liveness.EvaluateProgressWatchers();
            return true;
        }

        return false;
    }

    private void PromoteDueTimersAt(long timestampTicks)
    {
        while (_eventQueue.TryPeek(out _, out var nextKey) && nextKey.TimestampTicks <= timestampTicks)
        {
            var nextEvent = _eventQueue.Dequeue();
            if (!nextEvent.Handle.TryConsume())
            {
                continue;
            }

            DecrementPending(nextEvent.Handle.Kind);
            if (nextEvent.Host is not null && !nextEvent.Host.IsCurrentGeneration(nextEvent.HostGeneration))
            {
                continue;
            }

            _readyQueue.Add(new ReadyItem(nextEvent.Host, nextEvent.HostGeneration, nextEvent.Callback));
        }
    }

    private bool ExecuteNextReadyItem()
    {
        while (_readyQueue.Count > 0)
        {
            var index = SelectReadyIndex();
            var item = _readyQueue[index];
            _readyQueue.RemoveAt(index);

            if (item.Host is not null && !item.Host.IsCurrentGeneration(item.HostGeneration))
            {
                continue;
            }

            StepCount++;
            ExecuteWithContext(item.Host, item.HostGeneration, item.Callback);
            DrainPendingWaiters();
            _liveness.EvaluateProgressWatchers();
            return true;
        }

        return false;
    }

    internal void EnterSyncLock() => _syncLockHoldDepth++;

    internal void ExitSyncLock()
    {
        if (_syncLockHoldDepth > 0)
        {
            _syncLockHoldDepth--;
        }
    }

    internal void PreemptSync()
    {
        if (_syncLockHoldDepth > 0 || _readyQueue.Count == 0 || _syncPreemptionDepth >= _options.MaxSyncPreemptionDepth)
        {
            return;
        }

        if (_scheduleController is not null)
        {
            var choice = _scheduleController.Choose(_readyQueue.Count + 1, isSyncPreemption: true);
            if (choice > 0)
            {
                ExecutePreemptiveStep(index: choice - 1);
            }

            return;
        }

        if (_options.SchedulingPolicy == SimSchedulingPolicy.Fifo)
        {
            ExecutePreemptiveStep(index: 0);
            return;
        }

        while (_readyQueue.Count > 0 && _syncPreemptionDepth < _options.MaxSyncPreemptionDepth)
        {
            var choice = Random.NextInt(_readyQueue.Count + 1);
            if (choice == _readyQueue.Count)
            {
                break;
            }

            ExecutePreemptiveStep(choice);
        }
    }

    private void ExecutePreemptiveStep(int index)
    {
        if (StepCount >= _options.MaxSteps)
        {
            throw new SimTimeoutException(
                $"Simulation exceeded maximum step budget ({_options.MaxSteps}).",
                Seed,
                CurrentTime,
                StepCount);
        }

        var item = _readyQueue[index];
        _readyQueue.RemoveAt(index);

        if (item.Host is not null && !item.Host.IsCurrentGeneration(item.HostGeneration))
        {
            return;
        }

        StepCount++;
        SyncPreemptionCount++;
        _syncPreemptionDepth++;
        try
        {
            ExecuteWithContext(item.Host, item.HostGeneration, item.Callback);
            DrainPendingWaiters();
            _liveness.EvaluateProgressWatchers();
        }
        finally
        {
            _syncPreemptionDepth--;
        }
    }

    private void DrainPendingWaiters()
    {
        for (var i = _pendingWaiterDrainers.Count - 1; i >= 0; i--)
        {
            if (!_pendingWaiterDrainers[i]())
            {
                _pendingWaiterDrainers.RemoveAt(i);
            }
        }
    }

    internal void ExecuteWithContext(SimHost? host, Action callback)
        => ExecuteWithContext(host, ResolveHostGeneration(host), callback);

    internal void ExecuteWithContext(SimHost? host, int hostGeneration, Action callback)
    {
        var previousSyncCtx = SynchronizationContext.Current;
        var previousLockHoldDepth = _syncLockHoldDepth;
        SynchronizationContext.SetSynchronizationContext(host?.SyncContext ?? _syncContext);
        try
        {
            using (SimContext.Enter(this, host, hostGeneration))
            {
                callback();
            }
        }
        finally
        {
            _syncLockHoldDepth = previousLockHoldDepth;
            SynchronizationContext.SetSynchronizationContext(previousSyncCtx);
        }
    }

    private static int ResolveHostGeneration(SimHost? host)
    {
        if (host is null)
        {
            return 0;
        }

        return SimContext.CurrentHost == host
            ? SimContext.CurrentHostGeneration
            : host.Generation;
    }

    /// <summary>
    /// Completes a TaskCompletionSource with <see cref="SynchronizationContext.Current"/> temporarily
    /// cleared so internal combinators like <see cref="Task.WhenAll(IEnumerable{Task})"/> resolve
    /// synchronously on the simulation thread while <c>await</c> continuations that captured
    /// <see cref="_syncContext"/> are forced to post back into <see cref="_readyQueue"/>.
    /// </summary>
    internal static void CompleteDeterministically(Action complete)
    {
        var previousSyncCtx = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(null);
        try
        {
            complete();
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previousSyncCtx);
        }
    }

    private void IncrementPending(SimEventKind kind)
    {
        if (kind == SimEventKind.Timer)
        {
            _pendingTimerCount++;
        }
        else if (kind == SimEventKind.Io)
        {
            _pendingIoCount++;
        }
    }

    private void DecrementPending(SimEventKind kind)
    {
        if (kind == SimEventKind.Timer)
        {
            _pendingTimerCount--;
        }
        else if (kind == SimEventKind.Io)
        {
            _pendingIoCount--;
        }
    }
}
