using Faultline.Rewriter;

return RewriterCli.Run(args);

namespace Faultline.Rewriter
{
    public static class RewriterCli
    {
        public static int Run(string[] args)
        {
            string? directory = null;
            string? faultlineDll = null;
            string? assembliesArg = null;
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
                    default:
                        Console.Error.WriteLine($"Unknown or incomplete argument: {args[i]}");
                        PrintUsage();
                        return 2;
                }
            }

            if (string.IsNullOrWhiteSpace(faultlineDll))
            {
                Console.Error.WriteLine("Missing required --faultline <path-to-Faultline.dll> argument.");
                PrintUsage();
                return 2;
            }

            var rewriter = new AssemblyRewriter();
            var results = new List<RewriteResult>();

            if (!string.IsNullOrWhiteSpace(directory))
            {
                var includes = string.IsNullOrWhiteSpace(assembliesArg)
                    ? null
                    : assembliesArg.Split([';', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

                results.AddRange(rewriter.RewriteDirectory(directory, faultlineDll, includes));
            }

            foreach (var file in files)
            {
                results.Add(rewriter.RewriteFile(file, faultlineDll));
            }

            foreach (var result in results)
            {
                var name = Path.GetFileName(result.AssemblyPath);
                if (result.Skipped)
                {
                    Console.WriteLine($"[Faultline.Rewriter] Skipped {name} ({result.SkipReason})");
                }
                else if (result.RewrittenCallCount > 0)
                {
                    Console.WriteLine($"[Faultline.Rewriter] Rewrote {result.RewrittenCallCount} call(s) in {name}");
                }
            }

            return 0;
        }

        private static void PrintUsage()
        {
            Console.Error.WriteLine("Usage: Faultline.Rewriter --faultline <Faultline.dll> [--dir <OutputDir>] [--assemblies <a.dll;b.dll>] [--file <target.dll>]");
        }
    }
}
