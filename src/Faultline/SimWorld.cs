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

    public IReadOnlyDictionary<string, SimHost> Hosts => _hosts;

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

    public void Run(Func<SimWorld, Task> scenario)
    {
        ArgumentNullException.ThrowIfNull(scenario);
        Engine.Run(() => scenario(this));
    }

    public T Run<T>(Func<SimWorld, Task<T>> scenario)
    {
        ArgumentNullException.ThrowIfNull(scenario);
        return Engine.Run(() => scenario(this));
    }
}
