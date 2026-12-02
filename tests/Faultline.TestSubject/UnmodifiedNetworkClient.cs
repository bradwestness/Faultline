namespace Faultline.TestSubject;

/// <summary>
/// Unmodified C# client code with ZERO dependency on Faultline, using standard
/// <see cref="HttpClient"/> and <see cref="CancellationTokenSource.CancelAfter(TimeSpan)"/>.
/// </summary>
public static class UnmodifiedNetworkClient
{
    public static async Task<string> FetchAsync(string url)
    {
        using var client = new HttpClient();
        return await client.GetStringAsync(url);
    }

    public static async Task<bool> WaitUntilCancelledAfterAsync(TimeSpan timeout)
    {
        using var cts = new CancellationTokenSource();
        cts.CancelAfter(timeout);

        try
        {
            await Task.Delay(TimeSpan.FromHours(1), cts.Token);
            return false;
        }
        catch (OperationCanceledException)
        {
            return true;
        }
    }
}
