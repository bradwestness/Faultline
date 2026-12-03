using System.Globalization;
using System.Reflection;

namespace Faultline;

/// <summary>
/// Kind of fault injected during an await-point sweep.
/// </summary>
public enum SimFaultKind
{
    /// <summary>
    /// Cancels the scenario's <see cref="CancellationTokenSource"/> at the target await point.
    /// </summary>
    Cancellation,

    /// <summary>
    /// Throws a configured exception from the target simulated await point.
    /// </summary>
    Exception,
}

/// <summary>
/// Controls deterministic await-point counting and fault injection (cancellation or exception)
/// on a <see cref="SimEngine"/> for exhaustive cleanup-path testing.
/// </summary>
public sealed class SimAwaitFaultController
{
    private readonly SimEngine _engine;
    private bool _active;
    private SimFaultKind _mode;
    private int? _targetAwaitPoint;
    private CancellationTokenSource? _cancellationSource;
    private Func<Exception>? _exceptionFactory;

    internal SimAwaitFaultController(SimEngine engine)
    {
        _engine = engine;
    }

    public int ObservedAwaitPoints { get; private set; }

    public int? TargetAwaitPoint => _targetAwaitPoint;

    public bool FaultInjected { get; private set; }

    public string? LastFaultSite { get; private set; }

    public Exception? InjectedException { get; private set; }

    /// <summary>
    /// Enables counting await points of the specified <paramref name="kind"/> without injecting a fault.
    /// </summary>
    public void EnableCounting(SimFaultKind kind)
    {
        Reset();
        _active = true;
        _mode = kind;
    }

    /// <summary>
    /// Cancels <paramref name="cancellationTokenSource"/> when the <paramref name="awaitPoint"/>-th
    /// (1-based) await continuation resumes.
    /// </summary>
    public void InjectCancellationAt(int awaitPoint, CancellationTokenSource cancellationTokenSource)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(awaitPoint);
        ArgumentNullException.ThrowIfNull(cancellationTokenSource);

        Reset();
        _active = true;
        _mode = SimFaultKind.Cancellation;
        _targetAwaitPoint = awaitPoint;
        _cancellationSource = cancellationTokenSource;
    }

    /// <summary>
    /// Faults the <paramref name="awaitPoint"/>-th (1-based) simulated await point with the exception
    /// returned by <paramref name="exceptionFactory"/>.
    /// </summary>
    public void InjectExceptionAt(int awaitPoint, Func<Exception> exceptionFactory)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(awaitPoint);
        ArgumentNullException.ThrowIfNull(exceptionFactory);

        Reset();
        _active = true;
        _mode = SimFaultKind.Exception;
        _targetAwaitPoint = awaitPoint;
        _exceptionFactory = exceptionFactory;
    }

    /// <summary>
    /// Stops counting and injecting faults while preserving recorded telemetry (<see cref="ObservedAwaitPoints"/>,
    /// <see cref="LastFaultSite"/>, <see cref="InjectedException"/>).
    /// </summary>
    public void Pause()
    {
        _active = false;
    }

    /// <summary>
    /// Clears all active fault injection state and counters.
    /// </summary>
    public void Reset()
    {
        _active = false;
        _targetAwaitPoint = null;
        _cancellationSource = null;
        _exceptionFactory = null;
        ObservedAwaitPoints = 0;
        FaultInjected = false;
        LastFaultSite = null;
        InjectedException = null;
    }

    internal void OnContinuationResuming(SimHost? host, Delegate continuation, object? state)
    {
        if (!_active || _mode != SimFaultKind.Cancellation)
        {
            return;
        }

        ObservedAwaitPoints++;
        if (_targetAwaitPoint != ObservedAwaitPoints || FaultInjected || _cancellationSource is null)
        {
            return;
        }

        FaultInjected = true;
        var site = FormatSite(host, DescribeContinuation(continuation, state));
        LastFaultSite = site;
        _engine.RecordTrace(host?.Name, "fault-sweep", $"cancel at await #{ObservedAwaitPoints} ({site})");

        if (!_cancellationSource.IsCancellationRequested)
        {
            SimEngine.CompleteDeterministically(_cancellationSource.Cancel);
        }
    }

    internal Exception? TryTakeInjectedException(SimHost? host, string operationName)
    {
        if (!_active || _mode != SimFaultKind.Exception)
        {
            return null;
        }

        ObservedAwaitPoints++;
        if (_targetAwaitPoint != ObservedAwaitPoints || FaultInjected || _exceptionFactory is null)
        {
            return null;
        }

        FaultInjected = true;
        var exception = _exceptionFactory();
        InjectedException = exception;
        var site = FormatSite(host, operationName);
        LastFaultSite = site;
        _engine.RecordTrace(host?.Name, "fault-sweep", $"throw {exception.GetType().Name} at await #{ObservedAwaitPoints} ({site})");
        return exception;
    }

    private string FormatSite(SimHost? host, string siteName)
        => string.Create(
            CultureInfo.InvariantCulture,
            $"host={host?.Name ?? "world"}, step={_engine.StepCount}, site={siteName}");

    internal static string DescribeContinuation(Delegate continuation, object? state)
    {
        if (state is Delegate stateDelegate)
        {
            if (TryDescribeStateMachine(stateDelegate.Target?.GetType()) is { } stateDelegateTarget)
            {
                return stateDelegateTarget;
            }

            if (TryDescribeMethod(stateDelegate.Method) is { } stateDelegateMethod)
            {
                return stateDelegateMethod;
            }
        }

        if (TryDescribeStateMachine(state?.GetType()) is { } stateDesc)
        {
            return stateDesc;
        }

        if (TryDescribeStateMachine(continuation.Target?.GetType()) is { } targetDesc)
        {
            return targetDesc;
        }

        return TryDescribeMethod(continuation.Method) ?? continuation.Method.Name;
    }

    private static string? TryDescribeMethod(MethodInfo method)
    {
        var declaring = method.DeclaringType;
        var methodName = method.Name;

        // Clean up compiler-generated lambda method names like "<MyMethod>b__0".
        var open = methodName.IndexOf('<');
        var close = methodName.IndexOf('>');
        if (open >= 0 && close > open + 1)
        {
            var extracted = methodName[(open + 1)..close];
            if (!string.Equals(extracted, ".cctor", StringComparison.Ordinal))
            {
                methodName = extracted;
            }
        }

        while (declaring is not null && declaring.Name.StartsWith("<>", StringComparison.Ordinal))
        {
            declaring = declaring.DeclaringType;
        }

        return declaring is null ? methodName : $"{declaring.Name}.{methodName}";
    }

    private static string? TryDescribeStateMachine(Type? type)
    {
        if (type is null)
        {
            return null;
        }

        // Unwrap AsyncStateMachineBox<TStateMachine> or similar generic wrappers.
        if (type.IsGenericType && type.Name.Contains("StateMachine", StringComparison.Ordinal))
        {
            var args = type.GetGenericArguments();
            if (args.Length > 0)
            {
                type = args[^1];
            }
        }

        var name = type.Name;
        var open = name.IndexOf('<');
        var close = name.IndexOf('>');
        if (open >= 0 && close > open + 1)
        {
            var methodName = name[(open + 1)..close];
            var owner = type.DeclaringType;
            while (owner is not null && owner.Name.StartsWith("<>", StringComparison.Ordinal))
            {
                owner = owner.DeclaringType;
            }

            return owner is null ? methodName : $"{owner.Name}.{methodName}";
        }

        return null;
    }
}
