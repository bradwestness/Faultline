using System.Runtime.CompilerServices;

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

    public static bool QueueUserWorkItem<TState>(Action<TState> callBack, TState state, bool preferLocal)
    {
        if (SimContext.CurrentEngine is { } engine)
        {
            engine.EnqueueReady(SimContext.CurrentHost, () => callBack(state));
            return true;
        }

        return ThreadPool.QueueUserWorkItem(callBack, state, preferLocal);
    }

    public static bool UnsafeQueueUserWorkItem(WaitCallback callBack, object? state)
    {
        if (SimContext.CurrentEngine is { } engine)
        {
            engine.EnqueueReady(SimContext.CurrentHost, () => callBack(state));
            return true;
        }

        return ThreadPool.UnsafeQueueUserWorkItem(callBack, state);
    }

    public static bool UnsafeQueueUserWorkItem<TState>(Action<TState> callBack, TState state, bool preferLocal)
    {
        if (SimContext.CurrentEngine is { } engine)
        {
            engine.EnqueueReady(SimContext.CurrentHost, () => callBack(state));
            return true;
        }

        return ThreadPool.UnsafeQueueUserWorkItem(callBack, state, preferLocal);
    }

    public static bool UnsafeQueueUserWorkItem(IThreadPoolWorkItem callBack, bool preferLocal)
    {
        ArgumentNullException.ThrowIfNull(callBack);

        if (SimContext.CurrentEngine is { } engine)
        {
            engine.EnqueueReady(SimContext.CurrentHost, callBack.Execute);
            return true;
        }

        return ThreadPool.UnsafeQueueUserWorkItem(callBack, preferLocal);
    }

    public static Task StartNew(TaskFactory factory, Action action)
    {
        ArgumentNullException.ThrowIfNull(factory);
        ArgumentNullException.ThrowIfNull(action);
        return SimContext.IsSimulating ? Run(action) : factory.StartNew(action);
    }

    public static Task StartNew(TaskFactory factory, Action action, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(factory);
        ArgumentNullException.ThrowIfNull(action);
        return SimContext.IsSimulating ? Run(action, cancellationToken) : factory.StartNew(action, cancellationToken);
    }

    public static Task StartNew(TaskFactory factory, Action action, TaskCreationOptions creationOptions)
    {
        ArgumentNullException.ThrowIfNull(factory);
        ArgumentNullException.ThrowIfNull(action);
        return SimContext.IsSimulating ? Run(action) : factory.StartNew(action, creationOptions);
    }

#pragma warning disable CA1068 // Must match System.Threading.Tasks.TaskFactory.StartNew BCL parameter order for IL rewriting
    public static Task StartNew(TaskFactory factory, Action action, CancellationToken cancellationToken, TaskCreationOptions creationOptions, TaskScheduler scheduler)
    {
        ArgumentNullException.ThrowIfNull(factory);
        ArgumentNullException.ThrowIfNull(action);
        ArgumentNullException.ThrowIfNull(scheduler);
        return SimContext.IsSimulating ? Run(action, cancellationToken) : factory.StartNew(action, cancellationToken, creationOptions, scheduler);
    }

    public static Task StartNew(TaskFactory factory, Action<object?> action, object? state)
    {
        ArgumentNullException.ThrowIfNull(factory);
        ArgumentNullException.ThrowIfNull(action);
        return SimContext.IsSimulating ? Run(() => action(state)) : factory.StartNew(action, state);
    }

    public static Task StartNew(TaskFactory factory, Action<object?> action, object? state, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(factory);
        ArgumentNullException.ThrowIfNull(action);
        return SimContext.IsSimulating ? Run(() => action(state), cancellationToken) : factory.StartNew(action, state, cancellationToken);
    }

    public static Task StartNew(TaskFactory factory, Action<object?> action, object? state, TaskCreationOptions creationOptions)
    {
        ArgumentNullException.ThrowIfNull(factory);
        ArgumentNullException.ThrowIfNull(action);
        return SimContext.IsSimulating ? Run(() => action(state)) : factory.StartNew(action, state, creationOptions);
    }

    public static Task StartNew(TaskFactory factory, Action<object?> action, object? state, CancellationToken cancellationToken, TaskCreationOptions creationOptions, TaskScheduler scheduler)
    {
        ArgumentNullException.ThrowIfNull(factory);
        ArgumentNullException.ThrowIfNull(action);
        ArgumentNullException.ThrowIfNull(scheduler);
        return SimContext.IsSimulating ? Run(() => action(state), cancellationToken) : factory.StartNew(action, state, cancellationToken, creationOptions, scheduler);
    }

    public static Task<TResult> StartNew<TResult>(TaskFactory factory, Func<TResult> function)
    {
        ArgumentNullException.ThrowIfNull(factory);
        ArgumentNullException.ThrowIfNull(function);
        return SimContext.IsSimulating ? Run(function) : factory.StartNew(function);
    }

    public static Task<TResult> StartNew<TResult>(TaskFactory factory, Func<TResult> function, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(factory);
        ArgumentNullException.ThrowIfNull(function);
        return SimContext.IsSimulating ? Run(function, cancellationToken) : factory.StartNew(function, cancellationToken);
    }

    public static Task<TResult> StartNew<TResult>(TaskFactory factory, Func<TResult> function, TaskCreationOptions creationOptions)
    {
        ArgumentNullException.ThrowIfNull(factory);
        ArgumentNullException.ThrowIfNull(function);
        return SimContext.IsSimulating ? Run(function) : factory.StartNew(function, creationOptions);
    }

    public static Task<TResult> StartNew<TResult>(TaskFactory factory, Func<TResult> function, CancellationToken cancellationToken, TaskCreationOptions creationOptions, TaskScheduler scheduler)
    {
        ArgumentNullException.ThrowIfNull(factory);
        ArgumentNullException.ThrowIfNull(function);
        ArgumentNullException.ThrowIfNull(scheduler);
        return SimContext.IsSimulating ? Run(function, cancellationToken) : factory.StartNew(function, cancellationToken, creationOptions, scheduler);
    }

    public static Task<TResult> StartNew<TResult>(TaskFactory factory, Func<object?, TResult> function, object? state)
    {
        ArgumentNullException.ThrowIfNull(factory);
        ArgumentNullException.ThrowIfNull(function);
        return SimContext.IsSimulating ? Run(() => function(state)) : factory.StartNew(function, state);
    }

    public static Task<TResult> StartNew<TResult>(TaskFactory factory, Func<object?, TResult> function, object? state, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(factory);
        ArgumentNullException.ThrowIfNull(function);
        return SimContext.IsSimulating ? Run(() => function(state), cancellationToken) : factory.StartNew(function, state, cancellationToken);
    }

    public static Task<TResult> StartNew<TResult>(TaskFactory factory, Func<object?, TResult> function, object? state, TaskCreationOptions creationOptions)
    {
        ArgumentNullException.ThrowIfNull(factory);
        ArgumentNullException.ThrowIfNull(function);
        return SimContext.IsSimulating ? Run(() => function(state)) : factory.StartNew(function, state, creationOptions);
    }

    public static Task<TResult> StartNew<TResult>(TaskFactory factory, Func<object?, TResult> function, object? state, CancellationToken cancellationToken, TaskCreationOptions creationOptions, TaskScheduler scheduler)
    {
        ArgumentNullException.ThrowIfNull(factory);
        ArgumentNullException.ThrowIfNull(function);
        ArgumentNullException.ThrowIfNull(scheduler);
        return SimContext.IsSimulating ? Run(() => function(state), cancellationToken) : factory.StartNew(function, state, cancellationToken, creationOptions, scheduler);
    }
#pragma warning restore CA1068

    public static ConfiguredTaskAwaitable ConfigureAwait(Task task, bool continueOnCapturedContext)
    {
        ArgumentNullException.ThrowIfNull(task);
        return task.ConfigureAwait(SimContext.IsSimulating || continueOnCapturedContext);
    }

    public static ConfiguredTaskAwaitable ConfigureAwait(Task task, ConfigureAwaitOptions options)
    {
        ArgumentNullException.ThrowIfNull(task);
        return task.ConfigureAwait(SimContext.IsSimulating ? (options | ConfigureAwaitOptions.ContinueOnCapturedContext) : options);
    }

    public static ConfiguredTaskAwaitable<TResult> ConfigureAwait<TResult>(Task<TResult> task, bool continueOnCapturedContext)
    {
        ArgumentNullException.ThrowIfNull(task);
        return task.ConfigureAwait(SimContext.IsSimulating || continueOnCapturedContext);
    }

    public static ConfiguredTaskAwaitable<TResult> ConfigureAwait<TResult>(Task<TResult> task, ConfigureAwaitOptions options)
    {
        ArgumentNullException.ThrowIfNull(task);
        return task.ConfigureAwait(SimContext.IsSimulating ? (options | ConfigureAwaitOptions.ContinueOnCapturedContext) : options);
    }

    public static ConfiguredValueTaskAwaitable ConfigureAwait(in ValueTask task, bool continueOnCapturedContext)
        => task.ConfigureAwait(SimContext.IsSimulating || continueOnCapturedContext);

    public static ConfiguredValueTaskAwaitable<TResult> ConfigureAwait<TResult>(in ValueTask<TResult> task, bool continueOnCapturedContext)
        => task.ConfigureAwait(SimContext.IsSimulating || continueOnCapturedContext);

    public static ConfiguredCancelableAsyncEnumerable<T> ConfigureAwait<T>(IAsyncEnumerable<T> source, bool continueOnCapturedContext)
    {
        ArgumentNullException.ThrowIfNull(source);
        return source.ConfigureAwait(SimContext.IsSimulating || continueOnCapturedContext);
    }

    public static ConfiguredAsyncDisposable ConfigureAwait(IAsyncDisposable source, bool continueOnCapturedContext)
    {
        ArgumentNullException.ThrowIfNull(source);
        return source.ConfigureAwait(SimContext.IsSimulating || continueOnCapturedContext);
    }

    public static TaskCompletionSource CreateTaskCompletionSource(TaskCreationOptions creationOptions)
        => new(SanitizeTaskCreationOptions(creationOptions));

    public static TaskCompletionSource CreateTaskCompletionSource(object? state, TaskCreationOptions creationOptions)
        => new(state, SanitizeTaskCreationOptions(creationOptions));

    public static TaskCompletionSource<TResult> CreateTaskCompletionSource<TResult>(TaskCreationOptions creationOptions)
        => new(SanitizeTaskCreationOptions(creationOptions));

    public static TaskCompletionSource<TResult> CreateTaskCompletionSource<TResult>(object? state, TaskCreationOptions creationOptions)
        => new(state, SanitizeTaskCreationOptions(creationOptions));

    private static TaskCreationOptions SanitizeTaskCreationOptions(TaskCreationOptions creationOptions)
        => SimContext.IsSimulating
            ? creationOptions & ~TaskCreationOptions.RunContinuationsAsynchronously
            : creationOptions;

    public static Task ForEachAsync<TSource>(
        IEnumerable<TSource> source,
        Func<TSource, CancellationToken, ValueTask> body)
        => ForEachAsync(source, new ParallelOptions(), body);

#pragma warning disable CA1068 // Must match System.Threading.Tasks.Parallel.ForEachAsync BCL parameter order for IL rewriting
    public static Task ForEachAsync<TSource>(
        IEnumerable<TSource> source,
        CancellationToken cancellationToken,
        Func<TSource, CancellationToken, ValueTask> body)
        => ForEachAsync(source, new ParallelOptions { CancellationToken = cancellationToken }, body);
#pragma warning restore CA1068

    public static Task ForEachAsync<TSource>(
        IEnumerable<TSource> source,
        ParallelOptions parallelOptions,
        Func<TSource, CancellationToken, ValueTask> body)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(parallelOptions);
        ArgumentNullException.ThrowIfNull(body);

        if (SimContext.CurrentEngine is not { } engine)
        {
            return Parallel.ForEachAsync(source, parallelOptions, body);
        }

        return ExecuteForEachAsync(engine, SimContext.CurrentHost, source, parallelOptions, body);
    }

    public static Task ForEachAsync<TSource>(
        IAsyncEnumerable<TSource> source,
        Func<TSource, CancellationToken, ValueTask> body)
        => ForEachAsync(source, new ParallelOptions(), body);

#pragma warning disable CA1068 // Must match System.Threading.Tasks.Parallel.ForEachAsync BCL parameter order for IL rewriting
    public static Task ForEachAsync<TSource>(
        IAsyncEnumerable<TSource> source,
        CancellationToken cancellationToken,
        Func<TSource, CancellationToken, ValueTask> body)
        => ForEachAsync(source, new ParallelOptions { CancellationToken = cancellationToken }, body);
#pragma warning restore CA1068

    public static Task ForEachAsync<TSource>(
        IAsyncEnumerable<TSource> source,
        ParallelOptions parallelOptions,
        Func<TSource, CancellationToken, ValueTask> body)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(parallelOptions);
        ArgumentNullException.ThrowIfNull(body);

        if (SimContext.CurrentEngine is not { } engine)
        {
            return Parallel.ForEachAsync(source, parallelOptions, body);
        }

        return ExecuteForEachAsync(engine, SimContext.CurrentHost, source, parallelOptions, body);
    }

    private const int DefaultSimulatedParallelism = 4;

    private static int ResolveParallelism(ParallelOptions parallelOptions)
        => parallelOptions.MaxDegreeOfParallelism == -1
            ? DefaultSimulatedParallelism
            : parallelOptions.MaxDegreeOfParallelism;

    private static async Task ExecuteForEachAsync<TSource>(
        SimEngine engine,
        SimHost? host,
        IEnumerable<TSource> source,
        ParallelOptions parallelOptions,
        Func<TSource, CancellationToken, ValueTask> body)
    {
        var externalToken = parallelOptions.CancellationToken;
        externalToken.ThrowIfCancellationRequested();

        var workerCount = ResolveParallelism(parallelOptions);
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(externalToken);
        var linkedToken = linkedCts.Token;

        using var enumerator = source.GetEnumerator();
        var exhausted = false;
        Exception? firstFailure = null;

        var workers = new Task[workerCount];
        for (var i = 0; i < workerCount; i++)
        {
            workers[i] = engine.StartHostTask(host, async () =>
            {
                while (!linkedToken.IsCancellationRequested && !exhausted)
                {
                    if (!enumerator.MoveNext())
                    {
                        exhausted = true;
                        break;
                    }

                    var item = enumerator.Current;
                    try
                    {
                        await body(item, linkedToken);
                    }
                    catch (OperationCanceledException) when (linkedToken.IsCancellationRequested)
                    {
                        engine.RecordTrace(host?.Name, "parallel", "ForEachAsync worker cancelled");
                        break;
                    }
                    catch (Exception ex)
                    {
                        firstFailure ??= ex;
                        if (!linkedCts.IsCancellationRequested)
                        {
                            SimEngine.CompleteDeterministically(linkedCts.Cancel);
                        }

                        throw;
                    }

                    await engine.YieldAsync(host);
                }
            });
        }

        await WaitForWorkersAsync(workers, firstFailure, externalToken);
    }

    private static async Task ExecuteForEachAsync<TSource>(
        SimEngine engine,
        SimHost? host,
        IAsyncEnumerable<TSource> source,
        ParallelOptions parallelOptions,
        Func<TSource, CancellationToken, ValueTask> body)
    {
        var externalToken = parallelOptions.CancellationToken;
        externalToken.ThrowIfCancellationRequested();

        var workerCount = ResolveParallelism(parallelOptions);
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(externalToken);
        var linkedToken = linkedCts.Token;

        await using var enumerator = source.GetAsyncEnumerator(linkedToken);
        var exhausted = false;
        var moving = false;
        var moveWaiters = new Queue<TaskCompletionSource>();
        Exception? firstFailure = null;

        async Task<(bool HasItem, TSource Item)> TryMoveNextSerializedAsync()
        {
            while (moving)
            {
                var waitTcs = new TaskCompletionSource();
                moveWaiters.Enqueue(waitTcs);
                await waitTcs.Task;
            }

            if (exhausted || linkedToken.IsCancellationRequested)
            {
#pragma warning disable FE0406 // Returned tuple Item is unused when HasItem is false
                return (false, default!);
#pragma warning restore FE0406
            }

            moving = true;
            try
            {
                if (!await enumerator.MoveNextAsync())
                {
                    exhausted = true;
#pragma warning disable FE0406 // Returned tuple Item is unused when HasItem is false
                    return (false, default!);
#pragma warning restore FE0406
                }

                return (true, enumerator.Current);
            }
            finally
            {
                moving = false;
                if (moveWaiters.Count > 0)
                {
                    var next = moveWaiters.Dequeue();
                    SimEngine.CompleteDeterministically(() => next.TrySetResult());
                }
            }
        }

        var workers = new Task[workerCount];
        for (var i = 0; i < workerCount; i++)
        {
            workers[i] = engine.StartHostTask(host, async () =>
            {
                while (!linkedToken.IsCancellationRequested && !exhausted)
                {
                    var (hasItem, item) = await TryMoveNextSerializedAsync();
                    if (!hasItem)
                    {
                        break;
                    }

                    try
                    {
                        await body(item, linkedToken);
                    }
                    catch (OperationCanceledException) when (linkedToken.IsCancellationRequested)
                    {
                        engine.RecordTrace(host?.Name, "parallel", "ForEachAsync worker cancelled");
                        break;
                    }
                    catch (Exception ex)
                    {
                        firstFailure ??= ex;
                        if (!linkedCts.IsCancellationRequested)
                        {
                            SimEngine.CompleteDeterministically(linkedCts.Cancel);
                        }

                        throw;
                    }

                    await engine.YieldAsync(host);
                }
            });
        }

        await WaitForWorkersAsync(workers, firstFailure, externalToken);
    }

    private static async Task WaitForWorkersAsync(Task[] workers, Exception? firstFailure, CancellationToken externalToken)
    {
        Exception? workerException = null;
        foreach (var worker in workers)
        {
            try
            {
                await worker;
            }
            catch (Exception ex)
            {
                workerException ??= ex;
            }
        }

        if (firstFailure is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(firstFailure).Throw();
        }

        if (workerException is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(workerException).Throw();
        }

        externalToken.ThrowIfCancellationRequested();
    }
}
