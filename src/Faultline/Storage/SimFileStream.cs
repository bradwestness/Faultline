using System.Runtime.CompilerServices;
using Microsoft.Win32.SafeHandles;

namespace Faultline.Storage;

/// <summary>
/// Virtual <see cref="FileStream"/> backed by a host's <see cref="SimFileSystem"/>.
/// Preserves buffered vs. fsync durability semantics without touching the real OS filesystem.
/// </summary>
public sealed class SimFileStream : FileStream
{
    private SimFileSystem? _fileSystem;
    private string _path = string.Empty;
    private MemoryStream? _buffer;
    private FileAccess _access;
    private bool _dirty;
    private bool _disposed;

#pragma warning disable FE0406 // Unreachable private ctor required by C# base-class rules; instances use GetUninitializedObject
    private SimFileStream()
        : base((SafeFileHandle)null!, FileAccess.Read)
    {
    }
#pragma warning restore FE0406

    internal static SimFileStream Create(SimFileSystem fileSystem, string path, FileMode mode, FileAccess access)
    {
        ArgumentNullException.ThrowIfNull(fileSystem);
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        var stream = (SimFileStream)RuntimeHelpers.GetUninitializedObject(typeof(SimFileStream));
#pragma warning disable CA1816 // Uninitialized virtual FileStream owns no OS handle; suppress BCL finalizer
        GC.SuppressFinalize(stream);
#pragma warning restore CA1816
        stream.Initialize(fileSystem, path, mode, access);
        return stream;
    }

    private SimFileSystem FileSystem => _fileSystem ?? throw new ObjectDisposedException(nameof(SimFileStream));

    private MemoryStream Buffer => _buffer ?? throw new ObjectDisposedException(nameof(SimFileStream));

    private void Initialize(SimFileSystem fileSystem, string path, FileMode mode, FileAccess access)
    {
        _fileSystem = fileSystem;
        _path = path;
        _access = access;
        _buffer = new MemoryStream();

        var existing = fileSystem.ReadVisibleSnapshot(path);
        switch (mode)
        {
            case FileMode.CreateNew:
                if (existing is not null)
                {
                    throw new IOException($"Simulated file '{path}' already exists on host '{fileSystem.HostName}'.");
                }

                fileSystem.WriteSnapshot(path, [], flush: false);
                break;

            case FileMode.Create:
                fileSystem.WriteSnapshot(path, [], flush: false);
                break;

            case FileMode.Open:
                if (existing is null)
                {
                    throw new FileNotFoundException($"Simulated file '{path}' not found on host '{fileSystem.HostName}'.", path);
                }

                _buffer.Write(existing, 0, existing.Length);
                _buffer.Position = 0;
                break;

            case FileMode.OpenOrCreate:
                if (existing is not null)
                {
                    _buffer.Write(existing, 0, existing.Length);
                    _buffer.Position = 0;
                }
                else
                {
                    fileSystem.WriteSnapshot(path, [], flush: false);
                }

                break;

            case FileMode.Truncate:
                if (existing is null)
                {
                    throw new FileNotFoundException($"Simulated file '{path}' not found on host '{fileSystem.HostName}'.", path);
                }

                fileSystem.WriteSnapshot(path, [], flush: false);
                break;

            case FileMode.Append:
                if (existing is not null)
                {
                    _buffer.Write(existing, 0, existing.Length);
                }
                else
                {
                    fileSystem.WriteSnapshot(path, [], flush: false);
                }

                _buffer.Position = _buffer.Length;
                break;

            default:
                throw new ArgumentOutOfRangeException(nameof(mode), mode, "Unsupported FileMode.");
        }
    }

    public override string Name => _path;

    public override bool IsAsync => true;

    public override SafeFileHandle SafeFileHandle
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            throw new NotSupportedException("SimFileStream is a virtual in-memory FileStream and does not expose an OS SafeFileHandle.");
        }
    }

#pragma warning disable CS0672 // Intentionally overriding obsolete FileStream.Handle so callers receive NotSupportedException instead of NullReferenceException
    public override IntPtr Handle
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            throw new NotSupportedException("SimFileStream is a virtual in-memory FileStream and does not expose an OS file handle.");
        }
    }
#pragma warning restore CS0672

    public override bool CanRead => !_disposed && (_access is FileAccess.Read or FileAccess.ReadWrite);

    public override bool CanWrite => !_disposed && (_access is FileAccess.Write or FileAccess.ReadWrite);

    public override bool CanSeek => !_disposed;

    public override long Length
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return Buffer.Length;
        }
    }

    public override long Position
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return Buffer.Position;
        }
        set
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            Buffer.Position = value;
        }
    }

    public override long Seek(long offset, SeekOrigin origin)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return Buffer.Seek(offset, origin);
    }

    public override void SetLength(long value)
    {
        EnsureWritable();
        Buffer.SetLength(value);
        CommitBuffered();
    }

    public override int Read(byte[] buffer, int offset, int count)
    {
        EnsureReadable();
        return Buffer.Read(buffer, offset, count);
    }

    public override int Read(Span<byte> buffer)
    {
        EnsureReadable();
        return Buffer.Read(buffer);
    }

    public override int ReadByte()
    {
        EnsureReadable();
        return Buffer.ReadByte();
    }

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        EnsureReadable();
        await FileSystem.DelayDiskOperationAsync(cancellationToken);
        return Buffer.Read(buffer.Span);
    }

    public override async Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
    {
        EnsureReadable();
        await FileSystem.DelayDiskOperationAsync(cancellationToken);
        return Buffer.Read(buffer, offset, count);
    }

    public override void Write(byte[] buffer, int offset, int count)
    {
        EnsureWritable();
        Buffer.Write(buffer, offset, count);
        CommitBuffered();
    }

    public override void Write(ReadOnlySpan<byte> buffer)
    {
        EnsureWritable();
        Buffer.Write(buffer);
        CommitBuffered();
    }

    public override void WriteByte(byte value)
    {
        EnsureWritable();
        Buffer.WriteByte(value);
        CommitBuffered();
    }

    public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
    {
        EnsureWritable();
        await FileSystem.DelayDiskOperationAsync(cancellationToken);
        Buffer.Write(buffer.Span);
        CommitBuffered();
    }

    public override async Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
    {
        EnsureWritable();
        await FileSystem.DelayDiskOperationAsync(cancellationToken);
        Buffer.Write(buffer, offset, count);
        CommitBuffered();
    }

    public override void Flush() => Flush(flushToDisk: false);

    public override void Flush(bool flushToDisk)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_dirty)
        {
            FileSystem.WriteSnapshot(_path, Buffer.ToArray(), flush: flushToDisk);
            _dirty = false;
        }
        else if (flushToDisk)
        {
            FileSystem.FlushSync(_path);
        }
    }

    public override async Task FlushAsync(CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        await FileSystem.DelayDiskOperationAsync(cancellationToken);
        Flush(flushToDisk: true);
    }

    public override void CopyTo(Stream destination, int bufferSize)
    {
        ValidateCopyToArguments(destination, bufferSize);
        EnsureReadable();
        Buffer.CopyTo(destination, bufferSize);
    }

    public override Task CopyToAsync(Stream destination, int bufferSize, CancellationToken cancellationToken)
    {
        ValidateCopyToArguments(destination, bufferSize);
        EnsureReadable();
        return CopyToAsyncCore(destination, bufferSize, cancellationToken);
    }

    public override IAsyncResult BeginRead(byte[] buffer, int offset, int count, AsyncCallback? callback, object? state)
    {
        var bytesRead = Read(buffer, offset, count);
        var result = new CompletedAsyncResult(this, isWrite: false, bytesRead, state);
        callback?.Invoke(result);
        return result;
    }

    public override int EndRead(IAsyncResult asyncResult)
    {
        var result = ValidateAsyncResult(asyncResult, expectedWrite: false);
        return result.BytesRead;
    }

    public override IAsyncResult BeginWrite(byte[] buffer, int offset, int count, AsyncCallback? callback, object? state)
    {
        Write(buffer, offset, count);
        var result = new CompletedAsyncResult(this, isWrite: true, bytesRead: 0, state);
        callback?.Invoke(result);
        return result;
    }

    public override void EndWrite(IAsyncResult asyncResult)
    {
        _ = ValidateAsyncResult(asyncResult, expectedWrite: true);
    }

    public override void Lock(long position, long length)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(position);
        ArgumentOutOfRangeException.ThrowIfNegative(length);
        ObjectDisposedException.ThrowIf(_disposed, this);
        throw new NotSupportedException("SimFileStream does not support OS byte-range file locking.");
    }

    public override void Unlock(long position, long length)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(position);
        ArgumentOutOfRangeException.ThrowIfNegative(length);
        ObjectDisposedException.ThrowIf(_disposed, this);
        throw new NotSupportedException("SimFileStream does not support OS byte-range file unlocking.");
    }

#pragma warning disable CA2215 // Base FileStream was never constructed with an OS handle; do not call base.Dispose
    protected override void Dispose(bool disposing)
    {
        if (_disposed)
        {
            return;
        }

        if (disposing && _dirty && _fileSystem is not null && _buffer is not null)
        {
            _fileSystem.WriteSnapshot(_path, _buffer.ToArray(), flush: false);
            _dirty = false;
        }

        _disposed = true;
        _buffer?.Dispose();
    }

    public override ValueTask DisposeAsync()
    {
        Dispose(disposing: true);
        return ValueTask.CompletedTask;
    }
#pragma warning restore CA2215

    private void CommitBuffered()
    {
        _dirty = true;
        FileSystem.WriteSnapshot(_path, Buffer.ToArray(), flush: false);
    }

    private void EnsureReadable()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!CanRead)
        {
            throw new NotSupportedException("Stream does not support reading.");
        }
    }

    private void EnsureWritable()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!CanWrite)
        {
            throw new NotSupportedException("Stream does not support writing.");
        }
    }

    private async Task CopyToAsyncCore(Stream destination, int bufferSize, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await FileSystem.DelayDiskOperationAsync(cancellationToken);
        ObjectDisposedException.ThrowIf(_disposed, this);

        var remaining = Buffer.Length - Buffer.Position;
        if (remaining <= 0)
        {
            return;
        }

        var maxChunk = Math.Min(bufferSize, 1024 * 1024);
        var chunkLength = remaining < maxChunk ? checked((int)remaining) : maxChunk;
        var chunk = new byte[chunkLength];

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ObjectDisposedException.ThrowIf(_disposed, this);
            var bytesRead = Buffer.Read(chunk, 0, chunk.Length);
            if (bytesRead == 0)
            {
                break;
            }

            await destination.WriteAsync(chunk.AsMemory(0, bytesRead), cancellationToken);
        }
    }

    private CompletedAsyncResult ValidateAsyncResult(IAsyncResult asyncResult, bool expectedWrite)
    {
        ArgumentNullException.ThrowIfNull(asyncResult);
        if (asyncResult is not CompletedAsyncResult completed
            || !ReferenceEquals(completed.Owner, this)
            || completed.IsWrite != expectedWrite)
        {
            throw new ArgumentException("The provided IAsyncResult did not originate from this SimFileStream operation.", nameof(asyncResult));
        }

        if (!completed.TryMarkEnded())
        {
            throw new InvalidOperationException("EndRead or EndWrite has already been called for this IAsyncResult.");
        }

        completed.Dispose();
        return completed;
    }

    private sealed class CompletedAsyncResult(SimFileStream owner, bool isWrite, int bytesRead, object? state) : IAsyncResult, IDisposable
    {
        private bool _ended;
        private ManualResetEvent? _waitHandle;

        public SimFileStream Owner { get; } = owner;

        public bool IsWrite { get; } = isWrite;

        public int BytesRead { get; } = bytesRead;

        public object? AsyncState { get; } = state;

        public WaitHandle AsyncWaitHandle => _waitHandle ??= new ManualResetEvent(initialState: true);

        public bool CompletedSynchronously => true;

        public bool IsCompleted => true;

        public bool TryMarkEnded()
        {
            if (_ended)
            {
                return false;
            }

            _ended = true;
            return true;
        }

        public void Dispose()
        {
            _waitHandle?.Dispose();
            _waitHandle = null;
        }
    }
}
