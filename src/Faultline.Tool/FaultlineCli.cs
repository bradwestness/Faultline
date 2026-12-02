using Faultline.Rewriter;

namespace Faultline.Tool;

public static class FaultlineCli
{
    public static int Run(string[] args, TextWriter? output = null, TextWriter? error = null)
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
            _ => UnknownCommand(args[0], stderr),
        };
    }

    private static int RunAudit(string[] args, TextWriter stdout, TextWriter stderr)
    {
        if (args.Length == 0)
        {
            stderr.WriteLine("Usage: faultline audit <path> [--format text|json]");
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
            stderr.WriteLine("Usage: faultline inspect <assembly.dll>");
            return 2;
        }

        return InspectCommand.Execute(args[0], stdout, stderr);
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
        writer.WriteLine("  faultline audit <path> [--format text|json]   Scan C# source for non-deterministic escapes (FL0001-FL0004)");
        writer.WriteLine("  faultline inspect <assembly.dll>              Dry-run IL inspection of interceptable BCL call sites");
        writer.WriteLine("  faultline rewrite --faultline <dll> ...       Rewrite compiled assemblies for deterministic simulation");
    }
}
