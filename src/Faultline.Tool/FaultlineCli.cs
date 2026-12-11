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

    private static int RunAudit(string[] args, TextWriter stdout, TextWriter stderr)
    {
        if (args.Length == 0)
        {
            stderr.WriteLine("Usage: dotnet fl audit <path> [--format text|json] [--assemblies <bin-dir>]");
            return 2;
        }

        var target = args[0];
        var format = "text";
        string? assembliesDir = null;
        for (var i = 1; i < args.Length; i++)
        {
            if (args[i] == "--format" && i + 1 < args.Length)
            {
                format = args[++i];
            }
            else if (args[i] == "--assemblies" && i + 1 < args.Length)
            {
                assembliesDir = args[++i];
            }
        }

        return AuditCommand.Execute(target, format, stdout, stderr, assembliesDir);
    }

    private static int RunInspect(string[] args, TextWriter stdout, TextWriter stderr)
    {
        string? assemblyPath = null;
        var includeUncovered = false;
        foreach (var arg in args)
        {
            if (arg == "--uncovered")
            {
                includeUncovered = true;
            }
            else
            {
                assemblyPath ??= arg;
            }
        }

        if (string.IsNullOrWhiteSpace(assemblyPath))
        {
            stderr.WriteLine("Usage: dotnet fl inspect <assembly.dll> [--uncovered]");
            return 2;
        }

        return InspectCommand.Execute(assemblyPath, stdout, stderr, includeUncovered);
    }

    private static int RunFuzz(
        string[] args,
        TextWriter stdout,
        TextWriter stderr,
        Func<string, IReadOnlyDictionary<string, string>, int>? testRunner)
    {
        if (args.Length == 0)
        {
            stderr.WriteLine("Usage: dotnet fl fuzz <test-project> [--seeds N] [--start S] [--filter F]");
            return 2;
        }

        var target = args[0];
        var seeds = 10;
        var start = 1UL;
        string? filter = null;

        for (var i = 1; i < args.Length; i++)
        {
            if (args[i] == "--seeds" && i + 1 < args.Length && int.TryParse(args[i + 1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedSeeds))
            {
                seeds = parsedSeeds;
                i++;
            }
            else if (args[i] == "--start" && i + 1 < args.Length && ulong.TryParse(args[i + 1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedStart))
            {
                start = parsedStart;
                i++;
            }
            else if (args[i] == "--filter" && i + 1 < args.Length)
            {
                filter = args[++i];
            }
        }

        return FuzzCommand.ExecuteFuzz(target, seeds, start, filter, stdout, stderr, testRunner);
    }

    private static int RunReplay(
        string[] args,
        TextWriter stdout,
        TextWriter stderr,
        Func<string, IReadOnlyDictionary<string, string>, int>? testRunner)
    {
        if (args.Length == 0)
        {
            stderr.WriteLine("Usage: dotnet fl replay <test-project> (--seed <seed> | --schedule <id>) [--filter F]");
            return 2;
        }

        var target = args[0];
        ulong? seed = null;
        string? scheduleRaw = null;
        string? filter = null;

        for (var i = 1; i < args.Length; i++)
        {
            if (args[i] == "--seed" && i + 1 < args.Length && ulong.TryParse(args[i + 1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedSeed))
            {
                seed = parsedSeed;
                i++;
            }
            else if (args[i] == "--schedule" && i + 1 < args.Length)
            {
                scheduleRaw = args[++i];
            }
            else if (args[i] == "--filter" && i + 1 < args.Length)
            {
                filter = args[++i];
            }
        }

        if (scheduleRaw is not null)
        {
            if (!FuzzCommand.TryValidateScheduleId(scheduleRaw, out var scheduleSeed, out var normalizedSchedule))
            {
                stderr.WriteLine($"Invalid --schedule '{scheduleRaw}'. Expected 's<seed>:p<count>[@...]' or 's<seed>:pct<depth>@<steps>'.");
                return 2;
            }

            return FuzzCommand.ExecuteReplaySchedule(target, normalizedSchedule, scheduleSeed, filter, stdout, testRunner);
        }

        if (seed is null)
        {
            stderr.WriteLine("Missing required --seed <ulong> or --schedule <id> argument.");
            return 2;
        }

        return FuzzCommand.ExecuteReplay(target, seed.Value, filter, stdout, testRunner);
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
        writer.WriteLine("  dotnet fl audit <path> [--format text|json] [--assemblies <dir>]  Scan C# source (and optional bin dir) for escapes");
        writer.WriteLine("  dotnet fl inspect <assembly.dll> [--uncovered]           Dry-run IL inspection of interceptable (and uncovered) BCL calls");
        writer.WriteLine("  dotnet fl rewrite --faultline <dll> ...                  Rewrite compiled assemblies for simulation");
        writer.WriteLine("  dotnet fl fuzz <test-project> [--seeds N] [--start S]    Explore N deterministic seeds");
        writer.WriteLine("  dotnet fl replay <test-project> --seed <S> | --schedule <id>  Replay a failing seed or schedule with tracing enabled");
    }
}
