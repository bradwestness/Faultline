namespace Faultline.Interception;

/// <summary>
/// Interception targets for <see cref="File"/> APIs.
/// Routes file reads, writes, existence checks, and deletes to <see cref="SimHost.FileSystem"/>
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
}
