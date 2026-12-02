using System.Net.Sockets;
using System.Runtime.CompilerServices;

namespace Faultline.Network;

/// <summary>
/// Virtual <see cref="NetworkStream"/> backed by a Faultline <see cref="SimStream"/>.
/// Enables unmodified <see cref="TcpClient"/> code to read and write over <see cref="SimNetwork"/>.
/// </summary>
public sealed class SimNetworkStream : NetworkStream
{
    private SimStream? _inner;
    private bool _disposed;

#pragma warning disable FE0406 // Unreachable private ctor required by C# base-class rules; instances use GetUninitializedObject
    private SimNetworkStream()
        : base(null!, FileAccess.ReadWrite, ownsSocket: false)
    {
    }
#pragma warning restore FE0406

    internal static SimNetworkStream Create(SimStream inner)
    {
        ArgumentNullException.ThrowIfNull(inner);
        var stream = (SimNetworkStream)RuntimeHelpers.GetUninitializedObject(typeof(SimNetworkStream));
#pragma warning disable CA1816 // Uninitialized virtual NetworkStream owns no OS socket; suppress BCL finalizer
        GC.SuppressFinalize(stream);
#pragma warning restore CA1816
        stream._inner = inner;
        return stream;
    }

    private SimStream Inner => _inner ?? throw new ObjectDisposedException(nameof(SimNetworkStream));

    public override bool CanRead => !_disposed && Inner.CanRead;

    public override bool CanWrite => !_disposed && Inner.CanWrite;

    public override bool CanSeek => false;

    public override bool DataAvailable => !_disposed && Inner.HasBufferedData;

    public override int Read(byte[] buffer, int offset, int count)
        => Inner.Read(buffer, offset, count);

    public override int Read(Span<byte> buffer)
        => Inner.Read(buffer);

    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        => Inner.ReadAsync(buffer, cancellationToken);

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        => Inner.ReadAsync(buffer, offset, count, cancellationToken);

    public override void Write(byte[] buffer, int offset, int count)
        => Inner.Write(buffer, offset, count);

    public override void Write(ReadOnlySpan<byte> buffer)
        => Inner.Write(buffer);

    public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        => Inner.WriteAsync(buffer, cancellationToken);

    public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        => Inner.WriteAsync(buffer, offset, count, cancellationToken);

    public override void Flush() => Inner.Flush();

    public override Task FlushAsync(CancellationToken cancellationToken)
        => Inner.FlushAsync(cancellationToken);

#pragma warning disable CA2215 // Base NetworkStream was never constructed with an OS socket; do not call base.Dispose
    protected override void Dispose(bool disposing)
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (disposing)
        {
            _inner?.Dispose();
        }
    }

    public override ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return ValueTask.CompletedTask;
        }

        _disposed = true;
        return _inner?.DisposeAsync() ?? ValueTask.CompletedTask;
    }
#pragma warning restore CA2215
}
