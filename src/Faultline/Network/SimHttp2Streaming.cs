using System.Net;

namespace Faultline.Network;

/// <summary>
/// Deterministic single-threaded readable stream backed by incoming HTTP/2 <c>DATA</c> frames.
/// </summary>
internal sealed class SimHttp2ResponseStream(SimEngine engine, SimHost? host) : Stream
{
    private readonly Queue<byte[]> _chunks = new();
    private readonly Queue<(Memory<byte> Buffer, TaskCompletionSource<int> Tcs, CancellationTokenRegistration Ctr)> _waiters = new();
    private int _chunkOffset;
    private bool _completed;
    private Exception? _fault;

    public override bool CanRead => true;

    public override bool CanSeek => false;

    public override bool CanWrite => false;

    public override long Length => throw new NotSupportedException();

    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    public void PushData(ReadOnlySpan<byte> data)
    {
        if (_completed || _fault is not null || data.IsEmpty)
        {
            return;
        }

        var copy = data.ToArray();
        _chunks.Enqueue(copy);
        DrainWaiters();
    }

    public void Complete()
    {
        if (_completed || _fault is not null)
        {
            return;
        }

        _completed = true;
        DrainWaiters();
    }

    public void Fault(Exception exception)
    {
        if (_fault is not null)
        {
            return;
        }

        _fault = exception;
        DrainWaiters();
    }

    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        if (TryReadImmediate(buffer.Span, out var bytesRead))
        {
            return new ValueTask<int>(bytesRead);
        }

        if (_fault is not null)
        {
            return ValueTask.FromException<int>(_fault);
        }

        if (_completed)
        {
            return new ValueTask<int>(0);
        }

        if (cancellationToken.IsCancellationRequested)
        {
            return ValueTask.FromCanceled<int>(cancellationToken);
        }

        var tcs = new TaskCompletionSource<int>();
        CancellationTokenRegistration ctr = default;
        if (cancellationToken.CanBeCanceled)
        {
            ctr = cancellationToken.Register(() =>
                engine.EnqueueReady(host, () =>
                {
                    ctr.Dispose();
                    SimEngine.CompleteDeterministically(() => tcs.TrySetCanceled(cancellationToken));
                }));
        }

        _waiters.Enqueue((buffer, tcs, ctr));
        return new ValueTask<int>(tcs.Task);
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override int Read(byte[] buffer, int offset, int count)
        => TryReadImmediate(buffer.AsSpan(offset, count), out var read) ? read : 0;

    public override void Flush()
    {
    }

#pragma warning disable CA2215 // Stream.DisposeAsync dispatches to ThreadPool; keep disposal synchronous on SimEngine
    public override ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }
#pragma warning restore CA2215

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    private bool TryReadImmediate(Span<byte> destination, out int bytesRead)
    {
        if (_chunks.Count == 0)
        {
            bytesRead = 0;
            return false;
        }

        var front = _chunks.Peek();
        var available = front.Length - _chunkOffset;
        var toCopy = Math.Min(available, destination.Length);
        front.AsSpan(_chunkOffset, toCopy).CopyTo(destination);
        _chunkOffset += toCopy;
        if (_chunkOffset >= front.Length)
        {
            _chunks.Dequeue();
            _chunkOffset = 0;
        }

        bytesRead = toCopy;
        return true;
    }

    private void DrainWaiters()
    {
        while (_waiters.Count > 0)
        {
            var waiter = _waiters.Peek();
            if (waiter.Tcs.Task.IsCompleted)
            {
                _waiters.Dequeue();
                waiter.Ctr.Dispose();
                continue;
            }

            if (TryReadImmediate(waiter.Buffer.Span, out var bytesRead))
            {
                _waiters.Dequeue();
                waiter.Ctr.Dispose();
                SimEngine.CompleteDeterministically(() => waiter.Tcs.TrySetResult(bytesRead));
                continue;
            }

            if (_fault is not null)
            {
                _waiters.Dequeue();
                waiter.Ctr.Dispose();
                var ex = _fault;
                SimEngine.CompleteDeterministically(() => waiter.Tcs.TrySetException(ex));
                continue;
            }

            if (_completed)
            {
                _waiters.Dequeue();
                waiter.Ctr.Dispose();
                SimEngine.CompleteDeterministically(() => waiter.Tcs.TrySetResult(0));
                continue;
            }

            break;
        }
    }
}

internal sealed class SimHttp2ResponseContent(SimHttp2ResponseStream stream) : HttpContent
{
    protected override Task SerializeToStreamAsync(Stream targetStream, TransportContext? context)
        => stream.CopyToAsync(targetStream);

    protected override Task<Stream> CreateContentReadStreamAsync()
        => Task.FromResult<Stream>(stream);

    protected override Task<Stream> CreateContentReadStreamAsync(CancellationToken cancellationToken)
        => Task.FromResult<Stream>(stream);

    protected override bool TryComputeLength(out long length)
    {
        length = 0;
        return false;
    }
}

/// <summary>
/// Writable stream passed to <see cref="HttpContent.CopyToAsync(Stream, CancellationToken)"/>
/// that immediately emits chunked HTTP/2 <c>DATA</c> frames for bidirectional streaming requests.
/// </summary>
internal sealed class SimHttp2RequestStream(Func<ReadOnlyMemory<byte>, CancellationToken, ValueTask> writeChunkAsync) : Stream
{
    public override bool CanRead => false;

    public override bool CanSeek => false;

    public override bool CanWrite => true;

    public override long Length => throw new NotSupportedException();

    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        => buffer.IsEmpty ? ValueTask.CompletedTask : writeChunkAsync(buffer, cancellationToken);

    public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        => WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override void Write(byte[] buffer, int offset, int count)
        => WriteAsync(buffer.AsMemory(offset, count), CancellationToken.None).AsTask().GetAwaiter().GetResult();

    public override void Flush()
    {
    }

    public override Task FlushAsync(CancellationToken cancellationToken) => Task.CompletedTask;

#pragma warning disable CA2215 // Stream.DisposeAsync dispatches to ThreadPool; keep disposal synchronous on SimEngine
    public override ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }
#pragma warning restore CA2215

    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();
}
