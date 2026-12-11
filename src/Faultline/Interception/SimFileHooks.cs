using System.Text;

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

    public static Task WriteAllBytesAsync(string path, ReadOnlyMemory<byte> bytes, CancellationToken cancellationToken)
        => SimContext.CurrentHost is { } host
            ? host.FileSystem.WriteAllBytesAsync(path, bytes.ToArray(), flush: true, cancellationToken)
            : File.WriteAllBytesAsync(path, bytes, cancellationToken);

    public static Task<string> ReadAllTextAsync(string path, CancellationToken cancellationToken)
        => SimContext.CurrentHost is { } host
            ? host.FileSystem.ReadAllTextAsync(path, cancellationToken)
            : File.ReadAllTextAsync(path, cancellationToken);

    public static async Task<string> ReadAllTextAsync(string path, Encoding encoding, CancellationToken cancellationToken)
    {
        if (SimContext.CurrentHost is { } host)
        {
            ArgumentNullException.ThrowIfNull(encoding);
            var bytes = await host.FileSystem.ReadAllBytesAsync(path, cancellationToken);
            return encoding.GetString(bytes);
        }

        return await File.ReadAllTextAsync(path, encoding, cancellationToken);
    }

    public static Task WriteAllTextAsync(string path, string? contents, CancellationToken cancellationToken)
        => SimContext.CurrentHost is { } host
            ? host.FileSystem.WriteAllTextAsync(path, contents ?? string.Empty, flush: true, cancellationToken)
            : File.WriteAllTextAsync(path, contents, cancellationToken);

    public static Task WriteAllTextAsync(string path, string? contents, Encoding encoding, CancellationToken cancellationToken)
    {
        if (SimContext.CurrentHost is { } host)
        {
            ArgumentNullException.ThrowIfNull(encoding);
            return host.FileSystem.WriteAllBytesAsync(path, encoding.GetBytes(contents ?? string.Empty), flush: true, cancellationToken);
        }

        return File.WriteAllTextAsync(path, contents, encoding, cancellationToken);
    }

    public static Task WriteAllTextAsync(string path, ReadOnlyMemory<char> contents, CancellationToken cancellationToken)
        => SimContext.CurrentHost is not null
            ? WriteAllTextAsync(path, contents.ToString(), cancellationToken)
            : File.WriteAllTextAsync(path, contents, cancellationToken);

    public static Task WriteAllTextAsync(string path, ReadOnlyMemory<char> contents, Encoding encoding, CancellationToken cancellationToken)
        => SimContext.CurrentHost is not null
            ? WriteAllTextAsync(path, contents.ToString(), encoding, cancellationToken)
            : File.WriteAllTextAsync(path, contents, encoding, cancellationToken);

    public static Task<string[]> ReadAllLinesAsync(string path, CancellationToken cancellationToken)
        => ReadAllLinesAsync(path, Encoding.UTF8, cancellationToken);

    public static async Task<string[]> ReadAllLinesAsync(string path, Encoding encoding, CancellationToken cancellationToken)
    {
        if (SimContext.CurrentHost is { } host)
        {
            ArgumentNullException.ThrowIfNull(encoding);
            var text = encoding.GetString(await host.FileSystem.ReadAllBytesAsync(path, cancellationToken));
            return SplitLines(text);
        }

        return await File.ReadAllLinesAsync(path, encoding, cancellationToken);
    }

    public static Task WriteAllLinesAsync(string path, IEnumerable<string> contents, CancellationToken cancellationToken)
        => WriteAllLinesAsync(path, contents, Encoding.UTF8, cancellationToken);

    public static Task WriteAllLinesAsync(string path, IEnumerable<string> contents, Encoding encoding, CancellationToken cancellationToken)
    {
        if (SimContext.CurrentHost is { } host)
        {
            ArgumentNullException.ThrowIfNull(contents);
            ArgumentNullException.ThrowIfNull(encoding);
            var joined = JoinLines(contents);
            return host.FileSystem.WriteAllBytesAsync(path, encoding.GetBytes(joined), flush: true, cancellationToken);
        }

        return File.WriteAllLinesAsync(path, contents, encoding, cancellationToken);
    }

    public static Task AppendAllTextAsync(string path, string? contents, CancellationToken cancellationToken)
        => AppendAllTextAsync(path, contents, Encoding.UTF8, cancellationToken);

    public static async Task AppendAllTextAsync(string path, string? contents, Encoding encoding, CancellationToken cancellationToken)
    {
        if (SimContext.CurrentHost is { } host)
        {
            ArgumentNullException.ThrowIfNull(encoding);
            var existing = host.FileSystem.Exists(path)
                ? await host.FileSystem.ReadAllBytesAsync(path, cancellationToken)
                : [];
            var appended = encoding.GetBytes(contents ?? string.Empty);
            var combined = new byte[existing.Length + appended.Length];
            Buffer.BlockCopy(existing, 0, combined, 0, existing.Length);
            Buffer.BlockCopy(appended, 0, combined, existing.Length, appended.Length);
            await host.FileSystem.WriteAllBytesAsync(path, combined, flush: true, cancellationToken);
            return;
        }

        await File.AppendAllTextAsync(path, contents, encoding, cancellationToken);
    }

    public static Task AppendAllTextAsync(string path, ReadOnlyMemory<char> contents, CancellationToken cancellationToken)
        => SimContext.CurrentHost is not null
            ? AppendAllTextAsync(path, contents.ToString(), cancellationToken)
            : File.AppendAllTextAsync(path, contents, cancellationToken);

    public static Task AppendAllTextAsync(string path, ReadOnlyMemory<char> contents, Encoding encoding, CancellationToken cancellationToken)
        => SimContext.CurrentHost is not null
            ? AppendAllTextAsync(path, contents.ToString(), encoding, cancellationToken)
            : File.AppendAllTextAsync(path, contents, encoding, cancellationToken);

    public static Task AppendAllLinesAsync(string path, IEnumerable<string> contents, CancellationToken cancellationToken)
        => AppendAllLinesAsync(path, contents, Encoding.UTF8, cancellationToken);

    public static Task AppendAllLinesAsync(string path, IEnumerable<string> contents, Encoding encoding, CancellationToken cancellationToken)
    {
        if (SimContext.CurrentHost is not null)
        {
            ArgumentNullException.ThrowIfNull(contents);
            return AppendAllTextAsync(path, JoinLines(contents), encoding, cancellationToken);
        }

        return File.AppendAllLinesAsync(path, contents, encoding, cancellationToken);
    }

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

    public static FileStream Open(string path, FileStreamOptions options)
        => CreateFileStream(path, options);

    public static FileStream OpenRead(string path)
        => CreateFileStream(path, FileMode.Open, FileAccess.Read);

    public static FileStream OpenWrite(string path)
        => CreateFileStream(path, FileMode.OpenOrCreate, FileAccess.Write);

    public static FileStream Create(string path)
        => CreateFileStream(path, FileMode.Create, FileAccess.ReadWrite);

    public static FileStream Create(string path, int bufferSize)
        => CreateFileStream(path, FileMode.Create, FileAccess.ReadWrite, FileShare.None, bufferSize);

    public static FileStream Create(string path, int bufferSize, FileOptions options)
        => CreateFileStream(path, FileMode.Create, FileAccess.ReadWrite, FileShare.None, bufferSize, options);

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

    internal static string[] SplitLines(string text)
    {
        var lines = new List<string>();
        using var reader = new StringReader(text);
        while (reader.ReadLine() is { } line)
        {
            lines.Add(line);
        }

        return [.. lines];
    }

    internal static string JoinLines(IEnumerable<string> contents)
    {
        var sb = new StringBuilder();
        foreach (var line in contents)
        {
            sb.AppendLine(line);
        }

        return sb.ToString();
    }
}
