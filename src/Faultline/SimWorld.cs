using System.Reflection;
using Faultline.Interception;
using Faultline.Network;

namespace Faultline;

/// <summary>
/// Top-level entry point for running deterministic simulations in Faultline.
/// </summary>
public sealed class SimWorld
{
    private readonly Dictionary<string, SimHost> _hosts = new(StringComparer.Ordinal);
    private int _nextHostId;

    public SimWorld(SimWorldOptions? options = null)
    {
        Options = options ?? new SimWorldOptions();
        Engine = new SimEngine(Options) { World = this };
        Network = new SimNetwork(this, Engine);
    }

    public SimWorld(ulong seed)
        : this(new SimWorldOptions { Seed = seed })
    {
    }

    public SimWorldOptions Options { get; }

    public SimEngine Engine { get; }

    public SimNetwork Network { get; }

    public ulong Seed => Engine.Seed;

    public DateTimeOffset CurrentTime => Engine.CurrentTime;

    public TimeSpan Elapsed => Engine.Elapsed;

    public long StepCount => Engine.StepCount;

    public SimClock Clock => Engine.Clock;

    public SimRandom Random => Engine.Random;

    public SimTrace? Trace => Engine.Trace;

    public int PendingTimerCount => Engine.PendingTimerCount;

    public int PendingIoCount => Engine.PendingIoCount;

    public bool IsQuiescent => Engine.IsQuiescent;

    public SimScheduleId? ActiveSchedule => Engine.ActiveSchedule;

    public SimScheduleId? ExecutedSchedule => Engine.ExecutedSchedule;

    public IReadOnlyList<SimScheduleDecisionPoint> ObservedDecisionPoints => Engine.ObservedDecisionPoints;

    public SimScheduleDependencyReport? ScheduleDependencies => Engine.ScheduleDependencies;

    public IReadOnlyDictionary<string, SimHost> Hosts => _hosts;

    /// <summary>
    /// Returns <see langword="true"/> when <paramref name="assembly"/> has been instrumented
    /// by <c>Faultline.Rewriter</c> (stamped with <see cref="FaultlineRewrittenAttribute"/>).
    /// </summary>
    public static bool IsAssemblyRewritten(Assembly assembly)
    {
        ArgumentNullException.ThrowIfNull(assembly);
        return assembly.IsDefined(typeof(FaultlineRewrittenAttribute), inherit: false);
    }

    /// <summary>
    /// Returns <see langword="true"/> when the assembly defining <typeparamref name="T"/> has
    /// been instrumented by <c>Faultline.Rewriter</c>.
    /// </summary>
    public static bool IsAssemblyRewritten<T>() => IsAssemblyRewritten(typeof(T).Assembly);

    /// <summary>
    /// Throws <see cref="InvalidOperationException"/> if <paramref name="assembly"/> has not been
    /// instrumented by <c>Faultline.Rewriter</c>.
    /// </summary>
    public static void AssertAssemblyRewritten(Assembly assembly)
    {
        ArgumentNullException.ThrowIfNull(assembly);
        if (!IsAssemblyRewritten(assembly))
        {
            var name = assembly.GetName().Name ?? assembly.FullName ?? "<unknown>";
            throw new InvalidOperationException(
                $"Assembly '{name}' has not been rewritten by Faultline.Rewriter (missing [FaultlineRewrittenAttribute]). "
                + $"Install the 'Faultline.Rewriter' NuGet package and add '{name}' to <FaultlineRewriteAssemblies> "
                + "so BCL calls (Task.Delay, DateTime, Random, Guid, etc.) are intercepted during simulation.");
        }
    }

    /// <summary>
    /// Throws <see cref="InvalidOperationException"/> if the assembly defining <typeparamref name="T"/>
    /// has not been instrumented by <c>Faultline.Rewriter</c>.
    /// </summary>
    public static void AssertAssemblyRewritten<T>() => AssertAssemblyRewritten(typeof(T).Assembly);

    public SimHost AddHost(
        string name,
        Func<SimHost, Task>? entrypoint = null,
        TimeSpan clockOffset = default,
        double clockDriftPpm = 0.0)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (_hosts.ContainsKey(name))
        {
            throw new InvalidOperationException($"A host named '{name}' already exists in this simulation.");
        }

        var host = new SimHost(Engine, ++_nextHostId, name, entrypoint, clockOffset, clockDriftPpm);
        _hosts.Add(name, host);
        host.Start();
        return host;
    }

    public SimHost GetHost(string name) => _hosts[name];

    public Task DelayAsync(TimeSpan delay, CancellationToken cancellationToken = default)
        => Engine.DelayAsync(delay, host: null, cancellationToken);

    public Task YieldAsync() => Engine.YieldAsync(host: null);

    /// <summary>
    /// Asserts that <paramref name="condition"/> becomes <see langword="true"/> within
    /// <paramref name="within"/> of virtual time, throwing <see cref="SimLivenessException"/>
    /// with the reproduction seed and failing trace if the budget expires first.
    /// </summary>
    public Task AssertProgressAsync(Func<bool> condition, TimeSpan within, string? description = null)
        => Engine.AssertProgressAsync(condition, within, description);

    /// <summary>
    /// Asserts that <paramref name="task"/> completes within <paramref name="within"/> of virtual time,
    /// throwing <see cref="SimLivenessException"/> if the budget expires first.
    /// Propagates any exception thrown by <paramref name="task"/> once it completes.
    /// </summary>
    public async Task AssertProgressAsync(Task task, TimeSpan within, string? description = null)
    {
        ArgumentNullException.ThrowIfNull(task);
        MarkHostTaskObserved(task);
        await Engine.AssertProgressAsync(() => task.IsCompleted, within, description);
        await task;
    }

    /// <summary>
    /// Asserts that <paramref name="task"/> completes within <paramref name="within"/> of virtual time
    /// and returns its result, throwing <see cref="SimLivenessException"/> if the budget expires first.
    /// </summary>
    public async Task<T> AssertProgressAsync<T>(Task<T> task, TimeSpan within, string? description = null)
    {
        ArgumentNullException.ThrowIfNull(task);
        MarkHostTaskObserved(task);
        await Engine.AssertProgressAsync(() => task.IsCompleted, within, description);
        return await task;
    }

    /// <summary>
    /// Suspends until the simulation reaches quiescence — no ready continuations and no in-flight
    /// network or disk I/O remain (only idle timers or nothing remain).
    /// </summary>
    public Task WaitForQuiescenceAsync() => Engine.WaitForQuiescenceAsync();

    /// <summary>
    /// Asserts that <paramref name="condition"/> becomes <see langword="true"/> before the simulation
    /// reaches quiescence (no ready continuations and no in-flight I/O remain, even if idle timers
    /// are still scheduled). Throws <see cref="SimLivenessException"/> if quiescence is reached while
    /// <paramref name="condition"/> is still <see langword="false"/>.
    /// </summary>
    public Task AssertProgressBeforeQuiescenceAsync(Func<bool> condition, string? description = null)
        => Engine.AssertProgressBeforeQuiescenceAsync(condition, description);

    /// <summary>
    /// Asserts that <paramref name="task"/> completes before the simulation reaches quiescence
    /// (only idle timers or nothing remain). Throws <see cref="SimLivenessException"/> if quiescence
    /// is reached while <paramref name="task"/> is still pending.
    /// </summary>
    public async Task AssertProgressBeforeQuiescenceAsync(Task task, string? description = null)
    {
        ArgumentNullException.ThrowIfNull(task);
        MarkHostTaskObserved(task);
        await Engine.AssertProgressBeforeQuiescenceAsync(() => task.IsCompleted, description);
        await task;
    }

    /// <summary>
    /// Asserts that <paramref name="task"/> completes before the simulation reaches quiescence
    /// and returns its result. Throws <see cref="SimLivenessException"/> if quiescence is reached
    /// while <paramref name="task"/> is still pending.
    /// </summary>
    public async Task<T> AssertProgressBeforeQuiescenceAsync<T>(Task<T> task, string? description = null)
    {
        ArgumentNullException.ThrowIfNull(task);
        MarkHostTaskObserved(task);
        await Engine.AssertProgressBeforeQuiescenceAsync(() => task.IsCompleted, description);
        return await task;
    }

    public void Run(Func<SimWorld, Task> scenario)
    {
        ArgumentNullException.ThrowIfNull(scenario);
        VerifyRewrittenAssembliesBeforeRun();
        Engine.Run(() => scenario(this));
        CheckForHostFaults();
    }

    public T Run<T>(Func<SimWorld, Task<T>> scenario)
    {
        ArgumentNullException.ThrowIfNull(scenario);
        VerifyRewrittenAssembliesBeforeRun();
        var result = Engine.Run(() => scenario(this));
        CheckForHostFaults();
        return result;
    }

    private void VerifyRewrittenAssembliesBeforeRun()
    {
        if (Options.RequiredRewrittenAssemblies is { Count: > 0 } required)
        {
            foreach (var assembly in required)
            {
                if (!IsAssemblyRewritten(assembly))
                {
                    var name = assembly.GetName().Name ?? assembly.FullName ?? "<unknown>";
                    throw new SimException(
                        $"Assembly '{name}' is not rewritten by Faultline.Rewriter (missing [FaultlineRewrittenAttribute]). "
                        + $"Install 'Faultline.Rewriter' and add '{name}' to <FaultlineRewriteAssemblies>.",
                        Seed,
                        CurrentTime,
                        StepCount);
                }
            }
        }

        if (Trace is not null && !HasAnyLoadedRewrittenAssembly())
        {
            Engine.RecordTrace(
                hostName: null,
                "warning",
                "no loaded assembly is marked with [FaultlineRewrittenAttribute]; BCL calls (Task.Delay, DateTime, Random.Shared, Guid.NewGuid) will fall back to real implementations unless Faultline.Rewriter is configured");
        }
    }

    private static bool HasAnyLoadedRewrittenAssembly()
    {
        foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
        {
            if (!assembly.IsDynamic && assembly.IsDefined(typeof(FaultlineRewrittenAttribute), inherit: false))
            {
                return true;
            }
        }

        return false;
    }

    private void CheckForHostFaults()
    {
        if (!Options.FailOnHostFault)
        {
            return;
        }

        foreach (var host in _hosts.Values)
        {
            if (host.HasFaultedTask && host.FaultException is { } fault)
            {
                throw new SimHostFaultException(
                    host.Name,
                    Seed,
                    CurrentTime,
                    StepCount,
                    Trace?.FormatTail(),
                    fault.GetBaseException());
            }
        }
    }

    private void MarkHostTaskObserved(Task task)
    {
        foreach (var host in _hosts.Values)
        {
            host.MarkTaskObserved(task);
        }
    }
}
