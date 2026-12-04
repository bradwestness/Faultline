namespace Faultline.TestSubject;

/// <summary>
/// Minimal versioned cache and callback-driven HTTP token manager fixtures (zero Faultline references)
/// for cross-TFM determinism and net11.0 runtime-async testing.
/// </summary>
public sealed class UnmodifiedVersionedCache : IDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private Task<string>? _inFlightLoad;
    private string? _cachedValue;
    private long _version;

    public long Version => Volatile.Read(ref _version);

    public string? CachedValue => Volatile.Read(ref _cachedValue);

    public async Task<string> GetOrLoadAsync(Func<Task<string>> loader, CancellationToken ct)
    {
        Task<string> loadTask;
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_cachedValue is not null)
            {
                return _cachedValue;
            }

            _inFlightLoad ??= RunLoadAsync(loader);
            loadTask = _inFlightLoad;
        }
        finally
        {
            _gate.Release();
        }

        return await loadTask.WaitAsync(ct).ConfigureAwait(false);
    }

    public async Task PublishNewerVersionAsync(string newerValue, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            _version++;
            _cachedValue = newerValue;
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<string> RunLoadAsync(Func<Task<string>> loader)
    {
        var startVersion = Volatile.Read(ref _version);
        var loaded = await loader().ConfigureAwait(false);
        await _gate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
        try
        {
            if (_version == startVersion)
            {
                _cachedValue = loaded;
            }

            _inFlightLoad = null;
            return _cachedValue ?? loaded;
        }
        finally
        {
            _gate.Release();
        }
    }

    public void Dispose() => _gate.Dispose();
}

public sealed class UnmodifiedTokenManager(
    Func<CancellationToken, Task<(string Token, TimeSpan Lifetime)>> fetchCallback,
    TimeProvider? timeProvider = null) : IAsyncDisposable
{
    private readonly TimeProvider _time = timeProvider ?? TimeProvider.System;
    private readonly SemaphoreSlim _refreshGate = new(1, 1);
    private readonly CancellationTokenSource _disposeCts = new();
    private Task<string>? _inFlightRefresh;
    private string? _token;
    private DateTimeOffset _expiresAt;
    private Task? _backgroundRefresh;

    public int RefreshCount { get; private set; }

    public async Task<string> GetTokenAsync(TimeSpan timeout, CancellationToken ct)
    {
        var now = _time.GetUtcNow();
        if (_token is not null && now < _expiresAt)
        {
            return _token;
        }

        Task<string> refreshTask;
        await _refreshGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            now = _time.GetUtcNow();
            if (_token is not null && now < _expiresAt)
            {
                return _token;
            }

            _inFlightRefresh ??= RefreshCoreAsync(_disposeCts.Token);
            refreshTask = _inFlightRefresh;
        }
        finally
        {
            _refreshGate.Release();
        }

        return await refreshTask.WaitAsync(timeout, _time, ct).ConfigureAwait(false);
    }

    public void StartProactiveRefresh(TimeSpan interval)
    {
        _backgroundRefresh = Task.Run(async () =>
        {
            while (!_disposeCts.IsCancellationRequested)
            {
                try
                {
                    await Task.Delay(interval, _time, _disposeCts.Token).ConfigureAwait(false);
                    _ = await GetTokenAsync(TimeSpan.FromSeconds(5), _disposeCts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (_disposeCts.IsCancellationRequested)
                {
                    break;
                }
            }
        });
    }

    private async Task<string> RefreshCoreAsync(CancellationToken shutdownToken)
    {
        try
        {
            RefreshCount++;
            var (token, lifetime) = await fetchCallback(shutdownToken).ConfigureAwait(false);
            _token = token;
            _expiresAt = _time.GetUtcNow() + lifetime;
            return token;
        }
        finally
        {
            await _refreshGate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
            try
            {
                _inFlightRefresh = null;
            }
            finally
            {
                _refreshGate.Release();
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _disposeCts.CancelAsync().ConfigureAwait(false);
        if (_backgroundRefresh is not null)
        {
            try
            {
                await _backgroundRefresh.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Expected on shutdown.
            }
        }

        _disposeCts.Dispose();
        _refreshGate.Dispose();
    }

    /// <summary>
    /// Exercises <see cref="TaskCreationOptions.RunContinuationsAsynchronously"/> on both generic and
    /// non-generic <see cref="TaskCompletionSource"/> inside a rewritten async method (compiled with
    /// <c>runtime-async=on</c> on net11.0) alongside <see cref="Task.Delay(TimeSpan, CancellationToken)"/>
    /// and <see cref="Task.WaitAsync(CancellationToken)"/>.
    /// </summary>
    public static async Task<(string Token, int ThreadId)> RunCallbackRefreshWithRcaGateAsync(CancellationToken ct)
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var gate = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);

        var producer = Task.Run(async () =>
        {
            await started.Task;
            await Task.Delay(TimeSpan.FromMilliseconds(5), ct);
            gate.TrySetResult("fresh-token");
        }, ct);

        await Task.Delay(TimeSpan.FromMilliseconds(2), ct);
        started.TrySetResult();

        var token = await gate.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
        await producer;
        return (token, Environment.CurrentManagedThreadId);
    }
}
