namespace Faultline.TestSubject;

/// <summary>
/// Minimal deadline watchdog fixture with a fixed <see cref="Interlocked.Exchange(ref int, int)"/>
/// arbitration path and a buggy split <see cref="Volatile.Read(ref int)"/> /
/// <see cref="Volatile.Write(ref int, int)"/> mutation for preemption-exploration testing.
/// </summary>
public sealed class UnmodifiedWatchdog(bool useSplitVolatileMutation, bool useVolatileKeywordField = false)
{
    private int _state; // 0 = pending, 1 = completed, 2 = withdrawn
    private volatile int _volatileFieldState;
    private int _winnerCount;

    public int State => useVolatileKeywordField ? _volatileFieldState : Volatile.Read(ref _state);

    public int WinnerCount => Volatile.Read(ref _winnerCount);

    public bool TryComplete() => TryClaim(targetState: 1);

    public bool TryWithdraw() => TryClaim(targetState: 2);

    private bool TryClaim(int targetState)
    {
        if (useVolatileKeywordField)
        {
            if (_volatileFieldState != 0)
            {
                return false;
            }

            _volatileFieldState = targetState;
            Interlocked.Increment(ref _winnerCount);
            return true;
        }

        if (useSplitVolatileMutation)
        {
            if (Volatile.Read(ref _state) != 0)
            {
                return false;
            }

            Volatile.Write(ref _state, targetState);
            Interlocked.Increment(ref _winnerCount);
            return true;
        }

        if (Interlocked.CompareExchange(ref _state, targetState, 0) != 0)
        {
            return false;
        }

        Interlocked.Increment(ref _winnerCount);
        return true;
    }

    public async Task<bool> RunDeadlineAsync(TimeSpan deadline, CancellationToken ct)
    {
        await Task.Delay(deadline, ct);
        return TryComplete();
    }

    public async Task<bool> RunWithdrawalAsync(TimeSpan at, CancellationToken ct)
    {
        await Task.Delay(at, ct);
        return TryWithdraw();
    }
}
