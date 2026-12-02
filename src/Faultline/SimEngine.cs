namespace Faultline;

/// <summary>
/// Single-threaded discrete-event simulation engine driving virtual time,
/// deterministic task scheduling, and deadlock/timeout detection.
/// </summary>
public sealed class SimEngine
{
    private readonly record struct ReadyItem(SimHost? Host, Action Callback);
    private readonly record struct TimedEvent(SimHost? Host, Action Callback);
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
    private readonly PriorityQueue<TimedEvent, EventKey> _eventQueue = new();
    private readonly SimSynchronizationContext _syncContext;
    private readonly SimTaskScheduler _taskScheduler;
    private readonly TaskFactory _taskFactory;
    private long _nextSequenceId;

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
    }

    public ulong Seed => _options.Seed;

    public DateTimeOffset StartTime { get; }

    public DateTimeOffset CurrentTime { get; private set; }

    public TimeSpan Elapsed => CurrentTime - StartTime;

    public long StepCount { get; private set; }

    public SimRandom Random { get; }

    public SimClock Clock { get; }

    public SimTrace? Trace { get; }

    internal SimWorld? World { get; set; }

    internal void RecordTrace(string? hostName, string category, string detail)
        => Trace?.Record(StepCount, CurrentTime, hostName, category, detail);

    internal TaskScheduler TaskScheduler => _taskScheduler;

    internal void EnqueueReady(SimHost? host, Action callback)
    {
        _readyQueue.Add(new ReadyItem(host, callback));
    }

    internal void ScheduleTimer(TimeSpan delay, SimHost? host, Action callback)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(delay, TimeSpan.Zero);

        if (delay == TimeSpan.Zero)
        {
            EnqueueReady(host, callback);
            return;
        }

        var fireAt = CurrentTime.UtcTicks + delay.Ticks;
        var seq = ++_nextSequenceId;
        _eventQueue.Enqueue(new TimedEvent(host, callback), new EventKey(fireAt, seq));
    }

    public Task DelayAsync(TimeSpan delay, SimHost? host = null, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(delay, TimeSpan.Zero);

        if (cancellationToken.IsCancellationRequested)
        {
            return Task.FromCanceled(cancellationToken);
        }

        var effectiveHost = host ?? SimContext.CurrentHost;
        var tcs = new TaskCompletionSource();
        CancellationTokenRegistration ctr = default;

        if (cancellationToken.CanBeCanceled)
        {
            ctr = cancellationToken.Register(() =>
            {
                EnqueueReady(effectiveHost, () => CompleteDeterministically(() => tcs.TrySetCanceled(cancellationToken)));
            });
        }

        ScheduleTimer(delay, effectiveHost, () =>
        {
            ctr.Dispose();
            CompleteDeterministically(() => tcs.TrySetResult());
        });

        return tcs.Task;
    }

    public Task YieldAsync(SimHost? host = null)
    {
        var effectiveHost = host ?? SimContext.CurrentHost;
        var tcs = new TaskCompletionSource();
        EnqueueReady(effectiveHost, () => CompleteDeterministically(() => tcs.TrySetResult()));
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

        if (_readyQueue.Count > 0)
        {
            var index = _options.SchedulingPolicy == SimSchedulingPolicy.RandomInterleaving && _readyQueue.Count > 1
                ? Random.NextInt(_readyQueue.Count)
                : 0;

            var item = _readyQueue[index];
            _readyQueue.RemoveAt(index);

            StepCount++;
            ExecuteWithContext(item.Host, item.Callback);
            return true;
        }

        if (_eventQueue.TryDequeue(out var timedEvent, out var key))
        {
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

            StepCount++;
            ExecuteWithContext(timedEvent.Host, timedEvent.Callback);
            return true;
        }

        return false;
    }

    private void ExecuteWithContext(SimHost? host, Action callback)
    {
        var previousSyncCtx = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(_syncContext);
        try
        {
            using (SimContext.Enter(this, host))
            {
                callback();
            }
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previousSyncCtx);
        }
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
}
