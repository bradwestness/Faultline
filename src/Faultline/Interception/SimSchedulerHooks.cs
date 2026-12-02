namespace Faultline.Interception;

/// <summary>
/// Interception targets for BCL task scheduling and ThreadPool queueing APIs.
/// </summary>
public static class SimSchedulerHooks
{
    public static Task Run(Action action)
    {
        if (SimContext.CurrentEngine is { } engine)
        {
            return engine.StartHostTask(SimContext.CurrentHost, () =>
            {
                action();
                return Task.CompletedTask;
            });
        }

        return Task.Run(action);
    }

    public static Task Run(Func<Task> function)
    {
        if (SimContext.CurrentEngine is { } engine)
        {
            return engine.StartHostTask(SimContext.CurrentHost, function);
        }

        return Task.Run(function);
    }

    public static Task<TResult> Run<TResult>(Func<Task<TResult>> function)
    {
        if (SimContext.CurrentEngine is { } engine)
        {
            return engine.StartHostTask(SimContext.CurrentHost, function);
        }

        return Task.Run(function);
    }

    public static bool QueueUserWorkItem(WaitCallback callBack, object? state = null)
    {
        if (SimContext.CurrentEngine is { } engine)
        {
            engine.EnqueueReady(SimContext.CurrentHost, () => callBack(state));
            return true;
        }

        return ThreadPool.QueueUserWorkItem(callBack, state);
    }
}
