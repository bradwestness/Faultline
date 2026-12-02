using System.Diagnostics;
using System.Globalization;

namespace Faultline.Tool;

public static class FuzzCommand
{
    public static int ExecuteFuzz(
        string target,
        int seeds,
        ulong startSeed,
        string? filter,
        TextWriter output,
        TextWriter error,
        Func<string, IReadOnlyDictionary<string, string>, int>? testRunner = null)
    {
        if (seeds <= 0)
        {
            error.WriteLine("--seeds must be greater than zero.");
            return 2;
        }

        var runner = testRunner ?? RunDotnetTest;
        var args = BuildTestArgs(target, filter);

        for (var i = 0; i < seeds; i++)
        {
            var seed = startSeed + checked((ulong)i);
            var env = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["FAULTLINE_SEED"] = seed.ToString(CultureInfo.InvariantCulture),
            };

            var code = runner(args, env);
            if (code != 0)
            {
                error.WriteLine($"FAIL: Simulation failed on Seed={seed} (exit code {code}).");
                error.WriteLine($"Reproduce with: dotnet faultline replay {target} --seed {seed}");
                return code;
            }
        }

        output.WriteLine($"PASS: Explored {seeds} seed(s) ({startSeed}..{startSeed + checked((ulong)(seeds - 1))}) with 0 failures.");
        return 0;
    }

    public static int ExecuteReplay(
        string target,
        ulong seed,
        string? filter,
        TextWriter output,
        Func<string, IReadOnlyDictionary<string, string>, int>? testRunner = null)
    {
        var runner = testRunner ?? RunDotnetTest;
        var args = BuildTestArgs(target, filter);
        var env = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["FAULTLINE_SEED"] = seed.ToString(CultureInfo.InvariantCulture),
            ["FAULTLINE_TRACE"] = "1",
        };

        output.WriteLine($"Replaying '{target}' with FAULTLINE_SEED={seed} and FAULTLINE_TRACE=1...");
        return runner(args, env);
    }

    private static string BuildTestArgs(string target, string? filter)
    {
        var filterArg = string.IsNullOrWhiteSpace(filter) ? string.Empty : $" --filter \"{filter}\"";
        return $"test \"{target}\"{filterArg} --nologo --verbosity minimal";
    }

    [System.Diagnostics.CodeAnalysis.ExcludeFromCodeCoverage]
    private static int RunDotnetTest(string arguments, IReadOnlyDictionary<string, string> env)
    {
        var psi = new ProcessStartInfo("dotnet", arguments)
        {
            UseShellExecute = false,
        };
        foreach (var (k, v) in env)
        {
            psi.Environment[k] = v;
        }

        using var process = Process.Start(psi)
            ?? throw new InvalidOperationException("Failed to start 'dotnet test'.");
        process.WaitForExit();
        return process.ExitCode;
    }
}
