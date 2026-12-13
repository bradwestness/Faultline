using System.Runtime.CompilerServices;

namespace Faultline.Interception;

/// <summary>
/// Deterministic single-threaded wait queue for <see cref="SemaphoreSlim"/> inside a Faultline simulation.
/// Prevents <see cref="SemaphoreSlim.Release()"/> from dispatching waiter completions via
/// <see cref="ThreadPool.UnsafeQueueUserWorkItem(IThreadPoolWorkItem, bool)"/> while keeping
/// the underlying semaphore's <see cref="SemaphoreSlim.CurrentCount"/> and max-count validation exact.
/// </summary>
internal static class SimSemaphoreCoordinator
{
    private static readonly TimeSpan MaxSemaphoreTimeout = TimeSpan.FromMilliseconds(int.MaxValue);
    private static readonly ConditionalWeakTable<SemaphoreSlim, SemaphoreWaitQueue> Queues = [];

    public static Task WaitVoidAsync(SemaphoreSlim semaphore, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(semaphore);

        if (SimContext.CurrentEngine is not { } engine)
        {
            return semaphore.WaitAsync(cancellationToken);
        }

        return WaitVirtualAsync(engine, semaphore, hasTimeout: false, Timeout.InfiniteTimeSpan, cancellationToken);
    }

    public static Task<bool> WaitBoolAsync(SemaphoreSlim semaphore, int millisecondsTimeout, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(semaphore);

        if (SimContext.CurrentEngine is not { } engine)
        {
            return semaphore.WaitAsync(millisecondsTimeout, cancellationToken);
        }

        ArgumentOutOfRangeException.ThrowIfLessThan(millisecondsTimeout, Timeout.Infinite);

        if (millisecondsTimeout == 0)
        {
            return TryAcquireImmediate(semaphore, cancellationToken);
        }

        return millisecondsTimeout == Timeout.Infinite
            ? WaitVirtualAsync(engine, semaphore, hasTimeout: false, Timeout.InfiniteTimeSpan, cancellationToken)
            : WaitVirtualAsync(engine, semaphore, hasTimeout: true, TimeSpan.FromMilliseconds(millisecondsTimeout), cancellationToken);
    }

    public static Task<bool> WaitBoolAsync(SemaphoreSlim semaphore, TimeSpan timeout, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(semaphore);

        if (SimContext.CurrentEngine is not { } engine)
        {
            return semaphore.WaitAsync(timeout, cancellationToken);
        }

        if (timeout != Timeout.InfiniteTimeSpan && (timeout < TimeSpan.Zero || timeout > MaxSemaphoreTimeout))
        {
            throw new ArgumentOutOfRangeException(
                nameof(timeout),
                timeout,
                "The timeout must represent a value between -1 and Int32.MaxValue milliseconds, inclusive.");
        }

        if (timeout == TimeSpan.Zero)
        {
            return TryAcquireImmediate(semaphore, cancellationToken);
        }

        return timeout == Timeout.InfiniteTimeSpan
            ? WaitVirtualAsync(engine, semaphore, hasTimeout: false, Timeout.InfiniteTimeSpan, cancellationToken)
            : WaitVirtualAsync(engine, semaphore, hasTimeout: true, timeout, cancellationToken);
    }

    public static int Release(SemaphoreSlim semaphore, int releaseCount)
    {
        ArgumentNullException.ThrowIfNull(semaphore);

        var previousCount = semaphore.Release(releaseCount);

        if (SimContext.CurrentEngine is { } engine)
        {
            engine.RecordResourceAccess(SimResourceKeys.ForSemaphore(engine.GetOrAssignObjectResourceId(semaphore)), isWrite: true);
            if (Queues.TryGetValue(semaphore, out var queue))
            {
                DrainQueue(semaphore, queue);
            }
        }

        return previousCount;
    }

    private static Task<bool> TryAcquireImmediate(SemaphoreSlim semaphore, CancellationToken cancellationToken)
    {
        if (SimContext.CurrentEngine is { } engine)
        {
            engine.RecordResourceAccess(SimResourceKeys.ForSemaphore(engine.GetOrAssignObjectResourceId(semaphore)), isWrite: true);
        }

        if (cancellationToken.IsCancellationRequested)
        {
            return Task.FromCanceled<bool>(cancellationToken);
        }

        if (Queues.TryGetValue(semaphore, out var existingQueue))
        {
            DrainQueue(semaphore, existingQueue);
            if (existingQueue.HasWaiters)
            {
                return Task.FromResult(false);
            }
        }

        return Task.FromResult(semaphore.Wait(0, cancellationToken));
    }

    private static Task<bool> WaitVirtualAsync(
        SimEngine engine,
        SemaphoreSlim semaphore,
        bool hasTimeout,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        var resourceKey = SimResourceKeys.ForSemaphore(engine.GetOrAssignObjectResourceId(semaphore));
        engine.RecordResourceAccess(resourceKey, isWrite: true);
        if (cancellationToken.IsCancellationRequested)
        {
            return Task.FromCanceled<bool>(cancellationToken);
        }

        if (Queues.TryGetValue(semaphore, out var existingQueue))
        {
            DrainQueue(semaphore, existingQueue);
        }

        if ((existingQueue is null || !existingQueue.HasWaiters) && semaphore.Wait(0, cancellationToken))
        {
            return Task.FromResult(true);
        }

        var queue = existingQueue ?? Queues.GetOrCreateValue(semaphore);
        var host = SimContext.CurrentHost;
        var tcs = new TaskCompletionSource<bool>();
        var waiter = new Waiter(engine, tcs);
        queue.Enqueue(waiter);
        queue.EnsureDrainerRegistered(semaphore, engine);

        if (hasTimeout)
        {
            waiter.TimerHandle = engine.ScheduleTimer(timeout, host, () =>
            {
                engine.RecordResourceAccess(resourceKey, isWrite: true);
                if (!queue.TryComplete(waiter))
                {
                    return;
                }

                waiter.TimerHandle = null;
                waiter.CancellationRegistration.Dispose();
                SimEngine.CompleteDeterministically(() => tcs.TrySetResult(false));
            });
        }

        if (cancellationToken.CanBeCanceled)
        {
            waiter.CancellationRegistration = cancellationToken.Register(() =>
            {
                engine.RecordResourceAccess(resourceKey, isWrite: true);
                if (!queue.TryComplete(waiter))
                {
                    return;
                }

                engine.CancelScheduledEvent(waiter.TimerHandle);
                waiter.TimerHandle = null;
                SimEngine.CompleteDeterministically(() => tcs.TrySetCanceled(cancellationToken));
            });
        }

        return tcs.Task;
    }

    private static bool DrainQueue(SemaphoreSlim semaphore, SemaphoreWaitQueue queue)
    {
        while (queue.Peek() is { } waiter)
        {
            bool acquired;
            try
            {
                acquired = semaphore.Wait(0);
            }
            catch (ObjectDisposedException)
            {
                return false;
            }

            if (!acquired)
            {
                return true;
            }

            if (!queue.TryComplete(waiter))
            {
                semaphore.Release();
                continue;
            }

            waiter.Engine.RecordResourceAccess(SimResourceKeys.ForSemaphore(waiter.Engine.GetOrAssignObjectResourceId(semaphore)), isWrite: true);
            waiter.Engine.CancelScheduledEvent(waiter.TimerHandle);
            waiter.TimerHandle = null;
            waiter.CancellationRegistration.Dispose();
            SimEngine.CompleteDeterministically(() => waiter.Tcs.TrySetResult(true));
        }

        return false;
    }

    private sealed class Waiter(SimEngine engine, TaskCompletionSource<bool> tcs)
    {
        public SimEngine Engine { get; } = engine;

        public TaskCompletionSource<bool> Tcs { get; } = tcs;

        public LinkedListNode<Waiter>? Node { get; set; }

        public SimEventHandle? TimerHandle { get; set; }

        public CancellationTokenRegistration CancellationRegistration { get; set; }

        public bool Completed { get; set; }
    }

    private sealed class SemaphoreWaitQueue
    {
        private readonly LinkedList<Waiter> _waiters = new();
        private SimEngine? _registeredEngine;

        public bool HasWaiters => _waiters.Count > 0;

        public void Enqueue(Waiter waiter)
        {
            waiter.Node = _waiters.AddLast(waiter);
        }

        public Waiter? Peek() => _waiters.First?.Value;

        public bool TryComplete(Waiter waiter)
        {
            if (waiter.Completed)
            {
                return false;
            }

            waiter.Completed = true;
            if (waiter.Node is { } node)
            {
                _waiters.Remove(node);
                waiter.Node = null;
            }

            return true;
        }

        public void EnsureDrainerRegistered(SemaphoreSlim semaphore, SimEngine engine)
        {
            if (ReferenceEquals(_registeredEngine, engine))
            {
                return;
            }

            _registeredEngine = engine;
            engine.RegisterWaiterDrainer(() =>
            {
                var hasRemaining = DrainQueue(semaphore, this);
                if (!hasRemaining && ReferenceEquals(_registeredEngine, engine))
                {
                    _registeredEngine = null;
                }

                return hasRemaining;
            });
        }
    }
}
