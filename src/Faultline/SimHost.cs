using System.Net;
using Faultline.Network;
using Faultline.Storage;

namespace Faultline;

/// <summary>
/// Represents a virtual node/host executing inside a <see cref="SimWorld"/>,
/// with its own virtual clock, deterministic PRNG, virtual network endpoints, and crash/restart lifecycle.
/// </summary>
public sealed class SimHost : IDisposable
{
    private readonly SimEngine _engine;
    private readonly Func<SimHost, Task>? _entrypoint;
    private readonly List<SimStream> _activeStreams = [];
    private readonly List<SimListener> _activeListeners = [];
    private readonly List<SimUdpSocket> _activeUdpSockets = [];
    private readonly List<Task> _spawnedTasks = [];
    private HashSet<Task>? _observedTasks;
    private CancellationTokenSource _shutdownCts = new();
    private Task? _runningTask;
    private bool _crashed;
    private bool _disposed;

    internal SimHost(
        SimEngine engine,
        int hostId,
        string name,
        Func<SimHost, Task>? entrypoint,
        TimeSpan clockOffset,
        double clockDriftPpm = 0.0)
    {
        _engine = engine;
        HostId = hostId;
        Name = name;
        Address = CreateVirtualAddress(hostId);
        _entrypoint = entrypoint;
        Generation = 1;
        SyncContext = engine.CreateHostSyncContext(this, Generation);
        Clock = new SimClock(engine, this, clockOffset, clockDriftPpm);
        Random = engine.Random.Fork(engine, SimResourceKeys.ForHostRandom(hostId));
        FileSystem = new SimFileSystem(engine, this);
    }

    public int HostId { get; }

    public string Name { get; }

    /// <summary>
    /// Monotonically increasing host lifecycle generation, incremented on <see cref="Crash"/>
    /// and <see cref="Restart"/> so tasks and timers from prior generations are dropped.
    /// </summary>
    public int Generation { get; private set; }

    /// <summary>
    /// Deterministic virtual IPv4 address assigned to this host (e.g., <c>10.0.0.1</c>).
    /// </summary>
    public IPAddress Address { get; }

    private static IPAddress CreateVirtualAddress(int hostId)
    {
        var third = (hostId >> 8) & 0xFF;
        var fourth = hostId & 0xFF;
#pragma warning disable FE0415 // Masked to 0..255 above
        return new IPAddress([(byte)10, (byte)0, (byte)third, (byte)fourth]);
#pragma warning restore FE0415
    }

    public SimClock Clock { get; }

    public SimRandom Random { get; }

    public SimFileSystem FileSystem { get; }

    public bool IsRunning { get; private set; }

    public bool HasFaultedTask => GetUnhandledFaultTask() is not null;

    public Exception? FaultException => GetUnhandledFaultTask()?.Exception;

    public CancellationToken ShutdownToken => _shutdownCts.Token;

    internal SimSynchronizationContext SyncContext { get; private set; }

    internal bool IsCrashed => _crashed;

    internal bool IsCurrentGeneration(int generation) => !_crashed && Generation == generation;

    internal void ThrowIfStaleContext()
    {
        if (SimContext.CurrentHost == this && !IsCurrentGeneration(SimContext.CurrentHostGeneration))
        {
            throw new InvalidOperationException(
                $"Simulated host '{Name}' has crashed (stale generation {SimContext.CurrentHostGeneration}, current {Generation}).");
        }
    }

    internal void MarkTaskObserved(Task task)
    {
        _observedTasks ??= new HashSet<Task>(ReferenceEqualityComparer.Instance);
        _observedTasks.Add(task);
    }

    public SimListener Listen(int port)
        => (_engine.World ?? throw new InvalidOperationException("Host is not attached to a SimWorld."))
            .Network.Listen(this, port);

    public SimUdpSocket BindUdp(int port)
        => (_engine.World ?? throw new InvalidOperationException("Host is not attached to a SimWorld."))
            .Network.BindUdp(this, port);

    public Task<SimStream> ConnectAsync(string targetHostName, int port, CancellationToken cancellationToken = default)
        => (_engine.World ?? throw new InvalidOperationException("Host is not attached to a SimWorld."))
            .Network.ConnectAsync(this, targetHostName, port, cancellationToken);

    public Task DelayAsync(TimeSpan delay, CancellationToken cancellationToken = default)
    {
        ThrowIfStaleContext();

        if (cancellationToken.CanBeCanceled)
        {
            var linked = CancellationTokenSource.CreateLinkedTokenSource(ShutdownToken, cancellationToken);
            var task = _engine.DelayAsync(delay, this, linked.Token);
            _ = task.ContinueWith(_ => linked.Dispose(), _engine.TaskScheduler);
            return task;
        }

        return _engine.DelayAsync(delay, this, ShutdownToken);
    }

    public Task YieldAsync()
    {
        ThrowIfStaleContext();
        return _engine.YieldAsync(this);
    }

    public Task RunTaskAsync(Func<Task> action)
    {
        ThrowIfStaleContext();
        var task = _engine.StartHostTask(this, action);
        _spawnedTasks.Add(task);
        return task;
    }

    public Task<T> RunTaskAsync<T>(Func<Task<T>> action)
    {
        ThrowIfStaleContext();
        var task = _engine.StartHostTask(this, action);
        _spawnedTasks.Add(task);
        return task;
    }

    /// <summary>
    /// Simulates an abrupt host crash by bumping its generation, dropping all queued continuations
    /// and timers from the crashed generation, discarding unflushed writes, unbinding all listeners,
    /// sending TCP RST to active connections, and cancelling its shutdown token.
    /// </summary>
    public void Crash()
    {
        if (!IsRunning)
        {
            return;
        }

        _engine.RecordResourceAccess(SimResourceKeys.ForHostLifecycle(HostId), isWrite: true);
        var crashedGeneration = Generation;
        IsRunning = false;
        _crashed = true;
        Generation++;
        _engine.RecordTrace(Name, "host", "crashed");
        var dropped = _engine.DropHostWork(this, crashedGeneration);
        _engine.RecordTrace(Name, "host", $"dropped {dropped} tasks on crash");
        FileSystem.SimulateCrash();
        CloseNetworkResources(abortStreams: true);
        _shutdownCts.Cancel();
    }

    /// <summary>
    /// Restarts a crashed host in a fresh generation with a fresh shutdown token and re-invokes its registered entrypoint.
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

        _engine.RecordResourceAccess(SimResourceKeys.ForHostLifecycle(HostId), isWrite: true);
        _shutdownCts.Dispose();
        _shutdownCts = new CancellationTokenSource();
        _crashed = false;
        Generation++;
        SyncContext = _engine.CreateHostSyncContext(this, Generation);
        _engine.RecordTrace(Name, "host", "restarting");
        Start();
    }

    internal void TrackStream(SimStream stream) => _activeStreams.Add(stream);

    internal void UntrackStream(SimStream stream) => _activeStreams.Remove(stream);

    internal void TrackListener(SimListener listener) => _activeListeners.Add(listener);

    internal void UntrackListener(SimListener listener) => _activeListeners.Remove(listener);

    internal void TrackUdpSocket(SimUdpSocket socket) => _activeUdpSockets.Add(socket);

    internal void UntrackUdpSocket(SimUdpSocket socket) => _activeUdpSockets.Remove(socket);

    internal void Start()
    {
        _engine.RecordTrace(Name, "host", "started");
        if (_entrypoint is null)
        {
            IsRunning = true;
            return;
        }

        var startGeneration = Generation;
        IsRunning = true;
        _runningTask = _engine.StartHostTask(this, async () =>
        {
            try
            {
                await _entrypoint(this);
            }
            catch (OperationCanceledException) when (_shutdownCts.IsCancellationRequested)
            {
                _engine.RecordTrace(Name, "host", "stopped (cancelled)");
            }
            finally
            {
                if (Generation == startGeneration)
                {
                    IsRunning = false;
                }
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
        var disposedGeneration = Generation;
        IsRunning = false;
        _crashed = true;
        Generation++;
        _engine.DropHostWork(this, disposedGeneration);
        CloseNetworkResources(abortStreams: false);
        _engine.RecordResourceAccess(SimResourceKeys.ForHostLifecycle(HostId), isWrite: true);
        _shutdownCts.Dispose();
    }

    private Task? GetUnhandledFaultTask()
    {
        if (_runningTask is { IsFaulted: true })
        {
            return _runningTask;
        }

        foreach (var task in _spawnedTasks)
        {
            if (task.IsFaulted && (_observedTasks is null || !_observedTasks.Contains(task)))
            {
                return task;
            }
        }

        return null;
    }

    private void CloseNetworkResources(bool abortStreams)
    {
        foreach (var listener in _activeListeners.ToArray())
        {
            listener.Dispose();
        }

        _activeListeners.Clear();

        foreach (var socket in _activeUdpSockets.ToArray())
        {
            socket.Dispose();
        }

        _activeUdpSockets.Clear();

        foreach (var stream in _activeStreams.ToArray())
        {
            if (abortStreams)
            {
                stream.Abort();
            }
            else
            {
                stream.Dispose();
            }
        }

        _activeStreams.Clear();
    }
}
