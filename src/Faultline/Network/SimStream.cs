using System.Net.Sockets;

namespace Faultline.Network;

/// <summary>
/// Full-duplex in-memory <see cref="Stream"/> backed by <see cref="SimEngine"/>'s discrete-event
/// clock and <see cref="SimNetwork"/>'s latency, partition, and crash-reset semantics.
/// </summary>
public sealed class SimStream : Stream
{
    private readonly SimEngine _engine;
    private readonly SimNetwork _network;
    private readonly SimHost _localHost;
    private readonly SimHost _remoteHost;
    private readonly Queue<byte[]> _receiveQueue = new();
    private readonly Queue<TaskCompletionSource<bool>> _waiters = new();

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
        _remoteHost = remoteHost;
    }

    public string LocalHostName => _localHost.Name;

    public string RemoteHostName => _remoteHost.Name;

    public override bool CanRead => !_localClosed;

    public override bool CanSeek => false;

    public override bool CanWrite => !_localClosed;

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

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_localClosed, this);

        while (true)
        {
            if (_currentChunk is not null && _currentOffset < _currentChunk.Length)
            {
                return CopyFromCurrentChunk(buffer.Span);
            }

            if (_receiveQueue.TryDequeue(out var next))
            {
                _currentChunk = next;
                _currentOffset = 0;
                return CopyFromCurrentChunk(buffer.Span);
            }

            if (_fault is not null)
            {
                throw _fault;
            }

            if (_remoteClosed)
            {
                return 0;
            }

            cancellationToken.ThrowIfCancellationRequested();

            var waiter = new TaskCompletionSource<bool>();
            _waiters.Enqueue(waiter);

            using var ctr = cancellationToken.CanBeCanceled
                ? cancellationToken.Register(() =>
                    _engine.EnqueueReady(_localHost, () =>
                        SimEngine.CompleteDeterministically(() => waiter.TrySetCanceled(cancellationToken))))
                : default;

            await waiter.Task;
        }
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
        ObjectDisposedException.ThrowIf(_localClosed, this);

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
        var delay = NextInOrderDelay();
        _engine.ScheduleTimer(delay, _remoteHost, () => peer.DeliverChunk(copy));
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
            _engine.ScheduleTimer(delay, _remoteHost, () => peer.FaultSelf(resetError));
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
                _engine.ScheduleTimer(delay, _remoteHost, peer.DeliverClose);
            }

            WakeAllWaiters();
        }

        base.Dispose(disposing);
    }

    /// <summary>
    /// Computes the next delivery delay while preserving FIFO TCP ordering along this stream direction.
    /// </summary>
    private TimeSpan NextInOrderDelay()
    {
        var nowTicks = _engine.CurrentTime.UtcTicks;
        var sampledTicks = nowTicks + _network.SampleLatency(_localHost.Name, _remoteHost.Name).Ticks;
        var deliveryTicks = Math.Max(_lastSendDeliveryTicks, sampledTicks);
        _lastSendDeliveryTicks = deliveryTicks;
        return TimeSpan.FromTicks(Math.Max(0, deliveryTicks - nowTicks));
    }

    private void DeliverChunk(byte[] data)
    {
        if (_localClosed || _fault is not null)
        {
            return;
        }

        _receiveQueue.Enqueue(data);
        WakeAllWaiters();
    }

    private void DeliverClose()
    {
        _remoteClosed = true;
        WakeAllWaiters();
    }

    private void FaultSelf(Exception error)
    {
        _fault ??= error;
        WakeAllWaiters();
    }

    private void WakeAllWaiters()
    {
        while (_waiters.TryDequeue(out var waiter))
        {
            SimEngine.CompleteDeterministically(() => waiter.TrySetResult(true));
        }
    }

    private int CopyFromCurrentChunk(Span<byte> destination)
    {
        var remaining = _currentChunk!.Length - _currentOffset;
        var toCopy = Math.Min(remaining, destination.Length);
        _currentChunk.AsSpan(_currentOffset, toCopy).CopyTo(destination);
        _currentOffset += toCopy;

        if (_currentOffset >= _currentChunk.Length)
        {
            _currentChunk = null;
            _currentOffset = 0;
        }

        return toCopy;
    }
}
