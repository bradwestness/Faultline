using System.Runtime.CompilerServices;

namespace Faultline.Interception;

/// <summary>
/// Interception targets for state-passing <see cref="Task.ContinueWith(Action{Task, object?}, object?)"/>
/// and <see cref="Task{TResult}.ContinueWith(Action{Task{TResult}, object?}, object?)"/> overloads,
/// generic <see cref="TaskFactory{TResult}.StartNew(Func{TResult})"/> overloads, and
/// <see cref="ConfiguredCancelableAsyncEnumerable{T}.ConfigureAwait(bool)"/>.
/// </summary>
public static class SimContinuationStateHooks
{
    public static ConfiguredCancelableAsyncEnumerable<T> ConfigureAwait<T>(
        in ConfiguredCancelableAsyncEnumerable<T> source,
        bool continueOnCapturedContext)
        => source.ConfigureAwait(SimContext.IsSimulating || continueOnCapturedContext);

    public static Task ContinueWith(Task task, Action<Task, object?> continuationAction, object? state)
    {
        ArgumentNullException.ThrowIfNull(task);
        return SimContext.CurrentEngine is { } engine
            ? task.ContinueWith(continuationAction, state, CancellationToken.None, TaskContinuationOptions.None, engine.TaskScheduler)
            : task.ContinueWith(continuationAction, state);
    }

    public static Task ContinueWith(Task task, Action<Task, object?> continuationAction, object? state, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(task);
        return SimContext.CurrentEngine is { } engine
            ? task.ContinueWith(continuationAction, state, cancellationToken, TaskContinuationOptions.None, engine.TaskScheduler)
            : task.ContinueWith(continuationAction, state, cancellationToken);
    }

    public static Task ContinueWith(Task task, Action<Task, object?> continuationAction, object? state, TaskContinuationOptions continuationOptions)
    {
        ArgumentNullException.ThrowIfNull(task);
        return SimContext.CurrentEngine is { } engine
            ? task.ContinueWith(continuationAction, state, CancellationToken.None, SimContinuationHooks.SanitizeOptions(continuationOptions), engine.TaskScheduler)
            : task.ContinueWith(continuationAction, state, continuationOptions);
    }

    public static Task ContinueWith(Task task, Action<Task, object?> continuationAction, object? state, TaskScheduler scheduler)
    {
        ArgumentNullException.ThrowIfNull(task);
        return SimContext.CurrentEngine is { } engine
            ? task.ContinueWith(continuationAction, state, CancellationToken.None, TaskContinuationOptions.None, SimContinuationHooks.ResolveScheduler(engine, scheduler))
            : task.ContinueWith(continuationAction, state, scheduler);
    }

#pragma warning disable CA1068 // Must match System.Threading.Tasks.Task.ContinueWith BCL parameter order for IL rewriting
    public static Task ContinueWith(
        Task task,
        Action<Task, object?> continuationAction,
        object? state,
        CancellationToken cancellationToken,
        TaskContinuationOptions continuationOptions,
        TaskScheduler scheduler)
    {
        ArgumentNullException.ThrowIfNull(task);
        return SimContext.CurrentEngine is { } engine
            ? task.ContinueWith(continuationAction, state, cancellationToken, SimContinuationHooks.SanitizeOptions(continuationOptions), SimContinuationHooks.ResolveScheduler(engine, scheduler))
            : task.ContinueWith(continuationAction, state, cancellationToken, continuationOptions, scheduler);
    }

    public static Task<TResult> ContinueWith<TResult>(Task task, Func<Task, object?, TResult> continuationFunction, object? state)
    {
        ArgumentNullException.ThrowIfNull(task);
        return SimContext.CurrentEngine is { } engine
            ? task.ContinueWith(continuationFunction, state, CancellationToken.None, TaskContinuationOptions.None, engine.TaskScheduler)
            : task.ContinueWith(continuationFunction, state);
    }

    public static Task<TResult> ContinueWith<TResult>(Task task, Func<Task, object?, TResult> continuationFunction, object? state, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(task);
        return SimContext.CurrentEngine is { } engine
            ? task.ContinueWith(continuationFunction, state, cancellationToken, TaskContinuationOptions.None, engine.TaskScheduler)
            : task.ContinueWith(continuationFunction, state, cancellationToken);
    }

    public static Task<TResult> ContinueWith<TResult>(Task task, Func<Task, object?, TResult> continuationFunction, object? state, TaskContinuationOptions continuationOptions)
    {
        ArgumentNullException.ThrowIfNull(task);
        return SimContext.CurrentEngine is { } engine
            ? task.ContinueWith(continuationFunction, state, CancellationToken.None, SimContinuationHooks.SanitizeOptions(continuationOptions), engine.TaskScheduler)
            : task.ContinueWith(continuationFunction, state, continuationOptions);
    }

    public static Task<TResult> ContinueWith<TResult>(Task task, Func<Task, object?, TResult> continuationFunction, object? state, TaskScheduler scheduler)
    {
        ArgumentNullException.ThrowIfNull(task);
        return SimContext.CurrentEngine is { } engine
            ? task.ContinueWith(continuationFunction, state, CancellationToken.None, TaskContinuationOptions.None, SimContinuationHooks.ResolveScheduler(engine, scheduler))
            : task.ContinueWith(continuationFunction, state, scheduler);
    }

    public static Task<TResult> ContinueWith<TResult>(
        Task task,
        Func<Task, object?, TResult> continuationFunction,
        object? state,
        CancellationToken cancellationToken,
        TaskContinuationOptions continuationOptions,
        TaskScheduler scheduler)
    {
        ArgumentNullException.ThrowIfNull(task);
        return SimContext.CurrentEngine is { } engine
            ? task.ContinueWith(continuationFunction, state, cancellationToken, SimContinuationHooks.SanitizeOptions(continuationOptions), SimContinuationHooks.ResolveScheduler(engine, scheduler))
            : task.ContinueWith(continuationFunction, state, cancellationToken, continuationOptions, scheduler);
    }

    public static Task ContinueWith<TResult>(Task<TResult> task, Action<Task<TResult>, object?> continuationAction, object? state)
    {
        ArgumentNullException.ThrowIfNull(task);
        return SimContext.CurrentEngine is { } engine
            ? task.ContinueWith(continuationAction, state, CancellationToken.None, TaskContinuationOptions.None, engine.TaskScheduler)
            : task.ContinueWith(continuationAction, state);
    }

    public static Task ContinueWith<TResult>(Task<TResult> task, Action<Task<TResult>, object?> continuationAction, object? state, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(task);
        return SimContext.CurrentEngine is { } engine
            ? task.ContinueWith(continuationAction, state, cancellationToken, TaskContinuationOptions.None, engine.TaskScheduler)
            : task.ContinueWith(continuationAction, state, cancellationToken);
    }

    public static Task ContinueWith<TResult>(Task<TResult> task, Action<Task<TResult>, object?> continuationAction, object? state, TaskContinuationOptions continuationOptions)
    {
        ArgumentNullException.ThrowIfNull(task);
        return SimContext.CurrentEngine is { } engine
            ? task.ContinueWith(continuationAction, state, CancellationToken.None, SimContinuationHooks.SanitizeOptions(continuationOptions), engine.TaskScheduler)
            : task.ContinueWith(continuationAction, state, continuationOptions);
    }

    public static Task ContinueWith<TResult>(Task<TResult> task, Action<Task<TResult>, object?> continuationAction, object? state, TaskScheduler scheduler)
    {
        ArgumentNullException.ThrowIfNull(task);
        return SimContext.CurrentEngine is { } engine
            ? task.ContinueWith(continuationAction, state, CancellationToken.None, TaskContinuationOptions.None, SimContinuationHooks.ResolveScheduler(engine, scheduler))
            : task.ContinueWith(continuationAction, state, scheduler);
    }

    public static Task ContinueWith<TResult>(
        Task<TResult> task,
        Action<Task<TResult>, object?> continuationAction,
        object? state,
        CancellationToken cancellationToken,
        TaskContinuationOptions continuationOptions,
        TaskScheduler scheduler)
    {
        ArgumentNullException.ThrowIfNull(task);
        return SimContext.CurrentEngine is { } engine
            ? task.ContinueWith(continuationAction, state, cancellationToken, SimContinuationHooks.SanitizeOptions(continuationOptions), SimContinuationHooks.ResolveScheduler(engine, scheduler))
            : task.ContinueWith(continuationAction, state, cancellationToken, continuationOptions, scheduler);
    }

    public static Task<TNewResult> ContinueWith<TResult, TNewResult>(
        Task<TResult> task,
        Func<Task<TResult>, object?, TNewResult> continuationFunction,
        object? state)
    {
        ArgumentNullException.ThrowIfNull(task);
        return SimContext.CurrentEngine is { } engine
            ? task.ContinueWith(continuationFunction, state, CancellationToken.None, TaskContinuationOptions.None, engine.TaskScheduler)
            : task.ContinueWith(continuationFunction, state);
    }

    public static Task<TNewResult> ContinueWith<TResult, TNewResult>(
        Task<TResult> task,
        Func<Task<TResult>, object?, TNewResult> continuationFunction,
        object? state,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(task);
        return SimContext.CurrentEngine is { } engine
            ? task.ContinueWith(continuationFunction, state, cancellationToken, TaskContinuationOptions.None, engine.TaskScheduler)
            : task.ContinueWith(continuationFunction, state, cancellationToken);
    }

    public static Task<TNewResult> ContinueWith<TResult, TNewResult>(
        Task<TResult> task,
        Func<Task<TResult>, object?, TNewResult> continuationFunction,
        object? state,
        TaskContinuationOptions continuationOptions)
    {
        ArgumentNullException.ThrowIfNull(task);
        return SimContext.CurrentEngine is { } engine
            ? task.ContinueWith(continuationFunction, state, CancellationToken.None, SimContinuationHooks.SanitizeOptions(continuationOptions), engine.TaskScheduler)
            : task.ContinueWith(continuationFunction, state, continuationOptions);
    }

    public static Task<TNewResult> ContinueWith<TResult, TNewResult>(
        Task<TResult> task,
        Func<Task<TResult>, object?, TNewResult> continuationFunction,
        object? state,
        TaskScheduler scheduler)
    {
        ArgumentNullException.ThrowIfNull(task);
        return SimContext.CurrentEngine is { } engine
            ? task.ContinueWith(continuationFunction, state, CancellationToken.None, TaskContinuationOptions.None, SimContinuationHooks.ResolveScheduler(engine, scheduler))
            : task.ContinueWith(continuationFunction, state, scheduler);
    }

    public static Task<TNewResult> ContinueWith<TResult, TNewResult>(
        Task<TResult> task,
        Func<Task<TResult>, object?, TNewResult> continuationFunction,
        object? state,
        CancellationToken cancellationToken,
        TaskContinuationOptions continuationOptions,
        TaskScheduler scheduler)
    {
        ArgumentNullException.ThrowIfNull(task);
        return SimContext.CurrentEngine is { } engine
            ? task.ContinueWith(continuationFunction, state, cancellationToken, SimContinuationHooks.SanitizeOptions(continuationOptions), SimContinuationHooks.ResolveScheduler(engine, scheduler))
            : task.ContinueWith(continuationFunction, state, cancellationToken, continuationOptions, scheduler);
    }

    public static Task<TResult> StartNew<TResult>(TaskFactory<TResult> factory, Func<TResult> function)
    {
        ArgumentNullException.ThrowIfNull(factory);
        return SimContext.CurrentEngine is { } engine
            ? factory.StartNew(function, factory.CancellationToken, SanitizeFactoryOptions(factory.CreationOptions), ResolveFactoryScheduler(engine, factory))
            : factory.StartNew(function);
    }

    public static Task<TResult> StartNew<TResult>(TaskFactory<TResult> factory, Func<TResult> function, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(factory);
        return SimContext.CurrentEngine is { } engine
            ? factory.StartNew(function, cancellationToken, SanitizeFactoryOptions(factory.CreationOptions), ResolveFactoryScheduler(engine, factory))
            : factory.StartNew(function, cancellationToken);
    }

    public static Task<TResult> StartNew<TResult>(TaskFactory<TResult> factory, Func<TResult> function, TaskCreationOptions creationOptions)
    {
        ArgumentNullException.ThrowIfNull(factory);
        return SimContext.CurrentEngine is { } engine
            ? factory.StartNew(function, factory.CancellationToken, SanitizeFactoryOptions(creationOptions), ResolveFactoryScheduler(engine, factory))
            : factory.StartNew(function, creationOptions);
    }

    public static Task<TResult> StartNew<TResult>(
        TaskFactory<TResult> factory,
        Func<TResult> function,
        CancellationToken cancellationToken,
        TaskCreationOptions creationOptions,
        TaskScheduler scheduler)
    {
        ArgumentNullException.ThrowIfNull(factory);
        return SimContext.CurrentEngine is { } engine
            ? factory.StartNew(function, cancellationToken, SanitizeFactoryOptions(creationOptions), SimContinuationHooks.ResolveScheduler(engine, scheduler))
            : factory.StartNew(function, cancellationToken, creationOptions, scheduler);
    }

    public static Task<TResult> StartNew<TResult>(TaskFactory<TResult> factory, Func<object?, TResult> function, object? state)
    {
        ArgumentNullException.ThrowIfNull(factory);
        return SimContext.CurrentEngine is { } engine
            ? factory.StartNew(function, state, factory.CancellationToken, SanitizeFactoryOptions(factory.CreationOptions), ResolveFactoryScheduler(engine, factory))
            : factory.StartNew(function, state);
    }

    public static Task<TResult> StartNew<TResult>(TaskFactory<TResult> factory, Func<object?, TResult> function, object? state, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(factory);
        return SimContext.CurrentEngine is { } engine
            ? factory.StartNew(function, state, cancellationToken, SanitizeFactoryOptions(factory.CreationOptions), ResolveFactoryScheduler(engine, factory))
            : factory.StartNew(function, state, cancellationToken);
    }

    public static Task<TResult> StartNew<TResult>(TaskFactory<TResult> factory, Func<object?, TResult> function, object? state, TaskCreationOptions creationOptions)
    {
        ArgumentNullException.ThrowIfNull(factory);
        return SimContext.CurrentEngine is { } engine
            ? factory.StartNew(function, state, factory.CancellationToken, SanitizeFactoryOptions(creationOptions), ResolveFactoryScheduler(engine, factory))
            : factory.StartNew(function, state, creationOptions);
    }

    public static Task<TResult> StartNew<TResult>(
        TaskFactory<TResult> factory,
        Func<object?, TResult> function,
        object? state,
        CancellationToken cancellationToken,
        TaskCreationOptions creationOptions,
        TaskScheduler scheduler)
    {
        ArgumentNullException.ThrowIfNull(factory);
        return SimContext.CurrentEngine is { } engine
            ? factory.StartNew(function, state, cancellationToken, SanitizeFactoryOptions(creationOptions), SimContinuationHooks.ResolveScheduler(engine, scheduler))
            : factory.StartNew(function, state, cancellationToken, creationOptions, scheduler);
    }
#pragma warning restore CA1068

    private static TaskCreationOptions SanitizeFactoryOptions(TaskCreationOptions options)
        => options & ~(TaskCreationOptions.LongRunning | TaskCreationOptions.RunContinuationsAsynchronously);

    private static TaskScheduler ResolveFactoryScheduler<TResult>(SimEngine engine, TaskFactory<TResult> factory)
        => factory.Scheduler is null || ReferenceEquals(factory.Scheduler, TaskScheduler.Default)
            ? engine.TaskScheduler
            : factory.Scheduler;
}
