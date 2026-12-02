namespace Faultline.Interception;

/// <summary>
/// Interception targets for BCL task scheduling and ThreadPool queueing APIs.
/// </summary>
public static class SimSchedulerHooks
{
    public static Task Run(Action action)
        => Run(action, CancellationToken.None);

    public static Task Run(Action action, CancellationToken cancellationToken)
    {
        if (SimContext.CurrentEngine is { } engine)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                return Task.FromCanceled(cancellationToken);
            }

            return engine.StartHostTask(SimContext.CurrentHost, () =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                action();
                return Task.CompletedTask;
            });
        }

        return Task.Run(action, cancellationToken);
    }

    public static Task Run(Func<Task?> function)
        => Run(function, CancellationToken.None);

    public static Task Run(Func<Task?> function, CancellationToken cancellationToken)
    {
        if (SimContext.CurrentEngine is { } engine)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                return Task.FromCanceled(cancellationToken);
            }

            return engine.StartHostTask(SimContext.CurrentHost, async () =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                var inner = function();
                if (inner is not null)
                {
                    await inner;
                }
            });
        }

        return Task.Run(function, cancellationToken);
    }

    public static Task<TResult> Run<TResult>(Func<TResult> function)
        => Run(function, CancellationToken.None);

    public static Task<TResult> Run<TResult>(Func<TResult> function, CancellationToken cancellationToken)
    {
        if (SimContext.CurrentEngine is { } engine)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                return Task.FromCanceled<TResult>(cancellationToken);
            }

            return engine.StartHostTask(SimContext.CurrentHost, () =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                return Task.FromResult(function());
            });
        }

        return Task.Run(function, cancellationToken);
    }

    public static Task<TResult> Run<TResult>(Func<Task<TResult>?> function)
        => Run(function, CancellationToken.None);

    public static Task<TResult> Run<TResult>(Func<Task<TResult>?> function, CancellationToken cancellationToken)
    {
        if (SimContext.CurrentEngine is { } engine)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                return Task.FromCanceled<TResult>(cancellationToken);
            }

            return engine.StartHostTask(SimContext.CurrentHost, async () =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                var inner = function();
                if (inner is not null)
                {
                    return await inner;
                }

#pragma warning disable FE0406 // Matches Task.Run<T>(Func<Task<T>?>) semantics when delegate returns null
                return default!;
#pragma warning restore FE0406
            });
        }

        return Task.Run(function, cancellationToken);
    }

    public static bool QueueUserWorkItem(WaitCallback callBack)
        => QueueUserWorkItem(callBack, state: null);

    public static bool QueueUserWorkItem(WaitCallback callBack, object? state)
    {
        if (SimContext.CurrentEngine is { } engine)
        {
            engine.EnqueueReady(SimContext.CurrentHost, () => callBack(state));
            return true;
        }

        return ThreadPool.QueueUserWorkItem(callBack, state);
    }

    public static Task StartNew(TaskFactory factory, Action action)
        => SimContext.IsSimulating ? Run(action) : factory.StartNew(action);

    public static Task StartNew(TaskFactory factory, Action action, CancellationToken cancellationToken)
        => SimContext.IsSimulating ? Run(action, cancellationToken) : factory.StartNew(action, cancellationToken);

    public static Task<TResult> StartNew<TResult>(TaskFactory factory, Func<TResult> function)
        => SimContext.IsSimulating ? Run(function) : factory.StartNew(function);

    public static Task<TResult> StartNew<TResult>(TaskFactory factory, Func<TResult> function, CancellationToken cancellationToken)
        => SimContext.IsSimulating ? Run(function, cancellationToken) : factory.StartNew(function, cancellationToken);
}
