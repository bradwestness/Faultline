namespace Faultline;

/// <summary>
/// Deterministic <see cref="TaskScheduler"/> that routes all queued <see cref="Task"/> work
/// into <see cref="SimEngine"/>'s single-threaded ready queue.
/// </summary>
internal sealed class SimTaskScheduler(SimEngine engine) : TaskScheduler
{
    public override int MaximumConcurrencyLevel => 1;

    protected override IEnumerable<Task> GetScheduledTasks() => [];

    protected override void QueueTask(Task task)
    {
        var host = SimContext.CurrentHost;
        var generation = host is null ? 0 : SimContext.CurrentHostGeneration;
        var laneId = SimContext.CurrentLaneId;
        engine.EnqueueReady(host, generation, laneId, () => TryExecuteTask(task));
    }

    protected override bool TryExecuteTaskInline(Task task, bool taskWasPreviouslyQueued) => false;
}

/// <summary>
/// Deterministic <see cref="SynchronizationContext"/> that routes all async/await continuations
/// into <see cref="SimEngine"/>'s single-threaded ready queue while preserving <see cref="SimHost"/>,
/// crash-generation, and logical execution-lane affinity.
/// </summary>
internal sealed class SimSynchronizationContext(
    SimEngine engine,
    SimHost? pinnedHost = null,
    int pinnedGeneration = 0,
    int pinnedLaneId = 0,
    bool hasPinnedHost = false) : SynchronizationContext
{
    internal bool Matches(SimHost? host, int generation, int laneId)
        => hasPinnedHost
            && ReferenceEquals(pinnedHost, host)
            && pinnedGeneration == generation
            && pinnedLaneId == laneId;

    public override void Post(SendOrPostCallback d, object? state)
    {
        var host = hasPinnedHost || pinnedHost is not null ? pinnedHost : SimContext.CurrentHost;
        var generation = hasPinnedHost || pinnedHost is not null
            ? pinnedGeneration
            : (host is null ? 0 : SimContext.CurrentHostGeneration);
        var laneId = pinnedLaneId > 0 ? pinnedLaneId : SimContext.CurrentLaneId;

        if (host is not null && !host.IsCurrentGeneration(generation))
        {
            return;
        }

        var syncCtx = hasPinnedHost && pinnedLaneId == laneId ? this : null;
        engine.EnqueueReady(host, generation, laneId, () =>
        {
            engine.AwaitFaults.OnContinuationResuming(host, d, state);
            d(state);
        }, syncCtx);
    }

    public override void Send(SendOrPostCallback d, object? state)
    {
        if ((hasPinnedHost || pinnedHost is not null) && pinnedHost is not null && !pinnedHost.IsCurrentGeneration(pinnedGeneration))
        {
            return;
        }

        d(state);
    }

    public override SynchronizationContext CreateCopy() => this;
}
