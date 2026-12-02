using System.Buffers.Binary;
using System.Text;
using Faultline.Storage;

namespace Faultline.Samples.WriteAheadLog;

/// <summary>
/// A crash-consistent Write-Ahead Log (WAL) key-value store backed by <see cref="SimFileSystem"/>.
/// Records are framed with [4-byte length][4-byte FNV-1a checksum][UTF-8 payload] so torn tail writes
/// caused by abrupt crashes are cleanly detected and truncated on recovery.
/// </summary>
public sealed class WalStore(SimFileSystem fileSystem, string logPath = "wal.log")
{
    private readonly Dictionary<string, string> _state = new(StringComparer.Ordinal);

    public IReadOnlyDictionary<string, string> State => _state;

    public int TruncatedTailBytes { get; private set; }

    public async Task PutAsync(string key, string value, bool flush = true, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentNullException.ThrowIfNull(value);

        var payload = Encoding.UTF8.GetBytes($"{key}={value}");
        var frame = new byte[8 + payload.Length];
        BinaryPrimitives.WriteInt32LittleEndian(frame.AsSpan(0, 4), payload.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(frame.AsSpan(4, 4), ComputeFnv1a(payload));
        payload.CopyTo(frame, 8);

        await fileSystem.AppendAllBytesAsync(logPath, frame, flush, cancellationToken);
        _state[key] = value;
    }

    public async Task RecoverAsync(CancellationToken cancellationToken = default)
    {
        _state.Clear();
        TruncatedTailBytes = 0;

        if (!fileSystem.Exists(logPath))
        {
            return;
        }

        var raw = await fileSystem.ReadAllBytesAsync(logPath, cancellationToken);
        var offset = 0;

        while (offset + 8 <= raw.Length)
        {
            var length = BinaryPrimitives.ReadInt32LittleEndian(raw.AsSpan(offset, 4));
            var expectedChecksum = BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(offset + 4, 4));

            if (length < 0 || offset + 8 + length > raw.Length)
            {
                break;
            }

            var payload = raw.AsSpan(offset + 8, length);
            if (ComputeFnv1a(payload) != expectedChecksum)
            {
                break;
            }

            var line = Encoding.UTF8.GetString(payload);
            var sep = line.IndexOf('=', StringComparison.Ordinal);
            if (sep <= 0)
            {
                break;
            }

            _state[line[..sep]] = line[(sep + 1)..];
            offset += 8 + length;
        }

        if (offset < raw.Length)
        {
            TruncatedTailBytes = raw.Length - offset;
            await fileSystem.WriteAllBytesAsync(logPath, raw.AsMemory(0, offset), flush: true, cancellationToken);
        }
    }

    private static uint ComputeFnv1a(ReadOnlySpan<byte> data)
    {
        var hash = 2166136261u;
        foreach (var b in data)
        {
            hash ^= b;
            hash *= 16777619u;
        }

        return hash;
    }
}
