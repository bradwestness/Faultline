namespace Faultline;

/// <summary>
/// Ambient simulation context flowing automatically across async/await boundaries via <see cref="AsyncLocal{T}"/>.
/// </summary>
public static class SimContext
{
    private static readonly AsyncLocal<SimEngine?> CurrentEngineSlot = new();
    private static readonly AsyncLocal<SimHost?> CurrentHostSlot = new();

    public static bool IsSimulating => CurrentEngineSlot.Value is not null;

    public static SimEngine? CurrentEngine => CurrentEngineSlot.Value;

    public static SimHost? CurrentHost => CurrentHostSlot.Value;

    internal static SimEngine RequireEngine()
        => CurrentEngineSlot.Value ?? throw new InvalidOperationException("No active Faultline simulation on the current execution context.");

    internal static IDisposable Enter(SimEngine engine, SimHost? host)
    {
        var previousEngine = CurrentEngineSlot.Value;
        var previousHost = CurrentHostSlot.Value;
        CurrentEngineSlot.Value = engine;
        CurrentHostSlot.Value = host;
        return new Scope(previousEngine, previousHost);
    }

    private sealed class Scope(SimEngine? previousEngine, SimHost? previousHost) : IDisposable
    {
        public void Dispose()
        {
            CurrentEngineSlot.Value = previousEngine;
            CurrentHostSlot.Value = previousHost;
        }
    }
}
