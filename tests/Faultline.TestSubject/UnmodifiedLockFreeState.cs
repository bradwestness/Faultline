namespace Faultline.TestSubject;

/// <summary>
/// Zero-Faultline-dependency lock-free and lock-based state machine used to verify
/// opt-in synchronous preemption injection end-to-end.
/// </summary>
public sealed class UnmodifiedLockFreeState
{
    private int _claimed;
    private int _claimCount;
    private int _casValue;
    private readonly object _monitorGate = new();
    private readonly Lock _lockGate = new();
    private readonly List<string> _lockOrder = [];
    private int _lockInitDone;
    private int _lockInitWinners;
    private int _monitorInitDone;
    private int _monitorInitWinners;
    private int _helperInitDone;
    private int _helperInitWinners;

    public int ClaimCount => Volatile.Read(ref _claimCount);

    public int CasValue => Volatile.Read(ref _casValue);

    public IReadOnlyList<string> LockOrder => _lockOrder;

    public int LockInitWinners => Volatile.Read(ref _lockInitWinners);

    public int MonitorInitWinners => Volatile.Read(ref _monitorInitWinners);

    public int HelperInitWinners => Volatile.Read(ref _helperInitWinners);

    /// <summary>
    /// Intentionally racy check-then-act using <see cref="Volatile.Read(ref int)"/> followed by
    /// <see cref="Volatile.Write(ref int, int)"/>. Without synchronous preemption points, two tasks
    /// running between awaits execute this atomically and never observe a double-claim.
    /// </summary>
    public void TryClaimRacy()
    {
        if (Volatile.Read(ref _claimed) == 0)
        {
            Volatile.Write(ref _claimed, 1);
            Interlocked.Increment(ref _claimCount);
        }
    }

    /// <summary>
    /// Lock-free compare-exchange increment loop; must remain linearizable even when preempted
    /// between <see cref="Volatile.Read(ref int)"/> and <see cref="Interlocked.CompareExchange(ref int, int, int)"/>.
    /// </summary>
    public int IncrementWithCasLoop()
    {
        while (true)
        {
            var current = Volatile.Read(ref _casValue);
            var next = current + 1;
            if (Interlocked.CompareExchange(ref _casValue, next, current) == current)
            {
                return next;
            }
        }
    }

    public void RecordUnderMonitor(string tag)
    {
        lock (_monitorGate)
        {
            _lockOrder.Add(tag);
        }
    }

    public void RecordUnderLock(string tag)
    {
        using (_lockGate.EnterScope())
        {
            _lockOrder.Add(tag);
        }
    }

    public bool TryInitUnderLock()
    {
        if (Volatile.Read(ref _lockInitDone) == 1)
        {
            return false;
        }

        lock (_lockGate)
        {
            if (_lockInitDone == 1)
            {
                return false;
            }

            Interlocked.Increment(ref _lockInitWinners);
            Volatile.Write(ref _lockInitDone, 1);
            return true;
        }
    }

    public bool TryInitUnderMonitor()
    {
        if (Volatile.Read(ref _monitorInitDone) == 1)
        {
            return false;
        }

        lock (_monitorGate)
        {
            if (_monitorInitDone == 1)
            {
                return false;
            }

            Interlocked.Increment(ref _monitorInitWinners);
            Volatile.Write(ref _monitorInitDone, 1);
            return true;
        }
    }

    public bool TryInitViaHelperUnderLock()
    {
        lock (_lockGate)
        {
            return TryCompleteHelperInit();
        }
    }

    public bool TryInitViaHelperUnderMonitor()
    {
        lock (_monitorGate)
        {
            return TryCompleteHelperInit();
        }
    }

    public void ThrowInsideLock()
    {
        lock (_lockGate)
        {
            throw new InvalidOperationException("boom inside lock");
        }
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private bool TryCompleteHelperInit()
    {
        if (Volatile.Read(ref _helperInitDone) == 1)
        {
            return false;
        }

        Interlocked.Increment(ref _helperInitWinners);
        Volatile.Write(ref _helperInitDone, 1);
        return true;
    }
}
