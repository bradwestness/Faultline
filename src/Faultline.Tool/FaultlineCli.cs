using System.Collections.Immutable;
using System.Globalization;
using Faultline.Rewriter;

namespace Faultline.Tool;

public static class FaultlineCli
{
    public static int Run(
        string[] args,
        TextWriter? output = null,
        TextWriter? error = null,
        Func<string, IReadOnlyDictionary<string, string>, int>? testRunner = null)
    {
        var stdout = output ?? Console.Out;
        var stderr = error ?? Console.Error;

        if (args.Length == 0 || args[0] is "-h" or "--help" or "help")
        {
            PrintUsage(stdout);
            return 0;
        }

        return args[0] switch
        {
            "audit" => RunAudit(args[1..], stdout, stderr),
            "inspect" => RunInspect(args[1..], stdout, stderr),
            "rewrite" => RewriterCli.Run(args[1..]),
            "fuzz" => RunFuzz(args[1..], stdout, stderr, testRunner),
            "replay" => RunReplay(args[1..], stdout, stderr, testRunner),
            _ => UnknownCommand(args[0], stderr),
        };
    }

    internal static bool TryValidateFormat(string format, TextWriter stderr)
    {
        if (string.Equals(format, "text", StringComparison.OrdinalIgnoreCase)
            || string.Equals(format, "json", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        stderr.WriteLine($"Invalid --format '{format}'. Expected 'text' or 'json'.");
        return false;
    }

    private static int RunAudit(string[] args, TextWriter stdout, TextWriter stderr)
    {
        if (args.Length == 0)
        {
            stderr.WriteLine("Usage: dotnet fl audit <path> [--format text|json] [--assemblies <bin-dir>] [--sarif <path>] [--baseline <path>] [--rules <ids>] [--warn-only]");
            return 2;
        }

        if (!TryParseAuditOptions(args, stderr, out var options))
        {
            return 2;
        }

        return AuditCommand.Execute(options, stdout, stderr);
    }

    private static bool TryParseAuditOptions(string[] args, TextWriter stderr, out AuditOptions options)
    {
        options = new AuditOptions(string.Empty);
        string? target = null;
        var format = "text";
        string? assembliesDir = null;
        string? sarifPath = null;
        string? baselinePath = null;
        var rules = ImmutableArray<string>.Empty;
        var warnOnly = false;

        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            if (arg == "--warn-only")
            {
                warnOnly = true;
                continue;
            }

            if (arg is "--format" or "--assemblies" or "--sarif" or "--baseline" or "--rules")
            {
                if (!TryReadOptionValue(args, ref i, stderr, out var value))
                {
                    return false;
                }

                if (!ApplyAuditValueOption(arg, value, stderr, ref format, ref assembliesDir, ref sarifPath, ref baselinePath, ref rules))
                {
                    return false;
                }

                continue;
            }

            if (!TryAssignPositional(arg, ref target, stderr))
            {
                return false;
            }
        }

        if (string.IsNullOrWhiteSpace(target))
        {
            stderr.WriteLine("Usage: dotnet fl audit <path> [--format text|json] [--assemblies <bin-dir>] [--sarif <path>] [--baseline <path>] [--rules <ids>] [--warn-only]");
            return false;
        }

        options = new AuditOptions(target, format, assembliesDir, sarifPath, baselinePath, rules, warnOnly);
        return true;
    }

    private static bool ApplyAuditValueOption(
        string option,
        string value,
        TextWriter stderr,
        ref string format,
        ref string? assembliesDir,
        ref string? sarifPath,
        ref string? baselinePath,
        ref ImmutableArray<string> rules)
    {
        switch (option)
        {
            case "--format":
                if (!TryValidateFormat(value, stderr))
                {
                    return false;
                }

                format = value;
                return true;
            case "--assemblies":
                assembliesDir = value;
                return true;
            case "--sarif":
                sarifPath = value;
                return true;
            case "--baseline":
                baselinePath = value;
                return true;
            case "--rules":
                return TryParseRules(value, stderr, out rules);
            default:
                return false;
        }
    }

    private static bool TryParseRules(string raw, TextWriter stderr, out ImmutableArray<string> rules)
    {
        rules = raw.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToImmutableArray();
        if (rules.IsEmpty)
        {
            stderr.WriteLine($"Invalid --rules '{raw}'. Expected one or more comma-separated rule IDs or prefixes.");
            return false;
        }

        return true;
    }

    private static int RunInspect(string[] args, TextWriter stdout, TextWriter stderr)
    {
        string? assemblyPath = null;
        var includeUncovered = false;
        var format = "text";

        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            if (arg == "--uncovered")
            {
                includeUncovered = true;
            }
            else if (arg == "--format")
            {
                if (!TryReadOptionValue(args, ref i, stderr, out var value) || !TryValidateFormat(value, stderr))
                {
                    return 2;
                }

                format = value;
            }
            else if (!TryAssignPositional(arg, ref assemblyPath, stderr))
            {
                return 2;
            }
        }

        if (string.IsNullOrWhiteSpace(assemblyPath))
        {
            stderr.WriteLine("Usage: dotnet fl inspect <assembly.dll> [--uncovered] [--format text|json]");
            return 2;
        }

        return InspectCommand.Execute(assemblyPath, stdout, stderr, includeUncovered, format);
    }

    private static int RunFuzz(
        string[] args,
        TextWriter stdout,
        TextWriter stderr,
        Func<string, IReadOnlyDictionary<string, string>, int>? testRunner)
    {
        if (args.Length == 0)
        {
            stderr.WriteLine("Usage: dotnet fl fuzz <test-project> [--seeds N] [--start S|auto] [--filter F] [--fault-case C] [--format text|json]");
            return 2;
        }

        string? target = null;
        var seeds = 10;
        var start = 1UL;
        string? filter = null;
        string? faultCase = null;
        var format = "text";

        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            if (arg is "--seeds" or "--start" or "--filter" or "--fault-case" or "--format")
            {
                if (!TryReadOptionValue(args, ref i, stderr, out var value)
                    || !ApplyFuzzValueOption(arg, value, stderr, ref seeds, ref start, ref filter, ref faultCase, ref format))
                {
                    return 2;
                }

                continue;
            }

            if (!TryAssignPositional(arg, ref target, stderr))
            {
                return 2;
            }
        }

        if (string.IsNullOrWhiteSpace(target))
        {
            stderr.WriteLine("Usage: dotnet fl fuzz <test-project> [--seeds N] [--start S|auto] [--filter F] [--fault-case C] [--format text|json]");
            return 2;
        }

        return FuzzCommand.ExecuteFuzz(target, seeds, start, filter, stdout, stderr, testRunner, faultCase, format);
    }

    private static bool ApplyFuzzValueOption(
        string option,
        string value,
        TextWriter stderr,
        ref int seeds,
        ref ulong start,
        ref string? filter,
        ref string? faultCase,
        ref string format)
    {
        switch (option)
        {
            case "--seeds":
                if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out seeds))
                {
                    stderr.WriteLine($"Invalid --seeds '{value}'. Expected a positive integer.");
                    return false;
                }

                return true;
            case "--start":
                return TryParseStartSeed(value, stderr, out start);
            case "--filter":
                if (!FuzzCommand.TryValidateFilter(value, stderr))
                {
                    return false;
                }

                filter = value;
                return true;
            case "--fault-case":
                faultCase = value;
                return true;
            case "--format":
                if (!TryValidateFormat(value, stderr))
                {
                    return false;
                }

                format = value;
                return true;
            default:
                return false;
        }
    }

    private static bool TryParseStartSeed(string rawStart, TextWriter stderr, out ulong start)
    {
        if (string.Equals(rawStart, "auto", StringComparison.OrdinalIgnoreCase))
        {
            start = FuzzCommand.ComputeDailyStartSeed(DateOnly.FromDateTime(TimeProvider.System.GetUtcNow().UtcDateTime));
            return true;
        }

        if (ulong.TryParse(rawStart, NumberStyles.Integer, CultureInfo.InvariantCulture, out start))
        {
            return true;
        }

        stderr.WriteLine($"Invalid --start '{rawStart}'. Expected an unsigned integer or 'auto'.");
        return false;
    }

    private static int RunReplay(
        string[] args,
        TextWriter stdout,
        TextWriter stderr,
        Func<string, IReadOnlyDictionary<string, string>, int>? testRunner)
    {
        if (args.Length == 0)
        {
            stderr.WriteLine("Usage: dotnet fl replay <test-project> (--seed <seed> | --schedule <id>) [--fault-case C] [--filter F]");
            return 2;
        }

        string? target = null;
        ulong? seed = null;
        string? scheduleRaw = null;
        string? faultCase = null;
        string? filter = null;

        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            if (arg is "--seed" or "--schedule" or "--fault-case" or "--filter")
            {
                if (!TryReadOptionValue(args, ref i, stderr, out var value)
                    || !ApplyReplayValueOption(arg, value, stderr, ref seed, ref scheduleRaw, ref faultCase, ref filter))
                {
                    return 2;
                }

                continue;
            }

            if (!TryAssignPositional(arg, ref target, stderr))
            {
                return 2;
            }
        }

        if (string.IsNullOrWhiteSpace(target))
        {
            stderr.WriteLine("Usage: dotnet fl replay <test-project> (--seed <seed> | --schedule <id>) [--fault-case C] [--filter F]");
            return 2;
        }

        if (scheduleRaw is not null)
        {
            if (!FuzzCommand.TryValidateScheduleId(scheduleRaw, out var scheduleSeed, out var normalizedSchedule))
            {
                stderr.WriteLine($"Invalid --schedule '{scheduleRaw}'. Expected 's<seed>:p<count>[@...]' or 's<seed>:pct<depth>@<steps>'.");
                return 2;
            }

            return FuzzCommand.ExecuteReplaySchedule(target, normalizedSchedule, scheduleSeed, filter, stdout, testRunner, faultCase, stderr);
        }

        if (seed is null)
        {
            stderr.WriteLine("Missing required --seed <ulong> or --schedule <id> argument.");
            return 2;
        }

        return FuzzCommand.ExecuteReplay(target, seed.Value, filter, stdout, testRunner, faultCase, stderr);
    }

    private static bool ApplyReplayValueOption(
        string option,
        string value,
        TextWriter stderr,
        ref ulong? seed,
        ref string? scheduleRaw,
        ref string? faultCase,
        ref string? filter)
    {
        switch (option)
        {
            case "--seed":
                if (!ulong.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedSeed))
                {
                    stderr.WriteLine($"Invalid --seed '{value}'. Expected an unsigned integer.");
                    return false;
                }

                seed = parsedSeed;
                return true;
            case "--schedule":
                scheduleRaw = value;
                return true;
            case "--fault-case":
                faultCase = value;
                return true;
            case "--filter":
                if (!FuzzCommand.TryValidateFilter(value, stderr))
                {
                    return false;
                }

                filter = value;
                return true;
            default:
                return false;
        }
    }

    private static bool TryReadOptionValue(string[] args, ref int index, TextWriter stderr, out string value)
    {
        if (index + 1 >= args.Length)
        {
            stderr.WriteLine($"Missing value for option '{args[index]}'.");
            value = string.Empty;
            return false;
        }

        value = args[++index];
        return true;
    }

    private static bool TryAssignPositional(string arg, ref string? target, TextWriter stderr)
    {
        if (arg.StartsWith('-'))
        {
            stderr.WriteLine($"Unknown option: '{arg}'.");
            return false;
        }

        if (target is not null)
        {
            stderr.WriteLine($"Unexpected argument: '{arg}'.");
            return false;
        }

        target = arg;
        return true;
    }

    private static int UnknownCommand(string command, TextWriter stderr)
    {
        stderr.WriteLine($"Unknown command: '{command}'.");
        PrintUsage(stderr);
        return 2;
    }

    private static void PrintUsage(TextWriter writer)
    {
        writer.WriteLine("Faultline CLI — Deterministic Simulation Testing for .NET");
        writer.WriteLine("Usage:");
        writer.WriteLine("  dotnet fl audit <path> [--format text|json] [--assemblies <dir>] [--sarif <path>] [--baseline <path>] [--rules <ids>] [--warn-only]");
        writer.WriteLine("  dotnet fl inspect <assembly.dll> [--uncovered] [--format text|json]");
        writer.WriteLine("  dotnet fl rewrite --faultline <dll> ...");
        writer.WriteLine("  dotnet fl fuzz <test-project> [--seeds N] [--start S|auto] [--filter F] [--fault-case C] [--format text|json]");
        writer.WriteLine("  dotnet fl replay <test-project> (--seed <S> | --schedule <id>) [--fault-case C] [--filter F]");
    }
}
