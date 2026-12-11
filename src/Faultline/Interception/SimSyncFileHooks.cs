using System.Text;

namespace Faultline.Interception;

/// <summary>
/// Interception targets for synchronous <see cref="File"/> and <see cref="Directory"/> APIs.
/// Routes file and directory operations to <see cref="SimHost.FileSystem"/> inside a simulation,
/// or passes through to the real OS filesystem outside.
/// </summary>
public static class SimSyncFileHooks
{
    public static byte[] ReadAllBytes(string path)
    {
        if (SimContext.CurrentHost is { } host)
        {
            return host.FileSystem.ReadVisibleSnapshot(path)
                ?? throw new FileNotFoundException($"Simulated file '{path}' not found.", path);
        }

        return File.ReadAllBytes(path);
    }

    public static void WriteAllBytes(string path, byte[] bytes)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        if (SimContext.CurrentHost is { } host)
        {
            host.FileSystem.WriteSnapshot(path, bytes, flush: true);
            return;
        }

        File.WriteAllBytes(path, bytes);
    }

    public static string ReadAllText(string path)
        => ReadAllText(path, Encoding.UTF8);

    public static string ReadAllText(string path, Encoding encoding)
    {
        ArgumentNullException.ThrowIfNull(encoding);
        if (SimContext.CurrentHost is not null)
        {
            return encoding.GetString(ReadAllBytes(path));
        }

        return File.ReadAllText(path, encoding);
    }

    public static void WriteAllText(string path, string? contents)
        => WriteAllText(path, contents, Encoding.UTF8);

    public static void WriteAllText(string path, string? contents, Encoding encoding)
    {
        ArgumentNullException.ThrowIfNull(encoding);
        if (SimContext.CurrentHost is { } host)
        {
            host.FileSystem.WriteSnapshot(path, encoding.GetBytes(contents ?? string.Empty), flush: true);
            return;
        }

        File.WriteAllText(path, contents, encoding);
    }

    public static string[] ReadAllLines(string path)
        => ReadAllLines(path, Encoding.UTF8);

    public static string[] ReadAllLines(string path, Encoding encoding)
    {
        ArgumentNullException.ThrowIfNull(encoding);
        if (SimContext.CurrentHost is not null)
        {
            return SimFileHooks.SplitLines(ReadAllText(path, encoding));
        }

        return File.ReadAllLines(path, encoding);
    }

    public static void WriteAllLines(string path, IEnumerable<string> contents)
        => WriteAllLines(path, contents, Encoding.UTF8);

    public static void WriteAllLines(string path, IEnumerable<string> contents, Encoding encoding)
    {
        ArgumentNullException.ThrowIfNull(contents);
        ArgumentNullException.ThrowIfNull(encoding);
        if (SimContext.CurrentHost is not null)
        {
            WriteAllText(path, SimFileHooks.JoinLines(contents), encoding);
            return;
        }

        File.WriteAllLines(path, contents, encoding);
    }

    public static void Move(string sourceFileName, string destFileName)
        => Move(sourceFileName, destFileName, overwrite: false);

    public static void Move(string sourceFileName, string destFileName, bool overwrite)
    {
        if (SimContext.CurrentHost is { } host)
        {
            var data = host.FileSystem.ReadVisibleSnapshot(sourceFileName)
                ?? throw new FileNotFoundException($"Simulated file '{sourceFileName}' not found.", sourceFileName);
            if (!overwrite && host.FileSystem.Exists(destFileName))
            {
                throw new IOException($"Simulated destination file '{destFileName}' already exists.");
            }

            host.FileSystem.WriteSnapshot(destFileName, data, flush: true);
            host.FileSystem.DeleteSync(sourceFileName);
            return;
        }

        File.Move(sourceFileName, destFileName, overwrite);
    }

    public static void Copy(string sourceFileName, string destFileName)
        => Copy(sourceFileName, destFileName, overwrite: false);

    public static void Copy(string sourceFileName, string destFileName, bool overwrite)
    {
        if (SimContext.CurrentHost is { } host)
        {
            var data = host.FileSystem.ReadVisibleSnapshot(sourceFileName)
                ?? throw new FileNotFoundException($"Simulated file '{sourceFileName}' not found.", sourceFileName);
            if (!overwrite && host.FileSystem.Exists(destFileName))
            {
                throw new IOException($"Simulated destination file '{destFileName}' already exists.");
            }

            host.FileSystem.WriteSnapshot(destFileName, data, flush: true);
            return;
        }

        File.Copy(sourceFileName, destFileName, overwrite);
    }

    public static bool DirectoryExists(string? path)
        => SimContext.CurrentHost is { } host
            ? host.FileSystem.DirectoryExistsSync(path)
            : Directory.Exists(path);

    public static DirectoryInfo CreateDirectory(string path)
    {
        if (SimContext.CurrentHost is { } host)
        {
            host.FileSystem.CreateDirectorySync(path);
            return new DirectoryInfo(path);
        }

        return Directory.CreateDirectory(path);
    }

    public static void DeleteDirectory(string path)
        => DeleteDirectory(path, recursive: false);

    public static void DeleteDirectory(string path, bool recursive)
    {
        if (SimContext.CurrentHost is { } host)
        {
            host.FileSystem.DeleteDirectorySync(path, recursive);
            return;
        }

        Directory.Delete(path, recursive);
    }

    public static string[] GetFiles(string path)
        => GetFiles(path, "*", SearchOption.TopDirectoryOnly);

    public static string[] GetFiles(string path, string searchPattern)
        => GetFiles(path, searchPattern, SearchOption.TopDirectoryOnly);

    public static string[] GetFiles(string path, string searchPattern, SearchOption searchOption)
        => SimContext.CurrentHost is { } host
            ? host.FileSystem.ListDirectoryFilesSync(path, fileName => MatchesWildcard(fileName, searchPattern), searchOption)
            : Directory.GetFiles(path, searchPattern, searchOption);

    public static IEnumerable<string> EnumerateFiles(string path)
        => EnumerateFiles(path, "*", SearchOption.TopDirectoryOnly);

    public static IEnumerable<string> EnumerateFiles(string path, string searchPattern)
        => EnumerateFiles(path, searchPattern, SearchOption.TopDirectoryOnly);

    public static IEnumerable<string> EnumerateFiles(string path, string searchPattern, SearchOption searchOption)
        => SimContext.CurrentHost is { } host
            ? host.FileSystem.ListDirectoryFilesSync(path, fileName => MatchesWildcard(fileName, searchPattern), searchOption)
            : Directory.EnumerateFiles(path, searchPattern, searchOption);

    private static bool MatchesWildcard(string text, string pattern)
    {
        if (string.IsNullOrEmpty(pattern) || pattern is "*" or "*.*")
        {
            return true;
        }

        var ti = 0;
        var pi = 0;
        var starIdx = -1;
        var matchIdx = 0;
        while (ti < text.Length)
        {
            if (pi < pattern.Length && (pattern[pi] == '?' || pattern[pi] == text[ti]))
            {
                ti++;
                pi++;
            }
            else if (pi < pattern.Length && pattern[pi] == '*')
            {
                starIdx = pi++;
                matchIdx = ti;
            }
            else if (starIdx != -1)
            {
                pi = starIdx + 1;
                ti = ++matchIdx;
            }
            else
            {
                return false;
            }
        }

        while (pi < pattern.Length && pattern[pi] == '*')
        {
            pi++;
        }

        return pi == pattern.Length;
    }
}
