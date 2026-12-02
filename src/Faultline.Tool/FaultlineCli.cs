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
            stderr.WriteLine("Usage: dotnet faultline audit <path> [--format text|json]");
            return 2;
        }

        var target = args[0];
        var format = "text";
        for (var i = 1; i < args.Length; i++)
        {
            if (args[i] == "--format" && i + 1 < args.Length)
            {
                format = args[++i];
            }
        }

        return AuditCommand.Execute(target, format, stdout, stderr);
    }

    private static int RunInspect(string[] args, TextWriter stdout, TextWriter stderr)
    {
        if (args.Length == 0)
        {
            stderr.WriteLine("Usage: dotnet faultline inspect <assembly.dll>");
            return 2;
        }

        return InspectCommand.Execute(args[0], stdout, stderr);
    }

    private static int RunFuzz(
        string[] args,
        TextWriter stdout,
        TextWriter stderr,
        Func<string, IReadOnlyDictionary<string, string>, int>? testRunner)
    {
        if (args.Length == 0)
        {
            stderr.WriteLine("Usage: dotnet faultline fuzz <test-project> [--seeds N] [--start S] [--filter F]");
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
            stderr.WriteLine("Usage: dotnet faultline replay <test-project> --seed <seed> [--filter F]");
            return 2;
        }

        var target = args[0];
        ulong? seed = null;
        string? filter = null;

        for (var i = 1; i < args.Length; i++)
        {
            if (args[i] == "--seed" && i + 1 < args.Length && ulong.TryParse(args[i + 1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedSeed))
            {
                seed = parsedSeed;
                i++;
            }
            else if (args[i] == "--filter" && i + 1 < args.Length)
            {
                filter = args[++i];
            }
        }

        if (seed is null)
        {
            stderr.WriteLine("Missing required --seed <ulong> argument.");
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
        writer.WriteLine("  dotnet faultline audit <path> [--format text|json]              Scan C# source for non-deterministic escapes");
        writer.WriteLine("  dotnet faultline inspect <assembly.dll>                         Dry-run IL inspection of interceptable BCL calls");
        writer.WriteLine("  dotnet faultline rewrite --faultline <dll> ...                  Rewrite compiled assemblies for simulation");
        writer.WriteLine("  dotnet faultline fuzz <test-project> [--seeds N] [--start S]    Explore N deterministic seeds");
        writer.WriteLine("  dotnet faultline replay <test-project> --seed <S>               Replay a specific seed with tracing enabled");
    }
}
