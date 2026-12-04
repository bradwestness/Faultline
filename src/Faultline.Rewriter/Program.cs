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
            string? directory = null;
            string? faultlineDll = null;
            string? assembliesArg = null;
            string? preemptTypesArg = null;
            string? checkRuntimeAsyncPath = null;
            var injectPreemptions = false;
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
                    case "--check-runtime-async" when i + 1 < args.Length:
                        checkRuntimeAsyncPath = args[++i];
                        break;
                    default:
                        error.WriteLine($"Unknown or incomplete argument: {args[i]}");
                        PrintUsage(error);
                        return 2;
                }
            }

            if (string.IsNullOrWhiteSpace(faultlineDll))
            {
                error.WriteLine("Missing required --faultline <path-to-Faultline.dll> argument.");
                PrintUsage(error);
                return 2;
            }

            var preemptTypes = string.IsNullOrWhiteSpace(preemptTypesArg)
                ? null
                : preemptTypesArg.Split([';', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

            var options = injectPreemptions || preemptTypes is { Length: > 0 }
                ? new RewriteOptions
                {
                    InjectPreemptionPoints = injectPreemptions,
                    PreemptionTypes = preemptTypes,
                }
                : null;

            var rewriter = new AssemblyRewriter();
            var results = new List<RewriteResult>();

            if (!string.IsNullOrWhiteSpace(directory))
            {
                var includes = string.IsNullOrWhiteSpace(assembliesArg)
                    ? null
                    : assembliesArg.Split([';', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

                results.AddRange(rewriter.RewriteDirectory(directory, faultlineDll, includes, options));
            }

            foreach (var file in files)
            {
                results.Add(rewriter.RewriteFile(file, faultlineDll, options));
            }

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

            if (!string.IsNullOrWhiteSpace(checkRuntimeAsyncPath))
            {
                var mismatches = RuntimeAsyncModeInspector.FindMismatches(
                    checkRuntimeAsyncPath,
                    results.Select(r => r.AssemblyPath));

                foreach (var mismatch in mismatches)
                {
                    output.WriteLine(mismatch.FormatMsBuildWarning());
                }
            }

            return 0;
        }

        private static void PrintUsage(TextWriter error)
        {
            error.WriteLine("Usage: Faultline.Rewriter --faultline <Faultline.dll> [--dir <OutputDir>] [--assemblies <a.dll;b.dll>] [--file <target.dll>] [--preempt] [--preempt-types <TypeA;Ns.*>] [--check-runtime-async <TestAssembly.dll>]");
        }
    }
}
