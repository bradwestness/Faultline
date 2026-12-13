namespace Faultline.Network;

/// <summary>
/// Virtual TCP listener bound to a (<see cref="SimHost"/>, port) endpoint on <see cref="SimNetwork"/>.
/// </summary>
public sealed class SimListener : IDisposable
{
    private readonly SimEngine _engine;
    private readonly SimNetwork _network;
    private readonly SimHost _host;
    private readonly int _hostGeneration;
    private readonly Queue<SimStream> _pending = new();
    private readonly Queue<TaskCompletionSource<SimStream>> _waiters = new();
    private bool _disposed;

    internal SimListener(SimEngine engine, SimNetwork network, SimHost host, int port)
    {
        _engine = engine;
        _network = network;
        _host = host;
        _hostGeneration = host.Generation;
        Port = port;
    }

    public string HostName => _host.Name;

    internal int HostId => _host.HostId;

    public int Port { get; }

    public bool IsListening => !_disposed;

    public Task<SimStream> AcceptAsync(CancellationToken cancellationToken = default)
    {
        _host.ThrowIfStaleContext();
        ObjectDisposedException.ThrowIf(_disposed || !_host.IsCurrentGeneration(_hostGeneration), this);
        _engine.RecordResourceAccess(SimResourceKeys.ForTcpListener(_host.HostId, Port), isWrite: true);

        if (_engine.AwaitFaults.TryTakeInjectedException(_host, "SimListener.AcceptAsync") is { } injected)
        {
            return Task.FromException<SimStream>(injected);
        }

        if (_pending.TryDequeue(out var stream))
        {
            return Task.FromResult(stream);
        }

        if (cancellationToken.IsCancellationRequested)
        {
            return Task.FromCanceled<SimStream>(cancellationToken);
        }

        var tcs = new TaskCompletionSource<SimStream>();
        _waiters.Enqueue(tcs);

        if (cancellationToken.CanBeCanceled)
        {
            cancellationToken.Register(() =>
                _engine.EnqueueReady(_host, () =>
                {
                    _engine.RecordResourceAccess(SimResourceKeys.ForTcpListener(_host.HostId, Port), isWrite: true);
                    SimEngine.CompleteDeterministically(() => tcs.TrySetCanceled(cancellationToken));
                }));
        }

        return tcs.Task;
    }

    internal void EnqueueIncoming(SimStream serverStream)
    {
        _engine.RecordResourceAccess(SimResourceKeys.ForTcpListener(_host.HostId, Port), isWrite: true);
        if (_disposed)
        {
            serverStream.Abort();
            return;
        }

        while (_waiters.TryDequeue(out var waiter))
        {
            if (waiter.Task.IsCompleted)
            {
                continue;
            }

            SimEngine.CompleteDeterministically(() => waiter.TrySetResult(serverStream));
            return;
        }

        _pending.Enqueue(serverStream);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _network.UnbindListener(this);
        _host.UntrackListener(this);

        while (_pending.TryDequeue(out var stream))
        {
            stream.Abort();
        }

        while (_waiters.TryDequeue(out var waiter))
        {
            SimEngine.CompleteDeterministically(() =>
                waiter.TrySetException(new ObjectDisposedException(nameof(SimListener))));
        }
    }
}
