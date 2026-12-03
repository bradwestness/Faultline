using System.Runtime.CompilerServices;
using System.Threading.Channels;

namespace Faultline.Interception;

/// <summary>
/// Interception targets for <see cref="ChannelReader{T}"/> and <see cref="Task.WhenEach(IEnumerable{Task})"/>
/// that preserve <see cref="SynchronizationContext"/> so async stream continuations stay on
/// <see cref="SimEngine"/> instead of escaping to the real <see cref="ThreadPool"/>.
/// </summary>
public static class SimChannelHooks
{
    public static IAsyncEnumerable<T> ReadAllAsync<T>(ChannelReader<T> reader, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(reader);

        if (!SimContext.IsSimulating)
        {
            return reader.ReadAllAsync(cancellationToken);
        }

        return ReadAllSimulatedAsync(reader, cancellationToken);
    }

    public static IAsyncEnumerable<Task> WhenEach(IEnumerable<Task> tasks)
    {
        ArgumentNullException.ThrowIfNull(tasks);

        if (SimContext.CurrentEngine is not { } engine)
        {
            return Task.WhenEach(tasks);
        }

        return WhenEachSimulated(engine, tasks);
    }

    public static IAsyncEnumerable<Task> WhenEach(params Task[] tasks)
    {
        ArgumentNullException.ThrowIfNull(tasks);

        if (SimContext.CurrentEngine is not { } engine)
        {
            return Task.WhenEach(tasks);
        }

        return WhenEachSimulated(engine, tasks);
    }

    public static IAsyncEnumerable<Task> WhenEach(ReadOnlySpan<Task> tasks)
    {
        if (SimContext.CurrentEngine is not { } engine)
        {
            return Task.WhenEach(tasks);
        }

        return WhenEachSimulated(engine, tasks.ToArray());
    }

    public static IAsyncEnumerable<Task<TResult>> WhenEach<TResult>(IEnumerable<Task<TResult>> tasks)
    {
        ArgumentNullException.ThrowIfNull(tasks);

        if (SimContext.CurrentEngine is not { } engine)
        {
            return Task.WhenEach(tasks);
        }

        return WhenEachSimulated(engine, tasks);
    }

    public static IAsyncEnumerable<Task<TResult>> WhenEach<TResult>(params Task<TResult>[] tasks)
    {
        ArgumentNullException.ThrowIfNull(tasks);

        if (SimContext.CurrentEngine is not { } engine)
        {
            return Task.WhenEach(tasks);
        }

        return WhenEachSimulated(engine, tasks);
    }

    public static IAsyncEnumerable<Task<TResult>> WhenEach<TResult>(ReadOnlySpan<Task<TResult>> tasks)
    {
        if (SimContext.CurrentEngine is not { } engine)
        {
            return Task.WhenEach(tasks);
        }

        return WhenEachSimulated(engine, tasks.ToArray());
    }

    private static async IAsyncEnumerable<T> ReadAllSimulatedAsync<T>(
        ChannelReader<T> reader,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        while (await reader.WaitToReadAsync(cancellationToken))
        {
            while (reader.TryRead(out var item))
            {
                yield return item;
            }
        }
    }

    private static IAsyncEnumerable<Task> WhenEachSimulated(SimEngine engine, IEnumerable<Task> tasks)
    {
        var taskList = tasks is IReadOnlyCollection<Task> col ? col : tasks.ToList();
        var channel = Channel.CreateUnbounded<Task>(new UnboundedChannelOptions
        {
            SingleReader = true,
            AllowSynchronousContinuations = false,
        });

        var remaining = taskList.Count;
        if (remaining == 0)
        {
            channel.Writer.TryComplete();
            return ReadAllSimulatedAsync(channel.Reader);
        }

        foreach (var task in taskList)
        {
            ArgumentNullException.ThrowIfNull(task, nameof(tasks));
            _ = task.ContinueWith(
                completed =>
                {
                    channel.Writer.TryWrite(completed);
                    if (--remaining == 0)
                    {
                        channel.Writer.TryComplete();
                    }
                },
                CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,
                engine.TaskScheduler);
        }

        return ReadAllSimulatedAsync(channel.Reader);
    }

    private static IAsyncEnumerable<Task<TResult>> WhenEachSimulated<TResult>(SimEngine engine, IEnumerable<Task<TResult>> tasks)
    {
        var taskList = tasks is IReadOnlyCollection<Task<TResult>> col ? col : tasks.ToList();
        var channel = Channel.CreateUnbounded<Task<TResult>>(new UnboundedChannelOptions
        {
            SingleReader = true,
            AllowSynchronousContinuations = false,
        });

        var remaining = taskList.Count;
        if (remaining == 0)
        {
            channel.Writer.TryComplete();
            return ReadAllSimulatedAsync(channel.Reader);
        }

        foreach (var task in taskList)
        {
            ArgumentNullException.ThrowIfNull(task, nameof(tasks));
            _ = task.ContinueWith(
                completed =>
                {
                    channel.Writer.TryWrite(completed);
                    if (--remaining == 0)
                    {
                        channel.Writer.TryComplete();
                    }
                },
                CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,
                engine.TaskScheduler);
        }

        return ReadAllSimulatedAsync(channel.Reader);
    }
}
