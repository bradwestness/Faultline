using System.Collections.Immutable;
using System.Globalization;

namespace Faultline.Testing;

/// <summary>
/// Executes a multi-host fault-matrix fuzz campaign by running each generated <see cref="SimFaultMatrixCase"/>
/// under <see cref="SimScheduleExplorer"/> (defaulting to <see cref="SimScheduleExplorationStrategy.Hybrid"/>
/// DPOR + PCT), with schedule-pinned delta-debugging shrinking and single-cell replay on failure.
/// </summary>
internal static class SimFaultMatrixExplorer
{
    public static SimFaultMatrixResult Explore(
        Func<SimWorld, SimFaultSchedule, Task> scenario,
        SimFaultMatrixOptions options)
    {
        ArgumentNullException.ThrowIfNull(scenario);
        ArgumentNullException.ThrowIfNull(options);

        var allCases = SimFaultMatrix.BuildCases(options);
        var envSchedule = GetEnvironmentScheduleOverride();
        if (TryResolveEnvironmentCaseFilter(allCases, out var selectedIndex, out var selectedCase) && selectedCase is not null)
        {
            return ExploreSingleFilteredCase(scenario, options, allCases.Count, selectedIndex, selectedCase, envSchedule);
        }

        if (envSchedule is not null)
        {
            return ReplayCaseRangeWithSchedule(scenario, options, allCases, envSchedule);
        }

        return ExploreCaseRange(scenario, options, allCases);
    }

    public static SimWorld Replay(
        SimFaultMatrixOptions options,
        string caseName,
        SimScheduleId schedule,
        Func<SimWorld, SimFaultSchedule, Task> scenario)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentException.ThrowIfNullOrWhiteSpace(caseName);
        ArgumentNullException.ThrowIfNull(schedule);
        ArgumentNullException.ThrowIfNull(scenario);

        var cases = SimFaultMatrix.BuildCases(options);
        var trimmed = caseName.Trim();
        for (var i = 0; i < cases.Count; i++)
        {
            if (string.Equals(cases[i].Name, trimmed, StringComparison.Ordinal))
            {
                return ReplayCase(i, cases[i], schedule, scenario, options.BaseOptions, options.CoalesceSimultaneousTimers);
            }
        }

        throw new KeyNotFoundException(
            $"Fault-matrix case '{trimmed}' was not found. Available cases: {string.Join(", ", cases.Select(static c => c.Name))}.");
    }

    public static SimWorld ReplayCase(
        int caseIndex,
        SimFaultMatrixCase matrixCase,
        SimScheduleId schedule,
        Func<SimWorld, SimFaultSchedule, Task> scenario,
        SimWorldOptions? baseOptions,
        bool coalesceSimultaneousTimers,
        int casesExecuted = 1,
        int totalSchedulesExplored = 1)
    {
        ArgumentNullException.ThrowIfNull(matrixCase);
        ArgumentNullException.ThrowIfNull(schedule);
        ArgumentNullException.ThrowIfNull(scenario);

        try
        {
            return SimScheduleExplorer.Replay(
                schedule,
                sim => scenario(sim, matrixCase.Schedule),
                baseOptions,
                coalesceSimultaneousTimers);
        }
        catch (SimScheduleFailureException ex)
        {
            throw new SimFaultMatrixFailureException(
                caseIndex,
                matrixCase.Name,
                matrixCase.Category,
                matrixCase.Schedule,
                ex.ScheduleId,
                casesExecuted,
                totalSchedulesExplored,
                ex.SimTime,
                ex.StepCount,
                ex.TraceTail,
                ex.InnerException ?? ex);
        }
    }

    private static SimFaultMatrixResult ExploreSingleFilteredCase(
        Func<SimWorld, SimFaultSchedule, Task> scenario,
        SimFaultMatrixOptions options,
        int totalCasesConfigured,
        int caseIndex,
        SimFaultMatrixCase matrixCase,
        SimScheduleId? envSchedule)
    {
        if (envSchedule is not null)
        {
            _ = ReplayCase(caseIndex, matrixCase, envSchedule, scenario, options.BaseOptions, options.CoalesceSimultaneousTimers);
            var replayResult = CreateReplayExplorationResult(envSchedule, options.MaxPreemptions);

            return new SimFaultMatrixResult(
                options.Seed,
                options.Strategy,
                totalCasesConfigured,
                CasesExecuted: 1,
                TotalSchedulesExplored: 1,
                TotalPrunedSchedules: 0,
                BudgetExhausted: false,
                [new SimFaultMatrixCaseResult(caseIndex, matrixCase.Name, matrixCase.Category, matrixCase.Schedule.Count, replayResult)]);
        }

        var budget = options.MaxTotalSchedules is { } maxTotal
            ? Math.Min(options.MaxSchedulesPerCase, maxTotal)
            : options.MaxSchedulesPerCase;
        var caseSeed = DeriveCaseSeed(options, caseIndex);
        var caseResult = ExecuteCase(caseIndex, matrixCase, caseSeed, budget, priorSchedulesExplored: 0, casesExecutedSoFar: 1, scenario, options);

        return new SimFaultMatrixResult(
            options.Seed,
            options.Strategy,
            totalCasesConfigured,
            CasesExecuted: 1,
            caseResult.SchedulesExplored,
            caseResult.PrunedSchedules,
            BudgetExhausted: false,
            [new SimFaultMatrixCaseResult(caseIndex, matrixCase.Name, matrixCase.Category, matrixCase.Schedule.Count, caseResult)]);
    }

    private static SimFaultMatrixResult ReplayCaseRangeWithSchedule(
        Func<SimWorld, SimFaultSchedule, Task> scenario,
        SimFaultMatrixOptions options,
        IReadOnlyList<SimFaultMatrixCase> allCases,
        SimScheduleId envSchedule)
    {
        var results = ImmutableArray.CreateBuilder<SimFaultMatrixCaseResult>(allCases.Count);
        var budgetExhausted = false;

        for (var i = 0; i < allCases.Count; i++)
        {
            if (options.MaxTotalSchedules is { } maxTotal && results.Count >= maxTotal)
            {
                budgetExhausted = true;
                break;
            }

            var matrixCase = allCases[i];
            _ = ReplayCase(
                i,
                matrixCase,
                envSchedule,
                scenario,
                options.BaseOptions,
                options.CoalesceSimultaneousTimers,
                casesExecuted: results.Count + 1,
                totalSchedulesExplored: results.Count + 1);

            var replayResult = CreateReplayExplorationResult(envSchedule, options.MaxPreemptions);
            results.Add(new SimFaultMatrixCaseResult(i, matrixCase.Name, matrixCase.Category, matrixCase.Schedule.Count, replayResult));
        }

        if (budgetExhausted && options.ThrowOnBudgetExhausted)
        {
            throw new InvalidOperationException(
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"Fault-matrix exploration exhausted MaxTotalSchedules={options.MaxTotalSchedules} after executing {results.Count} of {allCases.Count} case(s)."));
        }

        return new SimFaultMatrixResult(
            options.Seed,
            options.Strategy,
            allCases.Count,
            results.Count,
            TotalSchedulesExplored: results.Count,
            TotalPrunedSchedules: 0,
            budgetExhausted,
            results.DrainToImmutable());
    }

    private static SimScheduleExplorationResult CreateReplayExplorationResult(SimScheduleId schedule, int maxPreemptions)
        => new(
            schedule.Seed,
            SchedulesExplored: 1,
            maxPreemptions,
            HighestCompletedPreemptionDepth: 0,
            BudgetExhausted: false,
            MaxDecisionPointsObserved: 0);

    private static SimFaultMatrixResult ExploreCaseRange(
        Func<SimWorld, SimFaultSchedule, Task> scenario,
        SimFaultMatrixOptions options,
        IReadOnlyList<SimFaultMatrixCase> allCases)
    {
        var results = ImmutableArray.CreateBuilder<SimFaultMatrixCaseResult>(allCases.Count);
        var totalSchedulesExplored = 0;
        var totalPrunedSchedules = 0;
        var budgetExhausted = false;

        for (var i = 0; i < allCases.Count; i++)
        {
            var caseBudget = options.MaxSchedulesPerCase;
            if (options.MaxTotalSchedules is { } maxTotal)
            {
                var remaining = maxTotal - totalSchedulesExplored;
                if (remaining <= 0)
                {
                    budgetExhausted = true;
                    break;
                }

                caseBudget = Math.Min(caseBudget, remaining);
            }

            var matrixCase = allCases[i];
            var caseSeed = DeriveCaseSeed(options, i);
            var scheduleResult = ExecuteCase(
                i,
                matrixCase,
                caseSeed,
                caseBudget,
                totalSchedulesExplored,
                casesExecutedSoFar: results.Count + 1,
                scenario,
                options);

            totalSchedulesExplored += scheduleResult.SchedulesExplored;
            totalPrunedSchedules += scheduleResult.PrunedSchedules;
            results.Add(new SimFaultMatrixCaseResult(i, matrixCase.Name, matrixCase.Category, matrixCase.Schedule.Count, scheduleResult));
        }

        if (budgetExhausted && options.ThrowOnBudgetExhausted)
        {
            throw new InvalidOperationException(
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"Fault-matrix exploration exhausted MaxTotalSchedules={options.MaxTotalSchedules} after executing {results.Count} of {allCases.Count} case(s)."));
        }

        return new SimFaultMatrixResult(
            options.Seed,
            options.Strategy,
            allCases.Count,
            results.Count,
            totalSchedulesExplored,
            totalPrunedSchedules,
            budgetExhausted,
            results.DrainToImmutable());
    }

    private static SimScheduleExplorationResult ExecuteCase(
        int caseIndex,
        SimFaultMatrixCase matrixCase,
        ulong caseSeed,
        int caseBudget,
        int priorSchedulesExplored,
        int casesExecutedSoFar,
        Func<SimWorld, SimFaultSchedule, Task> scenario,
        SimFaultMatrixOptions options)
    {
        var explorationOptions = new SimScheduleExplorationOptions
        {
            Seed = caseSeed,
            Strategy = options.Strategy,
            MaxPreemptions = options.MaxPreemptions,
            PctBugDepth = options.PctBugDepth,
            MaxSchedules = caseBudget,
            EnableScheduleReduction = options.EnableScheduleReduction,
            CoalesceSimultaneousTimers = options.CoalesceSimultaneousTimers,
            ThrowOnBudgetExhausted = false,
            BaseOptions = options.BaseOptions,
        };

        try
        {
            return SimScheduleExplorer.Explore(
                sim => scenario(sim, matrixCase.Schedule),
                explorationOptions);
        }
        catch (SimScheduleFailureException ex)
        {
            var originalFailure = ex.InnerException ?? ex;
            var (minimalSchedule, shrinkAttempts) = TryShrinkFailure(
                matrixCase.Schedule,
                ex.ScheduleId,
                originalFailure,
                scenario,
                options);

            throw new SimFaultMatrixFailureException(
                caseIndex,
                matrixCase.Name,
                matrixCase.Category,
                matrixCase.Schedule,
                ex.ScheduleId,
                casesExecutedSoFar,
                priorSchedulesExplored + ex.SchedulesExplored,
                ex.SimTime,
                ex.StepCount,
                ex.TraceTail,
                originalFailure,
                minimalSchedule,
                shrinkAttempts);
        }
    }

    private static (SimFaultSchedule? MinimalSchedule, int ShrinkAttempts) TryShrinkFailure(
        SimFaultSchedule originalSchedule,
        SimScheduleId failingScheduleId,
        Exception originalFailure,
        Func<SimWorld, SimFaultSchedule, Task> scenario,
        SimFaultMatrixOptions options)
    {
        if (!options.ShrinkOnFailure)
        {
            return (null, 0);
        }

        if (originalSchedule.Count == 0)
        {
            return (SimFaultSchedule.Empty, 0);
        }

        var shrinkBaseOptions = (options.BaseOptions ?? new SimWorldOptions()) with
        {
            Schedule = failingScheduleId,
            CoalesceSimultaneousTimers = options.CoalesceSimultaneousTimers || (options.BaseOptions?.CoalesceSimultaneousTimers ?? false),
        };

        try
        {
            var shrunk = SimFaultShrinker.Shrink(
                failingScheduleId.Seed,
                originalSchedule,
                scenario,
                failurePredicate: candidate => SimFaultShrinker.MatchesFailureSignature(originalFailure, candidate),
                baseOptions: shrinkBaseOptions);
            return (new SimFaultSchedule(shrunk.MinimalActions), shrunk.Attempts);
        }
        catch (InvalidOperationException)
        {
            // Defensive fallback: never mask the original matrix failure if shrinking could not reproduce.
            return (null, 0);
        }
    }

    private static SimScheduleId? GetEnvironmentScheduleOverride()
    {
        var raw = Environment.GetEnvironmentVariable("FAULTLINE_SCHEDULE");
        return string.IsNullOrWhiteSpace(raw) ? null : SimScheduleId.Parse(raw);
    }

    private static ulong DeriveCaseSeed(SimFaultMatrixOptions options, int caseIndex)
        => unchecked(options.Seed + ((ulong)caseIndex * (ulong)options.MaxSchedulesPerCase));

    private static bool TryResolveEnvironmentCaseFilter(
        IReadOnlyList<SimFaultMatrixCase> cases,
        out int caseIndex,
        out SimFaultMatrixCase? matrixCase)
    {
        var raw = Environment.GetEnvironmentVariable("FAULTLINE_FAULT_CASE");
        if (string.IsNullOrWhiteSpace(raw))
        {
            caseIndex = -1;
            matrixCase = null;
            return false;
        }

        var trimmed = raw.Trim();
        for (var i = 0; i < cases.Count; i++)
        {
            if (string.Equals(cases[i].Name, trimmed, StringComparison.Ordinal))
            {
                caseIndex = i;
                matrixCase = cases[i];
                return true;
            }
        }

        throw new InvalidOperationException(
            $"FAULTLINE_FAULT_CASE='{trimmed}' did not match any case in the fault matrix. Available cases: {string.Join(", ", cases.Select(static c => c.Name))}.");
    }
}
