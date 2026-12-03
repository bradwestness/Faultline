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
        engine.EnqueueReady(host, () => TryExecuteTask(task));
    }

    protected override bool TryExecuteTaskInline(Task task, bool taskWasPreviouslyQueued) => false;
}

/// <summary>
/// Deterministic <see cref="SynchronizationContext"/> that routes all async/await continuations
/// into <see cref="SimEngine"/>'s single-threaded ready queue while preserving <see cref="SimHost"/> affinity.
/// </summary>
internal sealed class SimSynchronizationContext(SimEngine engine) : SynchronizationContext
{
    public override void Post(SendOrPostCallback d, object? state)
    {
        var host = SimContext.CurrentHost;
        engine.EnqueueReady(host, () =>
        {
            engine.AwaitFaults.OnContinuationResuming(host, d, state);
            d(state);
        });
    }

    public override void Send(SendOrPostCallback d, object? state)
    {
        d(state);
    }

    public override SynchronizationContext CreateCopy() => this;
}
