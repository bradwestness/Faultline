using System.Net;
using System.Net.Sockets;

namespace Faultline.Network;

/// <summary>
/// Full-duplex in-memory <see cref="Stream"/> backed by <see cref="SimEngine"/>'s discrete-event
/// clock and <see cref="SimNetwork"/>'s latency, partition, and crash-reset semantics.
/// </summary>
public sealed class SimStream : Stream
{
    private sealed class ReadWaiter(Memory<byte> buffer, TaskCompletionSource<int> tcs, CancellationTokenRegistration ctr)
    {
        public Memory<byte> Buffer { get; } = buffer;

        public TaskCompletionSource<int> Tcs { get; } = tcs;

        public CancellationTokenRegistration Registration { get; set; } = ctr;
    }

    private readonly SimEngine _engine;
    private readonly SimNetwork _network;
    private readonly SimHost _localHost;
    private readonly int _localHostGeneration;
    private readonly SimHost _remoteHost;
    private readonly Queue<byte[]> _receiveQueue = new();
    private readonly Queue<Action> _inFlightDeliveries = new();
    private readonly Queue<ReadWaiter> _waiters = new();

    private SimStream? _peer;
    private byte[]? _currentChunk;
    private int _currentOffset;
    private long _lastSendDeliveryTicks;
    private bool _remoteClosed;
    private bool _localClosed;
    private Exception? _fault;

    internal SimStream(SimEngine engine, SimNetwork network, SimHost localHost, SimHost remoteHost)
    {
        _engine = engine;
        _network = network;
        _localHost = localHost;
        _localHostGeneration = localHost.Generation;
        _remoteHost = remoteHost;
    }

    public string LocalHostName => _localHost.Name;

    public string RemoteHostName => _remoteHost.Name;

    public override bool CanRead => !_localClosed;

    public override bool CanSeek => false;

    public override bool CanWrite => !_localClosed;

    internal bool HasBufferedData => (_currentChunk is not null && _currentOffset < _currentChunk.Length) || _receiveQueue.Count > 0;

    internal int BufferedByteCount
    {
        get
        {
            var count = _currentChunk is not null ? _currentChunk.Length - _currentOffset : 0;
            foreach (var chunk in _receiveQueue)
            {
                count += chunk.Length;
            }

            return count;
        }
    }

    internal IPAddress LocalAddress => _localHost.Address;

    internal IPAddress RemoteAddress => _remoteHost.Address;

    public override long Length => throw new NotSupportedException();

    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    internal static (SimStream Client, SimStream Server) CreatePair(
        SimEngine engine,
        SimNetwork network,
        SimHost clientHost,
        SimHost serverHost)
    {
        var client = new SimStream(engine, network, clientHost, serverHost);
        var server = new SimStream(engine, network, serverHost, clientHost);
        client._peer = server;
        server._peer = client;
        clientHost.TrackStream(client);
        serverHost.TrackStream(server);
        return (client, server);
    }

    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        _localHost.ThrowIfStaleContext();
        ObjectDisposedException.ThrowIf(_localClosed || !_localHost.IsCurrentGeneration(_localHostGeneration), this);

        if (_engine.AwaitFaults.TryTakeInjectedException(_localHost, "SimStream.ReadAsync") is { } injected)
        {
            return ValueTask.FromException<int>(injected);
        }

        if (TryReadImmediate(buffer.Span, out var bytesRead))
        {
            return new ValueTask<int>(bytesRead);
        }

        if (_fault is not null)
        {
            return ValueTask.FromException<int>(_fault);
        }

        if (_remoteClosed)
        {
            return new ValueTask<int>(0);
        }

        if (cancellationToken.IsCancellationRequested)
        {
            return ValueTask.FromCanceled<int>(cancellationToken);
        }

        var tcs = new TaskCompletionSource<int>();
        var waiter = new ReadWaiter(buffer, tcs, default);
        if (cancellationToken.CanBeCanceled)
        {
            waiter.Registration = cancellationToken.Register(() =>
                _engine.EnqueueReady(_localHost, () =>
                {
                    waiter.Registration.Dispose();
                    SimEngine.CompleteDeterministically(() => tcs.TrySetCanceled(cancellationToken));
                }));
        }

        _waiters.Enqueue(waiter);
        return new ValueTask<int>(tcs.Task);
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
    {
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            WriteCore(buffer.Span);
            return ValueTask.CompletedTask;
        }
        catch (Exception ex)
        {
            return ValueTask.FromException(ex);
        }
    }

    public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        => WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override void Flush()
    {
    }

    public override Task FlushAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public override int Read(byte[] buffer, int offset, int count)
        => throw new NotSupportedException("Use ReadAsync inside Faultline simulations.");

    public override void Write(byte[] buffer, int offset, int count)
        => WriteCore(buffer.AsSpan(offset, count));

    private void WriteCore(ReadOnlySpan<byte> buffer)
    {
        _localHost.ThrowIfStaleContext();
        ObjectDisposedException.ThrowIf(_localClosed || !_localHost.IsCurrentGeneration(_localHostGeneration), this);

        if (_fault is not null)
        {
            throw _fault;
        }

        if (_peer is null || _peer._localClosed)
        {
            throw new IOException("Unable to write to closed simulated connection.");
        }

        if (buffer.IsEmpty)
        {
            return;
        }

        var peer = _peer;
        if (_network.IsBlocked(_localHost.Name, _remoteHost.Name))
        {
            // Packet silently dropped across partition (TCP stall until healed or timed out).
            return;
        }

        if (_network.ShouldDropPacket(_localHost.Name, _remoteHost.Name))
        {
            return;
        }

        var copy = buffer.ToArray();
        var delay = NextInOrderDelay(copy.Length);
        peer.EnqueueInFlight(() => peer.DeliverChunk(copy));
        _engine.ScheduleTimer(delay, _remoteHost, peer.DeliverNextInFlight, SimEventKind.Io);
    }

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    /// <summary>
    /// Simulates an abrupt TCP RST (e.g., when a host crashes), faulting the remote peer's pending reads.
    /// </summary>
    internal void Abort()
    {
        var resetError = new IOException(
            "Connection reset by simulated host crash.",
            new SocketException((int)SocketError.ConnectionReset));

        _localClosed = true;
        FaultSelf(resetError);

        if (_peer is { } peer && !peer._localClosed)
        {
            var delay = NextInOrderDelay();
            peer.EnqueueInFlight(() => peer.FaultSelf(resetError));
            _engine.ScheduleTimer(delay, _remoteHost, peer.DeliverNextInFlight, SimEventKind.Io);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !_localClosed)
        {
            _localClosed = true;
            _localHost.UntrackStream(this);

            if (_peer is { } peer && !peer._localClosed)
            {
                var delay = NextInOrderDelay();
                peer.EnqueueInFlight(peer.DeliverClose);
                _engine.ScheduleTimer(delay, _remoteHost, peer.DeliverNextInFlight, SimEventKind.Io);
            }

            DrainWaiters();
        }

        base.Dispose(disposing);
    }

    private TimeSpan NextInOrderDelay(int payloadBytes = 0)
    {
        var nowTicks = _engine.CurrentTime.UtcTicks;
        var sampledTicks = nowTicks + _network.SampleDeliveryDelay(_localHost.Name, _remoteHost.Name, payloadBytes).Ticks;
        var deliveryTicks = Math.Max(_lastSendDeliveryTicks, sampledTicks);
        _lastSendDeliveryTicks = deliveryTicks;
        return TimeSpan.FromTicks(Math.Max(0, deliveryTicks - nowTicks));
    }

    private void EnqueueInFlight(Action delivery) => _inFlightDeliveries.Enqueue(delivery);

    private void DeliverNextInFlight()
    {
        if (_inFlightDeliveries.TryDequeue(out var delivery))
        {
            delivery();
        }
    }

    private void DeliverChunk(byte[] data)
    {
        if (_localClosed || _fault is not null)
        {
            return;
        }

        _receiveQueue.Enqueue(data);
        DrainWaiters();
    }

    private void DeliverClose()
    {
        _remoteClosed = true;
        DrainWaiters();
    }

    private void FaultSelf(Exception error)
    {
        _fault ??= error;
        DrainWaiters();
    }

    private bool TryReadImmediate(Span<byte> destination, out int bytesRead)
    {
        if (_currentChunk is { } chunk && _currentOffset < chunk.Length)
        {
            bytesRead = CopyFromCurrentChunk(chunk, destination);
            return true;
        }

        if (_receiveQueue.TryDequeue(out var next))
        {
            _currentChunk = next;
            _currentOffset = 0;
            bytesRead = CopyFromCurrentChunk(next, destination);
            return true;
        }

        bytesRead = 0;
        return false;
    }

    private void DrainWaiters()
    {
        while (_waiters.Count > 0)
        {
            var waiter = _waiters.Peek();
            if (waiter.Tcs.Task.IsCompleted)
            {
                _waiters.Dequeue();
                waiter.Registration.Dispose();
                continue;
            }

            if (TryReadImmediate(waiter.Buffer.Span, out var bytesRead))
            {
                _waiters.Dequeue();
                waiter.Registration.Dispose();
                SimEngine.CompleteDeterministically(() => waiter.Tcs.TrySetResult(bytesRead));
                continue;
            }

            if (_fault is not null)
            {
                _waiters.Dequeue();
                waiter.Registration.Dispose();
                var fault = _fault;
                SimEngine.CompleteDeterministically(() => waiter.Tcs.TrySetException(fault));
                continue;
            }

            if (_remoteClosed || _localClosed)
            {
                _waiters.Dequeue();
                waiter.Registration.Dispose();
                SimEngine.CompleteDeterministically(() => waiter.Tcs.TrySetResult(0));
                continue;
            }

            break;
        }
    }

    private int CopyFromCurrentChunk(byte[] chunk, Span<byte> destination)
    {
        var remaining = chunk.Length - _currentOffset;
        var toCopy = Math.Min(remaining, destination.Length);
        chunk.AsSpan(_currentOffset, toCopy).CopyTo(destination);
        _currentOffset += toCopy;

        if (_currentOffset >= chunk.Length)
        {
            _currentChunk = null;
            _currentOffset = 0;
        }

        return toCopy;
    }
}
