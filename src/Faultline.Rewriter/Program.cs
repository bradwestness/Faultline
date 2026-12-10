using Faultline.Rewriter;

return RewriterCli.Run(args);

namespace Faultline.Rewriter
{
    public static class RewriterCli
    {
        public static int Run(string[] args)
            => Run(args, Console.Out, Console.Error);

        public static int Run(string[] args, TextWriter output, TextWriter error)
        {
            ArgumentNullException.ThrowIfNull(args);
            ArgumentNullException.ThrowIfNull(output);
            ArgumentNullException.ThrowIfNull(error);

            if (TryParseArgs(args, error) is not { } parsed)
            {
                return 2;
            }

            var rewriter = new AssemblyRewriter();
            var results = new List<RewriteResult>();

            if (!string.IsNullOrWhiteSpace(parsed.Directory))
            {
                results.AddRange(rewriter.RewriteDirectory(parsed.Directory, parsed.FaultlineDll, parsed.IncludeAssemblies, parsed.Options));
            }

            foreach (var file in parsed.Files)
            {
                results.Add(rewriter.RewriteFile(file, parsed.FaultlineDll, parsed.Options));
            }

            WriteResults(results, output);
            ReportRuntimeAsyncMismatches(parsed.CheckRuntimeAsyncPath, results, output);
            return 0;
        }

        private static ParsedCliArgs? TryParseArgs(string[] args, TextWriter error)
        {
            string? directory = null;
            string? faultlineDll = null;
            string? assembliesArg = null;
            string? preemptTypesArg = null;
            string? excludeTypesArg = null;
            string? checkRuntimeAsyncPath = null;
            var injectPreemptions = false;
            var rewriteSeededRandom = false;
            var files = new List<string>();

            for (var i = 0; i < args.Length; i++)
            {
                switch (args[i])
                {
                    case "--dir" when i + 1 < args.Length:
                        directory = args[++i];
                        break;
                    case "--faultline" when i + 1 < args.Length:
                        faultlineDll = args[++i];
                        break;
                    case "--assemblies" when i + 1 < args.Length:
                        assembliesArg = args[++i];
                        break;
                    case "--file" when i + 1 < args.Length:
                        files.Add(args[++i]);
                        break;
                    case "--preempt":
                        injectPreemptions = true;
                        break;
                    case "--preempt-types" when i + 1 < args.Length:
                        preemptTypesArg = args[++i];
                        break;
                    case "--exclude-types" when i + 1 < args.Length:
                        excludeTypesArg = args[++i];
                        break;
                    case "--check-runtime-async" when i + 1 < args.Length:
                        checkRuntimeAsyncPath = args[++i];
                        break;
                    case "--rewrite-seeded-random":
                        rewriteSeededRandom = true;
                        break;
                    default:
                        error.WriteLine($"Unknown or incomplete argument: {args[i]}");
                        PrintUsage(error);
                        return null;
                }
            }

            if (string.IsNullOrWhiteSpace(faultlineDll))
            {
                error.WriteLine("Missing required --faultline <path-to-Faultline.dll> argument.");
                PrintUsage(error);
                return null;
            }

            var preemptTypes = SplitList(preemptTypesArg);
            var excludeTypes = SplitList(excludeTypesArg);
            var options = injectPreemptions || preemptTypes is { Length: > 0 } || excludeTypes is { Length: > 0 } || rewriteSeededRandom
                ? new RewriteOptions
                {
                    InjectPreemptionPoints = injectPreemptions,
                    PreemptionTypes = preemptTypes,
                    ExcludeTypes = excludeTypes,
                    RewriteSeededRandom = rewriteSeededRandom,
                }
                : null;

            return new ParsedCliArgs(
                directory,
                faultlineDll,
                SplitList(assembliesArg),
                files,
                options,
                checkRuntimeAsyncPath);
        }

        private static string[]? SplitList(string? raw)
            => string.IsNullOrWhiteSpace(raw)
                ? null
                : raw.Split([';', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        private static void WriteResults(List<RewriteResult> results, TextWriter output)
        {
            foreach (var result in results)
            {
                var name = Path.GetFileName(result.AssemblyPath);
                if (result.Skipped)
                {
                    output.WriteLine($"[Faultline.Rewriter] Skipped {name} ({result.SkipReason})");
                }
                else if (result.RewrittenCallCount > 0 || result.InjectedPreemptionCount > 0)
                {
                    var preemptionSuffix = result.InjectedPreemptionCount > 0
                        ? $", injected {result.InjectedPreemptionCount} preemption point(s)"
                        : string.Empty;
                    output.WriteLine($"[Faultline.Rewriter] Rewrote {result.RewrittenCallCount} call(s){preemptionSuffix} in {name}");
                }
            }
        }

        private static void ReportRuntimeAsyncMismatches(string? checkRuntimeAsyncPath, List<RewriteResult> results, TextWriter output)
        {
            if (string.IsNullOrWhiteSpace(checkRuntimeAsyncPath))
            {
                return;
            }

            var mismatches = RuntimeAsyncModeInspector.FindMismatches(
                checkRuntimeAsyncPath,
                results.Select(r => r.AssemblyPath));

            foreach (var mismatch in mismatches)
            {
                output.WriteLine(mismatch.FormatMsBuildWarning());
            }
        }

        private static void PrintUsage(TextWriter error)
        {
            error.WriteLine("Usage: Faultline.Rewriter --faultline <Faultline.dll> [--dir <OutputDir>] [--assemblies <a.dll;b.dll>] [--file <target.dll>] [--preempt] [--preempt-types <TypeA;Ns.*>] [--exclude-types <TypeB;Ns.*>] [--rewrite-seeded-random] [--check-runtime-async <TestAssembly.dll>]");
        }

        private sealed record ParsedCliArgs(
            string? Directory,
            string FaultlineDll,
            IReadOnlyList<string>? IncludeAssemblies,
            IReadOnlyList<string> Files,
            RewriteOptions? Options,
            string? CheckRuntimeAsyncPath);
    }
}
