using System.Collections.Immutable;
using System.Net;

namespace Faultline.Network;

public readonly record struct SimDatagram(string FromHost, int FromPort, ImmutableArray<byte> Payload);

/// <summary>
/// Virtual UDP datagram socket bound to a (<see cref="SimHost"/>, port) endpoint on <see cref="SimNetwork"/>.
/// Supports independent per-datagram latency (allowing out-of-order delivery), drops, duplication, and bandwidth limits.
/// </summary>
public sealed class SimUdpSocket : IDisposable
{
    private readonly SimEngine _engine;
    private readonly SimNetwork _network;
    private readonly SimHost _host;
    private readonly int _hostGeneration;
    private readonly Queue<SimDatagram> _inbox = new();
    private readonly Queue<TaskCompletionSource<SimDatagram>> _waiters = new();
    private bool _disposed;

    internal SimUdpSocket(SimEngine engine, SimNetwork network, SimHost host, int port)
    {
        _engine = engine;
        _network = network;
        _host = host;
        _hostGeneration = host.Generation;
        Port = port;
    }

    public string HostName => _host.Name;

    internal int HostId => _host.HostId;

    public IPAddress Address => _host.Address;

    public int Port { get; }

    public bool IsOpen => !_disposed;

    public bool MulticastLoopback { get; set; } = true;

    public void JoinMulticastGroup(IPAddress multicastAddress)
    {
        _host.ThrowIfStaleContext();
        ObjectDisposedException.ThrowIf(_disposed || !_host.IsCurrentGeneration(_hostGeneration), this);
        ArgumentNullException.ThrowIfNull(multicastAddress);
        _network.JoinMulticastGroup(this, multicastAddress);
    }

    public void DropMulticastGroup(IPAddress multicastAddress)
    {
        _host.ThrowIfStaleContext();
        ObjectDisposedException.ThrowIf(_disposed || !_host.IsCurrentGeneration(_hostGeneration), this);
        ArgumentNullException.ThrowIfNull(multicastAddress);
        _network.DropMulticastGroup(this, multicastAddress);
    }

    public ValueTask SendToAsync(
        string targetHostName,
        int targetPort,
        ReadOnlyMemory<byte> payload,
        CancellationToken cancellationToken = default)
    {
        _host.ThrowIfStaleContext();
        ObjectDisposedException.ThrowIf(_disposed || !_host.IsCurrentGeneration(_hostGeneration), this);
        cancellationToken.ThrowIfCancellationRequested();
        _network.SendDatagram(_host, Port, targetHostName, targetPort, payload);
        return ValueTask.CompletedTask;
    }

    public Task<SimDatagram> ReceiveFromAsync(CancellationToken cancellationToken = default)
    {
        _host.ThrowIfStaleContext();
        ObjectDisposedException.ThrowIf(_disposed || !_host.IsCurrentGeneration(_hostGeneration), this);
        _engine.RecordResourceAccess(SimResourceKeys.ForUdpEndpoint(_host.HostId, Port), isWrite: true);

        if (_engine.AwaitFaults.TryTakeInjectedException(_host, "SimUdpSocket.ReceiveFromAsync") is { } injected)
        {
            return Task.FromException<SimDatagram>(injected);
        }

        if (_inbox.TryDequeue(out var datagram))
        {
            return Task.FromResult(datagram);
        }

        if (cancellationToken.IsCancellationRequested)
        {
            return Task.FromCanceled<SimDatagram>(cancellationToken);
        }

        var tcs = new TaskCompletionSource<SimDatagram>();
        _waiters.Enqueue(tcs);

        if (cancellationToken.CanBeCanceled)
        {
            cancellationToken.Register(() =>
                _engine.EnqueueReady(_host, () =>
                {
                    _engine.RecordResourceAccess(SimResourceKeys.ForUdpEndpoint(_host.HostId, Port), isWrite: true);
                    SimEngine.CompleteDeterministically(() => tcs.TrySetCanceled(cancellationToken));
                }));
        }

        return tcs.Task;
    }

    internal void Deliver(SimDatagram datagram)
    {
        _engine.RecordResourceAccess(SimResourceKeys.ForUdpEndpoint(_host.HostId, Port), isWrite: true);
        if (_disposed)
        {
            return;
        }

        while (_waiters.TryDequeue(out var waiter))
        {
            if (waiter.Task.IsCompleted)
            {
                continue;
            }

            SimEngine.CompleteDeterministically(() => waiter.TrySetResult(datagram));
            return;
        }

        _inbox.Enqueue(datagram);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _network.UnbindUdp(this);
        _host.UntrackUdpSocket(this);

        while (_waiters.TryDequeue(out var waiter))
        {
            SimEngine.CompleteDeterministically(() =>
                waiter.TrySetException(new ObjectDisposedException(nameof(SimUdpSocket))));
        }
    }
}
