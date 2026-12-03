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
    private CancellationTokenSource _shutdownCts = new();
    private Task? _runningTask;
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
        Clock = new SimClock(engine, this, clockOffset, clockDriftPpm);
        Random = engine.Random.Fork();
        FileSystem = new SimFileSystem(engine, this);
    }

    public int HostId { get; }

    public string Name { get; }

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

    public bool HasFaultedTask => _runningTask is { IsFaulted: true };

    public Exception? FaultException => _runningTask?.Exception;

    public CancellationToken ShutdownToken => _shutdownCts.Token;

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
    /// Simulates an abrupt host crash by cancelling its shutdown token, unbinding all listeners,
    /// and sending TCP RST to all active connections.
    /// </summary>
    public void Crash()
    {
        if (!IsRunning)
        {
            return;
        }

        IsRunning = false;
        _engine.RecordTrace(Name, "host", "crashed");
        FileSystem.SimulateCrash();
        CloseNetworkResources(abortStreams: true);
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
        CloseNetworkResources(abortStreams: false);
        _shutdownCts.Dispose();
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
