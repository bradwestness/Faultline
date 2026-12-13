namespace Faultline.Testing;

/// <summary>
/// Per-case outcome recorded inside a <see cref="SimFaultMatrixResult"/>.
/// </summary>
public sealed record SimFaultMatrixCaseResult(
    int CaseIndex,
    string CaseName,
    SimFaultCategories Category,
    int FaultActionCount,
    SimScheduleExplorationResult ScheduleResult);
