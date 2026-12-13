using System.Text;

namespace Faultline.Storage;

/// <summary>
/// Configuration for simulated disk I/O latency and crash-fault behavior on a <see cref="SimFileSystem"/>.
/// </summary>
public sealed class SimDiskConfig
{
    public TimeSpan MinLatency { get; set; } = TimeSpan.FromMilliseconds(1);

    public TimeSpan MaxLatency { get; set; } = TimeSpan.FromMilliseconds(5);

    /// <summary>
    /// Probability [0.0, 1.0] that an unflushed write results in a partial (torn) prefix persisting
    /// on <see cref="SimHost.Crash"/> instead of rolling back cleanly to the last flushed state.
    /// </summary>
    public double TornWriteProbability { get; set; }

    /// <summary>
    /// When <see langword="true"/>, write and flush operations fail with an <see cref="IOException"/>
    /// simulating an out-of-space (<c>ENOSPC</c>) disk condition.
    /// </summary>
    public bool IsDiskFull { get; set; }

    /// <summary>
    /// Optional additional virtual delay applied to fsync/flush operations to simulate fsync stalls.
    /// </summary>
    public TimeSpan? FsyncDelay { get; set; }
}

/// <summary>
/// Per-host in-memory virtual filesystem with explicit fsync durability semantics.
/// Flushed files survive <see cref="SimHost.Crash"/> and <see cref="SimHost.Restart"/>;
/// unflushed writes are discarded (or partially torn when <see cref="SimDiskConfig.TornWriteProbability"/> &gt; 0).
/// </summary>
public sealed class SimFileSystem
{
    private sealed class VirtualFile
    {
        public byte[]? DurableBytes { get; set; }

        public byte[]? BufferedBytes { get; set; }

        public bool HasUnflushedChanges { get; set; }

        public byte[]? VisibleBytes => HasUnflushedChanges ? BufferedBytes : DurableBytes;
    }

    private readonly SimEngine _engine;
    private readonly SimHost _host;
    private readonly Dictionary<string, VirtualFile> _files = new(StringComparer.Ordinal);

    internal SimFileSystem(SimEngine engine, SimHost host)
    {
        _engine = engine;
        _host = host;
    }

    public SimDiskConfig Config { get; } = new();

    public FileStream OpenFileStream(string path, FileMode mode, FileAccess access = FileAccess.ReadWrite)
    {
        _host.ThrowIfStaleContext();
        return SimFileStream.Create(this, path, mode, access);
    }

    internal byte[]? ReadVisibleSnapshot(string path)
    {
        _host.ThrowIfStaleContext();
        var key = NormalizePath(path);
        _engine.RecordResourceAccess(SimResourceKeys.ForFile(_host.HostId, key), isWrite: false);
        return _files.TryGetValue(key, out var file) ? file.VisibleBytes?.ToArray() : null;
    }

    internal void WriteSnapshot(string path, byte[] data, bool flush)
    {
        _host.ThrowIfStaleContext();
        var key = NormalizePath(path);
        RecordFileMutation(key);
        ThrowIfDiskFull(key);
        if (!_files.TryGetValue(key, out var file))
        {
            file = new VirtualFile();
            _files.Add(key, file);
        }

        var copy = data.ToArray();
        if (flush)
        {
            file.DurableBytes = copy;
            file.BufferedBytes = null;
            file.HasUnflushedChanges = false;
            _engine.RecordTrace(_host.Name, "fs", $"stream+fsync {key} ({copy.Length}B)");
        }
        else
        {
            file.BufferedBytes = copy;
            file.HasUnflushedChanges = true;
            _engine.RecordTrace(_host.Name, "fs", $"stream write {key} ({copy.Length}B, buffered)");
        }
    }

    internal void FlushSync(string path)
    {
        _host.ThrowIfStaleContext();
        var key = NormalizePath(path);
        RecordFileMutation(key);
        ThrowIfDiskFull(key);
        if (_files.TryGetValue(key, out var file) && file.HasUnflushedChanges)
        {
            file.DurableBytes = file.BufferedBytes;
            file.BufferedBytes = null;
            file.HasUnflushedChanges = false;
            _engine.RecordTrace(_host.Name, "fs", $"fsync {key}");
        }
    }

    internal Task DelayDiskOperationAsync(CancellationToken cancellationToken)
        => DelayDiskAsync(cancellationToken);

    internal string HostName => _host.Name;

    public bool Exists(string path)
    {
        _host.ThrowIfStaleContext();
        var key = NormalizePath(path);
        _engine.RecordResourceAccess(SimResourceKeys.ForFile(_host.HostId, key), isWrite: false);
        return _files.TryGetValue(key, out var file) && file.VisibleBytes is not null;
    }

    public IReadOnlyList<string> ListFiles(string? prefix = null)
    {
        _host.ThrowIfStaleContext();
        _engine.RecordResourceAccess(SimResourceKeys.ForFileSystem(_host.HostId), isWrite: true);
        var normalizedPrefix = string.IsNullOrEmpty(prefix) ? null : NormalizePath(prefix);
        return _files
            .Where(kvp => kvp.Value.VisibleBytes is not null &&
                (normalizedPrefix is null || kvp.Key.StartsWith(normalizedPrefix, StringComparison.Ordinal)))
            .Select(kvp => kvp.Key)
            .OrderBy(k => k, StringComparer.Ordinal)
            .ToArray();
    }

    public async Task WriteAllBytesAsync(
        string path,
        ReadOnlyMemory<byte> data,
        bool flush = false,
        CancellationToken cancellationToken = default)
    {
        _host.ThrowIfStaleContext();
        var key = NormalizePath(path);
        RecordFileMutation(key);
        await DelayDiskAsync(cancellationToken, isFsync: flush);
        _host.ThrowIfStaleContext();
        RecordFileMutation(key);
        ThrowIfDiskFull(key);

        var copy = data.ToArray();
        if (!_files.TryGetValue(key, out var file))
        {
            file = new VirtualFile();
            _files.Add(key, file);
        }

        if (flush)
        {
            file.DurableBytes = copy;
            file.BufferedBytes = null;
            file.HasUnflushedChanges = false;
            _engine.RecordTrace(_host.Name, "fs", $"write+fsync {key} ({copy.Length}B)");
        }
        else
        {
            file.BufferedBytes = copy;
            file.HasUnflushedChanges = true;
            _engine.RecordTrace(_host.Name, "fs", $"write {key} ({copy.Length}B, buffered)");
        }
    }

    public async Task AppendAllBytesAsync(
        string path,
        ReadOnlyMemory<byte> data,
        bool flush = false,
        CancellationToken cancellationToken = default)
    {
        _host.ThrowIfStaleContext();
        var key = NormalizePath(path);
        RecordFileMutation(key);
        await DelayDiskAsync(cancellationToken, isFsync: flush);
        _host.ThrowIfStaleContext();
        RecordFileMutation(key);
        ThrowIfDiskFull(key);

        if (!_files.TryGetValue(key, out var file))
        {
            file = new VirtualFile();
            _files.Add(key, file);
        }

        var existing = file.VisibleBytes ?? [];
        var combined = new byte[existing.Length + data.Length];
        existing.CopyTo(combined, 0);
        data.Span.CopyTo(combined.AsSpan(existing.Length));

        if (flush)
        {
            file.DurableBytes = combined;
            file.BufferedBytes = null;
            file.HasUnflushedChanges = false;
            _engine.RecordTrace(_host.Name, "fs", $"append+fsync {key} (+{data.Length}B)");
        }
        else
        {
            file.BufferedBytes = combined;
            file.HasUnflushedChanges = true;
            _engine.RecordTrace(_host.Name, "fs", $"append {key} (+{data.Length}B, buffered)");
        }
    }

    public Task WriteAllTextAsync(
        string path,
        string content,
        bool flush = false,
        CancellationToken cancellationToken = default)
        => WriteAllBytesAsync(path, Encoding.UTF8.GetBytes(content), flush, cancellationToken);

    public async Task<byte[]> ReadAllBytesAsync(string path, CancellationToken cancellationToken = default)
    {
        _host.ThrowIfStaleContext();
        var key = NormalizePath(path);
        _engine.RecordResourceAccess(SimResourceKeys.ForFile(_host.HostId, key), isWrite: false);
        await DelayDiskAsync(cancellationToken);
        _host.ThrowIfStaleContext();
        _engine.RecordResourceAccess(SimResourceKeys.ForFile(_host.HostId, key), isWrite: false);

        if (!_files.TryGetValue(key, out var file) || file.VisibleBytes is not { } bytes)
        {
            throw new FileNotFoundException($"Simulated file '{key}' not found on host '{_host.Name}'.", key);
        }

        return bytes.ToArray();
    }

    public async Task<string> ReadAllTextAsync(string path, CancellationToken cancellationToken = default)
        => Encoding.UTF8.GetString(await ReadAllBytesAsync(path, cancellationToken));

    public async Task FlushAsync(string path, CancellationToken cancellationToken = default)
    {
        _host.ThrowIfStaleContext();
        var key = NormalizePath(path);
        RecordFileMutation(key);
        await DelayDiskAsync(cancellationToken, isFsync: true);
        _host.ThrowIfStaleContext();
        RecordFileMutation(key);
        ThrowIfDiskFull(key);

        if (_files.TryGetValue(key, out var file) && file.HasUnflushedChanges)
        {
            file.DurableBytes = file.BufferedBytes;
            file.BufferedBytes = null;
            file.HasUnflushedChanges = false;
            _engine.RecordTrace(_host.Name, "fs", $"fsync {key}");
        }
    }

    public async Task FlushAllAsync(CancellationToken cancellationToken = default)
    {
        _host.ThrowIfStaleContext();
        _engine.RecordResourceAccess(SimResourceKeys.ForFileSystem(_host.HostId), isWrite: true);
        await DelayDiskAsync(cancellationToken, isFsync: true);
        _host.ThrowIfStaleContext();
        _engine.RecordResourceAccess(SimResourceKeys.ForFileSystem(_host.HostId), isWrite: true);
        ThrowIfDiskFull("*");

        foreach (var (key, file) in _files)
        {
            if (file.HasUnflushedChanges)
            {
                file.DurableBytes = file.BufferedBytes;
                file.BufferedBytes = null;
                file.HasUnflushedChanges = false;
                _engine.RecordTrace(_host.Name, "fs", $"fsync {key}");
            }
        }
    }

    public async Task DeleteAsync(string path, bool flush = false, CancellationToken cancellationToken = default)
    {
        _host.ThrowIfStaleContext();
        var key = NormalizePath(path);
        RecordFileMutation(key);
        await DelayDiskAsync(cancellationToken);
        _host.ThrowIfStaleContext();
        RecordFileMutation(key);

        if (!_files.TryGetValue(key, out var file))
        {
            return;
        }

        if (flush)
        {
            file.DurableBytes = null;
            file.BufferedBytes = null;
            file.HasUnflushedChanges = false;
            _engine.RecordTrace(_host.Name, "fs", $"delete+fsync {key}");
        }
        else
        {
            file.BufferedBytes = null;
            file.HasUnflushedChanges = true;
            _engine.RecordTrace(_host.Name, "fs", $"delete {key} (buffered)");
        }
    }

    /// <summary>
    /// Simulates power-loss crash recovery on this host's disk: discards all unflushed writes,
    /// or deterministically leaves a torn prefix when <see cref="SimDiskConfig.TornWriteProbability"/> triggers.
    /// </summary>
    internal void SimulateCrash()
    {
        _engine.RecordResourceAccess(SimResourceKeys.ForFileSystem(_host.HostId), isWrite: true);
        foreach (var (key, file) in _files)
        {
            if (!file.HasUnflushedChanges)
            {
                continue;
            }

            _engine.RecordResourceAccess(SimResourceKeys.ForFile(_host.HostId, key), isWrite: true);

            if (file.BufferedBytes is { Length: > 1 } buffered &&
                Config.TornWriteProbability > 0.0)
            {
                if (_host.Random.NextBool(Config.TornWriteProbability))
                {
                    var durableLen = file.DurableBytes?.Length ?? 0;
                    var minCut = Math.Min(durableLen, buffered.Length - 1);
                    var cutPoint = _host.Random.NextInt(minCut + 1, buffered.Length);
                    file.DurableBytes = buffered[..cutPoint];
                    _engine.RecordTrace(_host.Name, "fs", $"torn-write {key} ({cutPoint}/{buffered.Length}B)");
                }
                else
                {
                    _engine.RecordTrace(_host.Name, "fs", $"crash-drop unflushed {key}");
                }
            }
            else
            {
                _engine.RecordTrace(_host.Name, "fs", $"crash-drop unflushed {key}");
            }

            file.BufferedBytes = null;
            file.HasUnflushedChanges = false;
        }
    }

    private void RecordFileMutation(string key)
    {
        _engine.RecordResourceAccess(SimResourceKeys.ForFile(_host.HostId, key), isWrite: true);
        _engine.RecordResourceAccess(SimResourceKeys.ForFileSystem(_host.HostId), isWrite: false);
    }

    private void ThrowIfDiskFull(string key)
    {
        if (Config.IsDiskFull)
        {
            _engine.RecordTrace(_host.Name, "fs", $"disk-full {key}");
            throw new IOException($"No space left on simulated device for host '{_host.Name}' (path '{key}').");
        }
    }

    private Task DelayDiskAsync(CancellationToken cancellationToken, bool isFsync = false)
    {
        TimeSpan delay;
        if (Config.MinLatency >= Config.MaxLatency)
        {
            delay = Config.MinLatency;
        }
        else
        {
            delay = _host.Random.NextTimeSpan(Config.MinLatency, Config.MaxLatency);
        }

        if (isFsync && Config.FsyncDelay is { } fsyncDelay && fsyncDelay > TimeSpan.Zero)
        {
            delay += fsyncDelay;
        }

        // Attribute disk I/O delay to the executing host so crashing that host drops its in-flight
        // disk continuations, while allowing the world driver (CurrentHost == null) to inspect a
        // crashed host's durable disk after Crash().
        var callerHost = SimContext.CurrentHost;
        return _engine.DelayAsync(delay, callerHost, SimEventKind.Io, cancellationToken);
    }

    private static string NormalizePath(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return path.Replace('\\', '/').TrimStart('/');
    }
}
