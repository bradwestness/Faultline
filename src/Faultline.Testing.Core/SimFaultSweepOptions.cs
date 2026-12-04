namespace Faultline.Testing;

/// <summary>
/// Options controlling await-point cancellation and exception sweeps in <see cref="SimRunner"/>.
/// </summary>
public sealed record SimFaultSweepOptions
{
    /// <summary>
    /// Deterministic seed used for the sweep. Defaults to <c>1</c>.
    /// </summary>
    public ulong Seed { get; init; } = 1;

    /// <summary>
    /// Optional cap on the maximum number of await points to test. When <see langword="null"/>,
    /// every observed await point <c>1..M</c> is tested.
    /// </summary>
    public int? MaxAwaitPoints { get; init; }

    /// <summary>
    /// Optional base simulation options applied to each sweep pass.
    /// </summary>
    public SimWorldOptions? BaseOptions { get; init; }

    /// <summary>
    /// When <see langword="true"/> (default), an <see cref="OperationCanceledException"/> escaping the
    /// scenario delegate after cancellation injection is accepted as the expected cancellation.
    /// Set to <see langword="false"/> for multi-caller or single-flight scenarios where the scenario
    /// itself handles cancellation of the targeted caller and must finish asserting survivor invariants.
    /// </summary>
    public bool AllowScenarioCancellation { get; init; } = true;

    /// <summary>
    /// When <see langword="true"/> (default), an <see cref="OperationCanceledException"/> escaping the
    /// scenario delegate is accepted only if its <see cref="OperationCanceledException.CancellationToken"/>
    /// matches the sweep's injected cancellation token (rejecting cancellations from unrelated tokens or
    /// <see cref="CancellationToken.None"/>).
    /// </summary>
    public bool RequireMatchingCancellationToken { get; init; } = true;
}
