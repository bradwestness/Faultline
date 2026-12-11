namespace Faultline;

/// <summary>
/// Ambient simulation context flowing automatically across async/await boundaries via <see cref="AsyncLocal{T}"/>.
/// </summary>
public static class SimContext
{
    private static readonly AsyncLocal<SimEngine?> CurrentEngineSlot = new();
    private static readonly AsyncLocal<SimHost?> CurrentHostSlot = new();
    private static readonly AsyncLocal<int> CurrentHostGenerationSlot = new();
    private static readonly AsyncLocal<int> CurrentLaneIdSlot = new();

    public static bool IsSimulating => CurrentEngineSlot.Value is not null;

    public static SimEngine? CurrentEngine => CurrentEngineSlot.Value;

    public static SimHost? CurrentHost => CurrentHostSlot.Value;

    internal static int CurrentHostGeneration => CurrentHostGenerationSlot.Value;

    internal static int CurrentLaneId => CurrentLaneIdSlot.Value;

    internal static SimEngine RequireEngine()
        => CurrentEngineSlot.Value ?? throw new InvalidOperationException("No active Faultline simulation on the current execution context.");

    internal static IDisposable Enter(SimEngine engine, SimHost? host, int hostGeneration = 0, int laneId = -1)
    {
        var previousEngine = CurrentEngineSlot.Value;
        var previousHost = CurrentHostSlot.Value;
        var previousGeneration = CurrentHostGenerationSlot.Value;
        var previousLaneId = CurrentLaneIdSlot.Value;
        CurrentEngineSlot.Value = engine;
        CurrentHostSlot.Value = host;
        CurrentHostGenerationSlot.Value = host is null ? 0 : (hostGeneration > 0 ? hostGeneration : host.Generation);
        if (laneId >= 0)
        {
            CurrentLaneIdSlot.Value = laneId;
        }

        return new Scope(previousEngine, previousHost, previousGeneration, previousLaneId);
    }

    private sealed class Scope(SimEngine? previousEngine, SimHost? previousHost, int previousGeneration, int previousLaneId) : IDisposable
    {
        public void Dispose()
        {
            CurrentEngineSlot.Value = previousEngine;
            CurrentHostSlot.Value = previousHost;
            CurrentHostGenerationSlot.Value = previousGeneration;
            CurrentLaneIdSlot.Value = previousLaneId;
        }
    }
}
