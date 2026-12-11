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
        engine.EnqueueReady(host, generation, engine.AllocateLaneId(), () => TryExecuteTask(task));
    }

    protected override bool TryExecuteTaskInline(Task task, bool taskWasPreviouslyQueued) => false;
}

/// <summary>
/// Deterministic <see cref="SynchronizationContext"/> that routes all async/await continuations
/// into <see cref="SimEngine"/>'s single-threaded ready queue while preserving <see cref="SimHost"/>
/// and crash-generation affinity.
/// </summary>
internal sealed class SimSynchronizationContext(SimEngine engine, SimHost? pinnedHost = null, int pinnedGeneration = 0) : SynchronizationContext
{
    public override void Post(SendOrPostCallback d, object? state)
    {
        var host = pinnedHost ?? SimContext.CurrentHost;
        var generation = pinnedHost is not null
            ? pinnedGeneration
            : (host is null ? 0 : SimContext.CurrentHostGeneration);

        if (host is not null && !host.IsCurrentGeneration(generation))
        {
            return;
        }

        engine.EnqueueReady(host, generation, engine.ResolveContinuationLaneId(), () =>
        {
            engine.AwaitFaults.OnContinuationResuming(host, d, state);
            d(state);
        }, preserveExecutionLane: true);
    }

    public override void Send(SendOrPostCallback d, object? state)
    {
        if (pinnedHost is not null && !pinnedHost.IsCurrentGeneration(pinnedGeneration))
        {
            return;
        }

        d(state);
    }

    public override SynchronizationContext CreateCopy() => this;
}
