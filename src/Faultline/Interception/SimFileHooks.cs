namespace Faultline.Interception;

/// <summary>
/// Interception targets for <see cref="File"/> and <see cref="FileStream"/> APIs.
/// Routes file reads, writes, streams, existence checks, and deletes to <see cref="SimHost.FileSystem"/>
/// when executing inside a Faultline simulation, or passes through to the real OS filesystem outside.
/// </summary>
public static class SimFileHooks
{
    public static Task<byte[]> ReadAllBytesAsync(string path, CancellationToken cancellationToken)
        => SimContext.CurrentHost is { } host
            ? host.FileSystem.ReadAllBytesAsync(path, cancellationToken)
            : File.ReadAllBytesAsync(path, cancellationToken);

    public static Task WriteAllBytesAsync(string path, byte[] bytes, CancellationToken cancellationToken)
        => SimContext.CurrentHost is { } host
            ? host.FileSystem.WriteAllBytesAsync(path, bytes, flush: true, cancellationToken)
            : File.WriteAllBytesAsync(path, bytes, cancellationToken);

    public static Task<string> ReadAllTextAsync(string path, CancellationToken cancellationToken)
        => SimContext.CurrentHost is { } host
            ? host.FileSystem.ReadAllTextAsync(path, cancellationToken)
            : File.ReadAllTextAsync(path, cancellationToken);

    public static Task WriteAllTextAsync(string path, string? contents, CancellationToken cancellationToken)
        => SimContext.CurrentHost is { } host
            ? host.FileSystem.WriteAllTextAsync(path, contents ?? string.Empty, flush: true, cancellationToken)
            : File.WriteAllTextAsync(path, contents, cancellationToken);

    public static bool Exists(string? path)
    {
        if (SimContext.CurrentHost is { } host)
        {
            return !string.IsNullOrWhiteSpace(path) && host.FileSystem.Exists(path);
        }

        return File.Exists(path);
    }

    public static void Delete(string path)
    {
        if (SimContext.CurrentHost is { } host)
        {
            _ = host.FileSystem.DeleteAsync(path, flush: true);
            return;
        }

        File.Delete(path);
    }

    public static FileStream Open(string path, FileMode mode)
        => CreateFileStream(path, mode);

    public static FileStream Open(string path, FileMode mode, FileAccess access)
        => CreateFileStream(path, mode, access);

    public static FileStream Open(string path, FileMode mode, FileAccess access, FileShare share)
        => CreateFileStream(path, mode, access, share);

    public static FileStream OpenRead(string path)
        => CreateFileStream(path, FileMode.Open, FileAccess.Read);

    public static FileStream OpenWrite(string path)
        => CreateFileStream(path, FileMode.OpenOrCreate, FileAccess.Write);

    public static FileStream Create(string path)
        => CreateFileStream(path, FileMode.Create, FileAccess.ReadWrite);

    public static FileStream CreateFileStream(string path, FileMode mode)
        => SimContext.CurrentHost is { } host
            ? host.FileSystem.OpenFileStream(path, mode, mode == FileMode.Append ? FileAccess.Write : FileAccess.ReadWrite)
            : new FileStream(path, mode);

    public static FileStream CreateFileStream(string path, FileMode mode, FileAccess access)
        => SimContext.CurrentHost is { } host
            ? host.FileSystem.OpenFileStream(path, mode, access)
            : new FileStream(path, mode, access);

    public static FileStream CreateFileStream(string path, FileMode mode, FileAccess access, FileShare share)
        => SimContext.CurrentHost is { } host
            ? host.FileSystem.OpenFileStream(path, mode, access)
            : new FileStream(path, mode, access, share);

    public static FileStream CreateFileStream(string path, FileMode mode, FileAccess access, FileShare share, int bufferSize)
        => SimContext.CurrentHost is { } host
            ? host.FileSystem.OpenFileStream(path, mode, access)
            : new FileStream(path, mode, access, share, bufferSize);

    public static FileStream CreateFileStream(string path, FileMode mode, FileAccess access, FileShare share, int bufferSize, bool useAsync)
        => SimContext.CurrentHost is { } host
            ? host.FileSystem.OpenFileStream(path, mode, access)
            : new FileStream(path, mode, access, share, bufferSize, useAsync);

    public static FileStream CreateFileStream(string path, FileMode mode, FileAccess access, FileShare share, int bufferSize, FileOptions options)
        => SimContext.CurrentHost is { } host
            ? host.FileSystem.OpenFileStream(path, mode, access)
            : new FileStream(path, mode, access, share, bufferSize, options);

    public static FileStream CreateFileStream(string path, FileStreamOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return SimContext.CurrentHost is { } host
            ? host.FileSystem.OpenFileStream(path, options.Mode, options.Access)
            : new FileStream(path, options);
    }
}
