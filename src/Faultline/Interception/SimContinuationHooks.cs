using System.Runtime.CompilerServices;

namespace Faultline.Interception;

/// <summary>
/// Interception targets for <see cref="Task.ContinueWith(Action{Task})"/> and
/// <see cref="Task{TResult}.ContinueWith(Action{Task{TResult}})"/> overloads, routing continuations
/// onto <see cref="SimEngine.TaskScheduler"/> instead of the real <see cref="ThreadPool"/>.
/// </summary>
public static class SimContinuationHooks
{
    public static YieldAwaitable Yield()
    {
        if (SimContext.CurrentEngine is { } engine)
        {
            var expected = SimContext.CurrentHost?.SyncContext ?? engine.SyncContext;
            if (!ReferenceEquals(SynchronizationContext.Current, expected))
            {
                SynchronizationContext.SetSynchronizationContext(expected);
            }
        }

        return Task.Yield();
    }

    public static Task ContinueWith(Task task, Action<Task> continuationAction)
    {
        ArgumentNullException.ThrowIfNull(task);
        return SimContext.CurrentEngine is { } engine
            ? task.ContinueWith(continuationAction, CancellationToken.None, TaskContinuationOptions.None, engine.TaskScheduler)
            : task.ContinueWith(continuationAction);
    }

    public static Task ContinueWith(Task task, Action<Task> continuationAction, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(task);
        return SimContext.CurrentEngine is { } engine
            ? task.ContinueWith(continuationAction, cancellationToken, TaskContinuationOptions.None, engine.TaskScheduler)
            : task.ContinueWith(continuationAction, cancellationToken);
    }

    public static Task ContinueWith(Task task, Action<Task> continuationAction, TaskContinuationOptions continuationOptions)
    {
        ArgumentNullException.ThrowIfNull(task);
        return SimContext.CurrentEngine is { } engine
            ? task.ContinueWith(continuationAction, CancellationToken.None, SanitizeOptions(continuationOptions), engine.TaskScheduler)
            : task.ContinueWith(continuationAction, continuationOptions);
    }

    public static Task ContinueWith(Task task, Action<Task> continuationAction, TaskScheduler scheduler)
    {
        ArgumentNullException.ThrowIfNull(task);
        return SimContext.CurrentEngine is { } engine
            ? task.ContinueWith(continuationAction, CancellationToken.None, TaskContinuationOptions.None, ResolveScheduler(engine, scheduler))
            : task.ContinueWith(continuationAction, scheduler);
    }

#pragma warning disable CA1068 // Must match System.Threading.Tasks.Task.ContinueWith BCL parameter order for IL rewriting
    public static Task ContinueWith(
        Task task,
        Action<Task> continuationAction,
        CancellationToken cancellationToken,
        TaskContinuationOptions continuationOptions,
        TaskScheduler scheduler)
    {
        ArgumentNullException.ThrowIfNull(task);
        return SimContext.CurrentEngine is { } engine
            ? task.ContinueWith(continuationAction, cancellationToken, SanitizeOptions(continuationOptions), ResolveScheduler(engine, scheduler))
            : task.ContinueWith(continuationAction, cancellationToken, continuationOptions, scheduler);
    }
#pragma warning restore CA1068

    public static Task<TResult> ContinueWith<TResult>(Task task, Func<Task, TResult> continuationFunction)
    {
        ArgumentNullException.ThrowIfNull(task);
        return SimContext.CurrentEngine is { } engine
            ? task.ContinueWith(continuationFunction, CancellationToken.None, TaskContinuationOptions.None, engine.TaskScheduler)
            : task.ContinueWith(continuationFunction);
    }

    public static Task<TResult> ContinueWith<TResult>(Task task, Func<Task, TResult> continuationFunction, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(task);
        return SimContext.CurrentEngine is { } engine
            ? task.ContinueWith(continuationFunction, cancellationToken, TaskContinuationOptions.None, engine.TaskScheduler)
            : task.ContinueWith(continuationFunction, cancellationToken);
    }

    public static Task<TResult> ContinueWith<TResult>(Task task, Func<Task, TResult> continuationFunction, TaskContinuationOptions continuationOptions)
    {
        ArgumentNullException.ThrowIfNull(task);
        return SimContext.CurrentEngine is { } engine
            ? task.ContinueWith(continuationFunction, CancellationToken.None, SanitizeOptions(continuationOptions), engine.TaskScheduler)
            : task.ContinueWith(continuationFunction, continuationOptions);
    }

    public static Task<TResult> ContinueWith<TResult>(Task task, Func<Task, TResult> continuationFunction, TaskScheduler scheduler)
    {
        ArgumentNullException.ThrowIfNull(task);
        return SimContext.CurrentEngine is { } engine
            ? task.ContinueWith(continuationFunction, CancellationToken.None, TaskContinuationOptions.None, ResolveScheduler(engine, scheduler))
            : task.ContinueWith(continuationFunction, scheduler);
    }

#pragma warning disable CA1068 // Must match System.Threading.Tasks.Task.ContinueWith BCL parameter order for IL rewriting
    public static Task<TResult> ContinueWith<TResult>(
        Task task,
        Func<Task, TResult> continuationFunction,
        CancellationToken cancellationToken,
        TaskContinuationOptions continuationOptions,
        TaskScheduler scheduler)
    {
        ArgumentNullException.ThrowIfNull(task);
        return SimContext.CurrentEngine is { } engine
            ? task.ContinueWith(continuationFunction, cancellationToken, SanitizeOptions(continuationOptions), ResolveScheduler(engine, scheduler))
            : task.ContinueWith(continuationFunction, cancellationToken, continuationOptions, scheduler);
    }
#pragma warning restore CA1068

    public static Task ContinueWith<TResult>(Task<TResult> task, Action<Task<TResult>> continuationAction)
    {
        ArgumentNullException.ThrowIfNull(task);
        return SimContext.CurrentEngine is { } engine
            ? task.ContinueWith(continuationAction, CancellationToken.None, TaskContinuationOptions.None, engine.TaskScheduler)
            : task.ContinueWith(continuationAction);
    }

    public static Task ContinueWith<TResult>(Task<TResult> task, Action<Task<TResult>> continuationAction, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(task);
        return SimContext.CurrentEngine is { } engine
            ? task.ContinueWith(continuationAction, cancellationToken, TaskContinuationOptions.None, engine.TaskScheduler)
            : task.ContinueWith(continuationAction, cancellationToken);
    }

    public static Task ContinueWith<TResult>(Task<TResult> task, Action<Task<TResult>> continuationAction, TaskContinuationOptions continuationOptions)
    {
        ArgumentNullException.ThrowIfNull(task);
        return SimContext.CurrentEngine is { } engine
            ? task.ContinueWith(continuationAction, CancellationToken.None, SanitizeOptions(continuationOptions), engine.TaskScheduler)
            : task.ContinueWith(continuationAction, continuationOptions);
    }

    public static Task ContinueWith<TResult>(Task<TResult> task, Action<Task<TResult>> continuationAction, TaskScheduler scheduler)
    {
        ArgumentNullException.ThrowIfNull(task);
        return SimContext.CurrentEngine is { } engine
            ? task.ContinueWith(continuationAction, CancellationToken.None, TaskContinuationOptions.None, ResolveScheduler(engine, scheduler))
            : task.ContinueWith(continuationAction, scheduler);
    }

#pragma warning disable CA1068 // Must match System.Threading.Tasks.Task<T>.ContinueWith BCL parameter order for IL rewriting
    public static Task ContinueWith<TResult>(
        Task<TResult> task,
        Action<Task<TResult>> continuationAction,
        CancellationToken cancellationToken,
        TaskContinuationOptions continuationOptions,
        TaskScheduler scheduler)
    {
        ArgumentNullException.ThrowIfNull(task);
        return SimContext.CurrentEngine is { } engine
            ? task.ContinueWith(continuationAction, cancellationToken, SanitizeOptions(continuationOptions), ResolveScheduler(engine, scheduler))
            : task.ContinueWith(continuationAction, cancellationToken, continuationOptions, scheduler);
    }

    public static Task<TNewResult> ContinueWith<TResult, TNewResult>(
        Task<TResult> task,
        Func<Task<TResult>, TNewResult> continuationFunction)
    {
        ArgumentNullException.ThrowIfNull(task);
        return SimContext.CurrentEngine is { } engine
            ? task.ContinueWith(continuationFunction, CancellationToken.None, TaskContinuationOptions.None, engine.TaskScheduler)
            : task.ContinueWith(continuationFunction);
    }

    public static Task<TNewResult> ContinueWith<TResult, TNewResult>(
        Task<TResult> task,
        Func<Task<TResult>, TNewResult> continuationFunction,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(task);
        return SimContext.CurrentEngine is { } engine
            ? task.ContinueWith(continuationFunction, cancellationToken, TaskContinuationOptions.None, engine.TaskScheduler)
            : task.ContinueWith(continuationFunction, cancellationToken);
    }

    public static Task<TNewResult> ContinueWith<TResult, TNewResult>(
        Task<TResult> task,
        Func<Task<TResult>, TNewResult> continuationFunction,
        TaskContinuationOptions continuationOptions)
    {
        ArgumentNullException.ThrowIfNull(task);
        return SimContext.CurrentEngine is { } engine
            ? task.ContinueWith(continuationFunction, CancellationToken.None, SanitizeOptions(continuationOptions), engine.TaskScheduler)
            : task.ContinueWith(continuationFunction, continuationOptions);
    }

    public static Task<TNewResult> ContinueWith<TResult, TNewResult>(
        Task<TResult> task,
        Func<Task<TResult>, TNewResult> continuationFunction,
        TaskScheduler scheduler)
    {
        ArgumentNullException.ThrowIfNull(task);
        return SimContext.CurrentEngine is { } engine
            ? task.ContinueWith(continuationFunction, CancellationToken.None, TaskContinuationOptions.None, ResolveScheduler(engine, scheduler))
            : task.ContinueWith(continuationFunction, scheduler);
    }

    public static Task<TNewResult> ContinueWith<TResult, TNewResult>(
        Task<TResult> task,
        Func<Task<TResult>, TNewResult> continuationFunction,
        CancellationToken cancellationToken,
        TaskContinuationOptions continuationOptions,
        TaskScheduler scheduler)
    {
        ArgumentNullException.ThrowIfNull(task);
        return SimContext.CurrentEngine is { } engine
            ? task.ContinueWith(continuationFunction, cancellationToken, SanitizeOptions(continuationOptions), ResolveScheduler(engine, scheduler))
            : task.ContinueWith(continuationFunction, cancellationToken, continuationOptions, scheduler);
    }
#pragma warning restore CA1068

    internal static TaskContinuationOptions SanitizeOptions(TaskContinuationOptions options)
        => options & ~TaskContinuationOptions.LongRunning;

    internal static TaskScheduler ResolveScheduler(SimEngine engine, TaskScheduler scheduler)
    {
        ArgumentNullException.ThrowIfNull(scheduler);
        return ReferenceEquals(scheduler, TaskScheduler.Default)
            ? engine.TaskScheduler
            : scheduler;
    }
}
