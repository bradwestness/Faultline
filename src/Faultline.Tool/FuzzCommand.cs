using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Faultline.Tool;

public sealed record FuzzReport(
    string Target,
    bool Passed,
    int SeedsRequested,
    int SeedsExecuted,
    ulong StartSeed,
    ulong? FailingSeed,
    int ExitCode,
    string? ReplayCommand = null,
    string? FaultCase = null,
    string? Filter = null);

[ExcludeFromCodeCoverage]
[JsonSourceGenerationOptions(GenerationMode = JsonSourceGenerationMode.Serialization)]
[JsonSerializable(typeof(FuzzReport))]
internal sealed partial class FuzzJsonContext : JsonSerializerContext;

public static class FuzzCommand
{
    private static readonly string[] ClearedFaultlineEnvVars =
    [
        "FAULTLINE_SEED",
        "FAULTLINE_SCHEDULE",
        "FAULTLINE_FAULT_CASE",
        "FAULTLINE_TRACE",
    ];

    public static ulong ComputeDailyStartSeed(DateOnly utcDate)
    {
        var numeric = checked((ulong)utcDate.Year) * 10_000UL
            + checked((ulong)utcDate.Month) * 100UL
            + checked((ulong)utcDate.Day);
        return numeric * 1_000UL;
    }

    public static int ExecuteFuzz(
        string target,
        int seeds,
        ulong startSeed,
        string? filter,
        TextWriter output,
        TextWriter error,
        Func<string, IReadOnlyDictionary<string, string>, int>? testRunner = null,
        string? faultCase = null,
        string format = "text")
    {
        if (!FaultlineCli.TryValidateFormat(format, error))
        {
            return 2;
        }

        if (seeds <= 0)
        {
            error.WriteLine("--seeds must be greater than zero.");
            return 2;
        }

        if (!TryValidateFilter(filter, error))
        {
            return 2;
        }

        if (!TryValidateAndResolveTarget(target, requireExists: testRunner is null, error, out var resolvedTarget))
        {
            return 2;
        }

        var argumentList = BuildTestArgumentList(resolvedTarget, filter);
        var formattedArgs = testRunner is not null ? BuildTestArgs(target, filter) : string.Empty;
        var isJson = string.Equals(format, "json", StringComparison.OrdinalIgnoreCase);

        for (var i = 0; i < seeds; i++)
        {
            var seed = startSeed + checked((ulong)i);
            var env = BuildEnv(seed, scheduleId: null, faultCase, enableTrace: false);

            var code = testRunner is not null
                ? testRunner(formattedArgs, env)
                : RunDotnetTest(argumentList, env, isJson ? error : null);
            if (code != 0)
            {
                var replayCmd = FormatReplayCommand(target, seed, faultCase, filter);
                if (isJson)
                {
                    var report = new FuzzReport(target, false, seeds, i + 1, startSeed, seed, code, replayCmd, faultCase, filter);
                    output.WriteLine(JsonSerializer.Serialize(report, FuzzJsonContext.Default.FuzzReport));
                }
                else
                {
                    error.WriteLine($"FAIL: Simulation failed on Seed={seed} (exit code {code}).");
                    error.WriteLine($"Reproduce with: {replayCmd}");
                }

                return code;
            }
        }

        if (isJson)
        {
            var report = new FuzzReport(target, true, seeds, seeds, startSeed, null, 0, null, faultCase, filter);
            output.WriteLine(JsonSerializer.Serialize(report, FuzzJsonContext.Default.FuzzReport));
        }
        else
        {
            output.WriteLine($"PASS: Explored {seeds} seed(s) ({startSeed}..{startSeed + checked((ulong)(seeds - 1))}) with 0 failures.");
        }

        return 0;
    }

    public static int ExecuteReplay(
        string target,
        ulong seed,
        string? filter,
        TextWriter output,
        Func<string, IReadOnlyDictionary<string, string>, int>? testRunner = null,
        string? faultCase = null,
        TextWriter? error = null)
    {
        var err = error ?? Console.Error;
        if (!TryValidateFilter(filter, err)
            || !TryValidateAndResolveTarget(target, requireExists: testRunner is null, err, out var resolvedTarget))
        {
            return 2;
        }

        var env = BuildEnv(seed, scheduleId: null, faultCase, enableTrace: true);

        var caseSuffix = string.IsNullOrWhiteSpace(faultCase) ? string.Empty : $", FAULTLINE_FAULT_CASE={faultCase}";
        output.WriteLine($"Replaying '{target}' with FAULTLINE_SEED={seed}{caseSuffix} and FAULTLINE_TRACE=1...");
        return testRunner is not null
            ? testRunner(BuildTestArgs(target, filter), env)
            : RunDotnetTest(BuildTestArgumentList(resolvedTarget, filter), env, redirectedStdout: null);
    }

    public static bool TryValidateScheduleId(string? raw, out ulong seed, out string normalized)
    {
        seed = 0;
        normalized = string.Empty;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        var trimmed = raw.Trim();
        if (!trimmed.StartsWith('s'))
        {
            return false;
        }

        var colon = trimmed.IndexOf(':');
        if (colon <= 1 || !ulong.TryParse(trimmed.AsSpan(1, colon - 1), NumberStyles.Integer, CultureInfo.InvariantCulture, out seed))
        {
            return false;
        }

        var suffix = trimmed[(colon + 1)..];
        if (!suffix.StartsWith("pct", StringComparison.Ordinal) && !suffix.StartsWith('p'))
        {
            return false;
        }

        normalized = trimmed;
        return suffix.Length >= 2;
    }

    public static int ExecuteReplaySchedule(
        string target,
        string scheduleId,
        ulong seed,
        string? filter,
        TextWriter output,
        Func<string, IReadOnlyDictionary<string, string>, int>? testRunner = null,
        string? faultCase = null,
        TextWriter? error = null)
    {
        var err = error ?? Console.Error;
        if (!TryValidateFilter(filter, err)
            || !TryValidateAndResolveTarget(target, requireExists: testRunner is null, err, out var resolvedTarget))
        {
            return 2;
        }

        var env = BuildEnv(seed, scheduleId, faultCase, enableTrace: true);

        var caseSuffix = string.IsNullOrWhiteSpace(faultCase) ? string.Empty : $", FAULTLINE_FAULT_CASE={faultCase}";
        output.WriteLine($"Replaying '{target}' with FAULTLINE_SCHEDULE={scheduleId}{caseSuffix} and FAULTLINE_TRACE=1...");
        return testRunner is not null
            ? testRunner(BuildTestArgs(target, filter), env)
            : RunDotnetTest(BuildTestArgumentList(resolvedTarget, filter), env, redirectedStdout: null);
    }

    internal static bool TryValidateFilter(string? filter, TextWriter error)
    {
        if (string.IsNullOrEmpty(filter))
        {
            return true;
        }

        foreach (var ch in filter)
        {
            if (ch == '"' || char.IsControl(ch))
            {
                error.WriteLine("Invalid --filter value: double quotes ('\"') and control characters are not allowed.");
                return false;
            }
        }

        return true;
    }

    internal static bool TryValidateAndResolveTarget(
        string target,
        bool requireExists,
        TextWriter error,
        out string resolvedTarget)
    {
        resolvedTarget = string.Empty;
        if (string.IsNullOrWhiteSpace(target))
        {
            error.WriteLine("Target project or directory cannot be empty.");
            return false;
        }

        var trimmed = target.TrimStart();
        if (trimmed.StartsWith('-') || trimmed.StartsWith('@'))
        {
            error.WriteLine($"Invalid target path '{target}': path must not start with '-' or '@'.");
            return false;
        }

        if (!requireExists)
        {
            resolvedTarget = target;
            return true;
        }

        if (!File.Exists(target) && !Directory.Exists(target))
        {
            error.WriteLine($"Target project or directory not found: '{target}'.");
            return false;
        }

        resolvedTarget = Path.GetFullPath(target);
        return true;
    }

    private static Dictionary<string, string> BuildEnv(
        ulong seed,
        string? scheduleId,
        string? faultCase,
        bool enableTrace)
    {
        var env = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["FAULTLINE_SEED"] = seed.ToString(CultureInfo.InvariantCulture),
        };
        if (!string.IsNullOrWhiteSpace(scheduleId))
        {
            env["FAULTLINE_SCHEDULE"] = scheduleId;
        }

        if (!string.IsNullOrWhiteSpace(faultCase))
        {
            env["FAULTLINE_FAULT_CASE"] = faultCase;
        }

        if (enableTrace)
        {
            env["FAULTLINE_TRACE"] = "1";
        }

        return env;
    }

    internal static string FormatReplayCommand(string target, ulong seed, string? faultCase, string? filter)
    {
        var formattedTarget = RequiresQuoting(target) ? QuoteDoubleQuoted(target) : target;
        var cmd = $"dotnet fl replay {formattedTarget} --seed {seed}";
        if (!string.IsNullOrWhiteSpace(faultCase))
        {
            cmd += $" --fault-case {QuoteDoubleQuoted(faultCase)}";
        }

        if (!string.IsNullOrWhiteSpace(filter))
        {
            cmd += $" --filter {QuoteDoubleQuoted(filter)}";
        }

        return cmd;
    }

    internal static IReadOnlyList<string> BuildTestArgumentList(string target, string? filter)
    {
        var args = new List<string>(5) { "test", target };
        if (!string.IsNullOrWhiteSpace(filter))
        {
            args.Add($"--filter={filter}");
        }

        args.Add("--nologo");
        args.Add("--verbosity");
        args.Add("minimal");
        return args;
    }

    internal static string BuildTestArgs(string target, string? filter)
    {
        var filterArg = string.IsNullOrWhiteSpace(filter)
            ? string.Empty
            : $" --filter {QuoteDoubleQuoted(filter)}";
        return $"test {QuoteDoubleQuoted(target)}{filterArg} --nologo --verbosity minimal";
    }

    internal static string QuoteDoubleQuoted(string value)
    {
        var sb = new StringBuilder(value.Length + 2);
        sb.Append('"');
        var backslashCount = 0;
        foreach (var ch in value)
        {
            if (ch == '\\')
            {
                backslashCount++;
            }
            else if (ch == '"')
            {
                sb.Append('\\', backslashCount * 2 + 1);
                sb.Append('"');
                backslashCount = 0;
            }
            else
            {
                if (backslashCount > 0)
                {
                    sb.Append('\\', backslashCount);
                    backslashCount = 0;
                }

                sb.Append(ch);
            }
        }

        if (backslashCount > 0)
        {
            sb.Append('\\', backslashCount * 2);
        }

        sb.Append('"');
        return sb.ToString();
    }

    internal static ProcessStartInfo CreateDotnetTestStartInfo(
        IReadOnlyList<string> argumentList,
        IReadOnlyDictionary<string, string> env,
        bool redirectStandardOutput)
    {
        var psi = new ProcessStartInfo("dotnet")
        {
            UseShellExecute = false,
            RedirectStandardOutput = redirectStandardOutput,
        };
        foreach (var arg in argumentList)
        {
            psi.ArgumentList.Add(arg);
        }

        foreach (var name in ClearedFaultlineEnvVars)
        {
            psi.Environment.Remove(name);
        }

        foreach (var (k, v) in env)
        {
            psi.Environment[k] = v;
        }

        return psi;
    }

    private static bool RequiresQuoting(string value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return true;
        }

        foreach (var ch in value)
        {
            if (char.IsWhiteSpace(ch) || ch is '"' or '\'' or '\\' or '$' or '`' or ';' or '&' or '|' or '<' or '>')
            {
                return true;
            }
        }

        return false;
    }

    [ExcludeFromCodeCoverage]
    private static int RunDotnetTest(
        IReadOnlyList<string> argumentList,
        IReadOnlyDictionary<string, string> env,
        TextWriter? redirectedStdout)
    {
        var psi = CreateDotnetTestStartInfo(argumentList, env, redirectStandardOutput: redirectedStdout is not null);
        using var process = Process.Start(psi)
            ?? throw new InvalidOperationException("Failed to start 'dotnet test'.");

        if (redirectedStdout is not null)
        {
            while (process.StandardOutput.ReadLine() is { } line)
            {
                redirectedStdout.WriteLine(line);
            }
        }

        process.WaitForExit();
        return process.ExitCode;
    }
}
