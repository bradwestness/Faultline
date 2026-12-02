namespace Faultline.TestSubject;

/// <summary>
/// Unmodified C# file I/O with ZERO dependency on Faultline, using standard <see cref="File"/> APIs.
/// </summary>
public static class UnmodifiedFileStore
{
    public static async Task<string> WriteAndReadTextAsync(string path, string content, CancellationToken ct = default)
    {
        await File.WriteAllTextAsync(path, content, ct);
        return await File.ReadAllTextAsync(path, ct);
    }

    public static async Task<byte[]> WriteAndReadBytesAsync(string path, byte[] data, CancellationToken ct = default)
    {
        await File.WriteAllBytesAsync(path, data, ct);
        return await File.ReadAllBytesAsync(path, ct);
    }

    public static bool CheckExists(string path) => File.Exists(path);

    public static void RemoveFile(string path) => File.Delete(path);
}
