namespace Faultline;

/// <summary>
/// Represents a virtual node/host executing inside a <see cref="SimWorld"/>,
/// with its own virtual clock, deterministic PRNG, and crash/restart lifecycle.
/// </summary>
public sealed class SimHost : IDisposable
{
    private readonly SimEngine _engine;
    private readonly Func<SimHost, Task>? _entrypoint;
    private CancellationTokenSource _shutdownCts = new();
    private Task? _runningTask;
    private bool _disposed;

    internal SimHost(SimEngine engine, int hostId, string name, Func<SimHost, Task>? entrypoint, TimeSpan clockOffset)
    {
        _engine = engine;
        HostId = hostId;
        Name = name;
        _entrypoint = entrypoint;
        Clock = new SimClock(engine, this, clockOffset);
        Random = engine.Random.Fork();
    }

    public int HostId { get; }

    public string Name { get; }

    public SimClock Clock { get; }

    public SimRandom Random { get; }

    public bool IsRunning { get; private set; }

    public CancellationToken ShutdownToken => _shutdownCts.Token;

    public Task DelayAsync(TimeSpan delay, CancellationToken cancellationToken = default)
    {
        if (cancellationToken.CanBeCanceled)
        {
            var linked = CancellationTokenSource.CreateLinkedTokenSource(ShutdownToken, cancellationToken);
            var task = _engine.DelayAsync(delay, this, linked.Token);
            _ = task.ContinueWith(_ => linked.Dispose(), _engine.TaskScheduler);
            return task;
        }

        return _engine.DelayAsync(delay, this, ShutdownToken);
    }

    public Task YieldAsync() => _engine.YieldAsync(this);

    public Task RunTaskAsync(Func<Task> action) => _engine.StartHostTask(this, action);

    public Task<T> RunTaskAsync<T>(Func<Task<T>> action) => _engine.StartHostTask(this, action);

    /// <summary>
    /// Simulates an abrupt host crash by cancelling its shutdown token.
    /// </summary>
    public void Crash()
    {
        if (!IsRunning)
        {
            return;
        }

        IsRunning = false;
        _shutdownCts.Cancel();
    }

    /// <summary>
    /// Restarts a crashed host with a fresh shutdown token and re-invokes its registered entrypoint.
    /// </summary>
    public void Restart()
    {
        if (IsRunning)
        {
            throw new InvalidOperationException($"Host '{Name}' is already running.");
        }

        if (_entrypoint is null)
        {
            throw new InvalidOperationException($"Host '{Name}' has no entrypoint to restart.");
        }

        _shutdownCts.Dispose();
        _shutdownCts = new CancellationTokenSource();
        Start();
    }

    internal void Start()
    {
        if (_entrypoint is null)
        {
            IsRunning = true;
            return;
        }

        IsRunning = true;
        _runningTask = _engine.StartHostTask(this, async () =>
        {
            try
            {
                await _entrypoint(this);
            }
            catch (OperationCanceledException) when (_shutdownCts.IsCancellationRequested)
            {
                // Expected on host crash/shutdown.
            }
            finally
            {
                IsRunning = false;
            }
        });
    }

    internal Task? RunningTask => _runningTask;

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        IsRunning = false;
        _shutdownCts.Dispose();
    }
}
