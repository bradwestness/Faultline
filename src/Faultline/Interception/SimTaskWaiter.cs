namespace Faultline.Interception;

/// <summary>
/// Deterministic single-threaded implementation of <see cref="Task.WaitAsync(CancellationToken)"/> and
/// timeout/<see cref="TimeProvider"/> overloads inside a Faultline simulation.
/// Avoids BCL <c>CancellationPromise</c>'s <see cref="TaskCreationOptions.RunContinuationsAsynchronously"/>
/// so continuations (including <see cref="Task.WhenAll(IEnumerable{Task})"/> and .NET 11 runtime-async)
/// never escape to the real <see cref="ThreadPool"/>.
/// </summary>
internal static class SimTaskWaiter
{
    public static Task WaitAsync(Task task, TimeSpan timeout, TimeProvider? timeProvider, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(task);
        ValidateTimeout(timeout);

        if (SimContext.CurrentEngine is not { } engine)
        {
            return PassThrough(task, timeout, timeProvider, cancellationToken);
        }

        var hasTimeout = timeout != Timeout.InfiniteTimeSpan;
        if (task.IsCompleted || (!hasTimeout && !cancellationToken.CanBeCanceled))
        {
            return task;
        }

        if (cancellationToken.IsCancellationRequested)
        {
            return Task.FromCanceled(cancellationToken);
        }

        if (hasTimeout && timeout == TimeSpan.Zero)
        {
            return Task.FromException(new TimeoutException());
        }

        var tcs = new TaskCompletionSource();
        var completed = false;
        ITimer? timer = null;
        CancellationTokenRegistration ctr = default;

        void Cleanup()
        {
            timer?.Dispose();
            timer = null;
            ctr.Dispose();
        }

        _ = task.ContinueWith(
            completedTask =>
            {
                if (completed)
                {
                    return;
                }

                completed = true;
                Cleanup();
                SimEngine.CompleteDeterministically(() => Propagate(completedTask, tcs));
            },
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            engine.TaskScheduler);

        if (hasTimeout)
        {
            var effectiveProvider = ResolveProvider(timeProvider);
            timer = effectiveProvider.CreateTimer(
                _ =>
                {
                    if (completed)
                    {
                        return;
                    }

                    completed = true;
                    Cleanup();
                    SimEngine.CompleteDeterministically(() => tcs.TrySetException(new TimeoutException()));
                },
                state: null,
                timeout,
                Timeout.InfiniteTimeSpan);
        }

        if (cancellationToken.CanBeCanceled)
        {
            ctr = cancellationToken.Register(() =>
            {
                if (completed)
                {
                    return;
                }

                completed = true;
                timer?.Dispose();
                timer = null;
                SimEngine.CompleteDeterministically(() => tcs.TrySetCanceled(cancellationToken));
            });
        }

        return tcs.Task;
    }

    public static Task<TResult> WaitAsync<TResult>(Task<TResult> task, TimeSpan timeout, TimeProvider? timeProvider, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(task);
        ValidateTimeout(timeout);

        if (SimContext.CurrentEngine is not { } engine)
        {
            return PassThrough(task, timeout, timeProvider, cancellationToken);
        }

        var hasTimeout = timeout != Timeout.InfiniteTimeSpan;
        if (task.IsCompleted || (!hasTimeout && !cancellationToken.CanBeCanceled))
        {
            return task;
        }

        if (cancellationToken.IsCancellationRequested)
        {
            return Task.FromCanceled<TResult>(cancellationToken);
        }

        if (hasTimeout && timeout == TimeSpan.Zero)
        {
            return Task.FromException<TResult>(new TimeoutException());
        }

        var tcs = new TaskCompletionSource<TResult>();
        var completed = false;
        ITimer? timer = null;
        CancellationTokenRegistration ctr = default;

        void Cleanup()
        {
            timer?.Dispose();
            timer = null;
            ctr.Dispose();
        }

        _ = task.ContinueWith(
            completedTask =>
            {
                if (completed)
                {
                    return;
                }

                completed = true;
                Cleanup();
                SimEngine.CompleteDeterministically(() => Propagate(completedTask, tcs));
            },
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            engine.TaskScheduler);

        if (hasTimeout)
        {
            var effectiveProvider = ResolveProvider(timeProvider);
            timer = effectiveProvider.CreateTimer(
                _ =>
                {
                    if (completed)
                    {
                        return;
                    }

                    completed = true;
                    Cleanup();
                    SimEngine.CompleteDeterministically(() => tcs.TrySetException(new TimeoutException()));
                },
                state: null,
                timeout,
                Timeout.InfiniteTimeSpan);
        }

        if (cancellationToken.CanBeCanceled)
        {
            ctr = cancellationToken.Register(() =>
            {
                if (completed)
                {
                    return;
                }

                completed = true;
                timer?.Dispose();
                timer = null;
                SimEngine.CompleteDeterministically(() => tcs.TrySetCanceled(cancellationToken));
            });
        }

        return tcs.Task;
    }

    private static void ValidateTimeout(TimeSpan timeout)
    {
        if (timeout != Timeout.InfiniteTimeSpan && timeout < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(
                nameof(timeout),
                timeout,
                "The timeout must be non-negative or Timeout.InfiniteTimeSpan.");
        }
    }

    private static TimeProvider ResolveProvider(TimeProvider? timeProvider)
        => timeProvider is null || ReferenceEquals(timeProvider, TimeProvider.System)
            ? SimTimeHooks.GetSystemTimeProvider()
            : timeProvider;

    private static Task PassThrough(Task task, TimeSpan timeout, TimeProvider? timeProvider, CancellationToken cancellationToken)
        => timeProvider is not null
            ? task.WaitAsync(timeout, timeProvider, cancellationToken)
            : task.WaitAsync(timeout, cancellationToken);

    private static Task<TResult> PassThrough<TResult>(Task<TResult> task, TimeSpan timeout, TimeProvider? timeProvider, CancellationToken cancellationToken)
        => timeProvider is not null
            ? task.WaitAsync(timeout, timeProvider, cancellationToken)
            : task.WaitAsync(timeout, cancellationToken);

    private static void Propagate(Task source, TaskCompletionSource target)
    {
        if (source.IsFaulted)
        {
            if (source.Exception is { } ex)
            {
                target.TrySetException(ex.InnerExceptions);
            }
            else
            {
                target.TrySetException(new InvalidOperationException("Task faulted without exception."));
            }
        }
        else if (source.IsCanceled)
        {
            target.TrySetCanceled(ExtractCancellationToken(source));
        }
        else
        {
            target.TrySetResult();
        }
    }

    private static void Propagate<TResult>(Task<TResult> source, TaskCompletionSource<TResult> target)
    {
        if (source.IsFaulted)
        {
            if (source.Exception is { } ex)
            {
                target.TrySetException(ex.InnerExceptions);
            }
            else
            {
                target.TrySetException(new InvalidOperationException("Task faulted without exception."));
            }
        }
        else if (source.IsCanceled)
        {
            target.TrySetCanceled(ExtractCancellationToken(source));
        }
        else
        {
            target.TrySetResult(source.Result);
        }
    }

    private static CancellationToken ExtractCancellationToken(Task canceledTask)
    {
        try
        {
            canceledTask.GetAwaiter().GetResult();
        }
        catch (OperationCanceledException oce)
        {
            return oce.CancellationToken;
        }

        return CancellationToken.None;
    }
}
