using Faultline.Tool;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Faultline.Tests;

public sealed class FaultlineToolTests
{
    [Fact]
    public void HelpAndErrorPaths_ReturnExpectedExitCodes()
    {
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();

        Assert.Equal(0, FaultlineCli.Run([], stdout, stderr));
        Assert.Equal(0, FaultlineCli.Run(["--help"], stdout, stderr));
        Assert.Contains("dotnet faultline audit", stdout.ToString(), StringComparison.Ordinal);

        Assert.Equal(2, FaultlineCli.Run(["unknown-cmd"], stdout, stderr));
        Assert.Equal(2, FaultlineCli.Run(["audit"], stdout, stderr));
        Assert.Equal(2, FaultlineCli.Run(["inspect"], stdout, stderr));
        Assert.Equal(2, FaultlineCli.Run(["audit", "/nonexistent/path/xyz"], stdout, stderr));
        Assert.Equal(2, FaultlineCli.Run(["inspect", "/nonexistent/file.dll"], stdout, stderr));
        Assert.Equal(2, FaultlineCli.Run(["rewrite"], stdout, stderr));
    }

    [Fact]
    public void AuditCommand_DetectsEscapesInTextAndJson_AndPassesOnCleanCode()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"faultline-audit-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var cleanFile = Path.Combine(tempDir, "Clean.cs");
            File.WriteAllText(cleanFile, """
                using System;
                using System.Threading.Tasks;
                public class Clean
                {
                    public Task GoAsync() => Task.Delay(TimeSpan.FromSeconds(1));
                }
                """);

            // Ensure /obj/ build artifacts are ignored by directory audit.
            var objDir = Path.Combine(tempDir, "obj");
            Directory.CreateDirectory(objDir);
            File.WriteAllText(Path.Combine(objDir, "Ignored.cs"), "using System.Threading; public class Ignored { void X() => Thread.Sleep(1); }");

            using var cleanOut = new StringWriter();
            using var cleanErr = new StringWriter();
            Assert.Equal(0, FaultlineCli.Run(["audit", tempDir], cleanOut, cleanErr));
            Assert.Contains("PASS:", cleanOut.ToString(), StringComparison.Ordinal);
            Assert.Equal(0, FaultlineCli.Run(["audit", cleanFile], cleanOut, cleanErr));

            var dirtyFile = Path.Combine(tempDir, "Dirty.cs");
            File.WriteAllText(dirtyFile, """
                using System.Threading;
                public class Dirty
                {
                    public void Bad()
                    {
                        _ = new Thread(() => { });
                        Thread.Sleep(5);
                    }
                }
                """);

            using var textOut = new StringWriter();
            using var textErr = new StringWriter();
            Assert.Equal(1, FaultlineCli.Run(["audit", tempDir], textOut, textErr));
            Assert.Contains("FL0001", textOut.ToString(), StringComparison.Ordinal);
            Assert.Contains("FL0003", textOut.ToString(), StringComparison.Ordinal);

            using var jsonOut = new StringWriter();
            using var jsonErr = new StringWriter();
            Assert.Equal(1, FaultlineCli.Run(["audit", tempDir, "--format", "json"], jsonOut, jsonErr));
            Assert.Contains("\"RuleId\":\"FL0001\"", jsonOut.ToString(), StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void InspectCommand_ReportsInterceptableCallSitesWithoutModifyingAssembly()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"faultline-inspect-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            const string source = """
                using System;
                using System.Threading.Tasks;
                public static class Probe
                {
                    public static async Task<Guid> RunAsync()
                    {
                        await Task.Delay(10);
                        _ = DateTime.UtcNow;
                        return await Task.Run(() => Guid.NewGuid());
                    }
                }
                """;

            var tpa = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
                .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
                .Where(p => Path.GetFileName(p).StartsWith("System.", StringComparison.OrdinalIgnoreCase))
                .Select(p => (MetadataReference)MetadataReference.CreateFromFile(p))
                .ToArray();

            var compilation = CSharpCompilation.Create(
                "Probe",
                [CSharpSyntaxTree.ParseText(source)],
                tpa,
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

            var dllPath = Path.Combine(tempDir, "Probe.dll");
            Assert.True(compilation.Emit(dllPath).Success);

            using var stdout = new StringWriter();
            using var stderr = new StringWriter();
            Assert.Equal(0, FaultlineCli.Run(["inspect", dllPath], stdout, stderr));

            var text = stdout.ToString();
            Assert.Contains("System.DateTime.get_UtcNow => Faultline.Interception.SimTimeHooks.GetUtcNow", text, StringComparison.Ordinal);
            Assert.Contains("System.Guid.NewGuid => Faultline.Interception.SimRandomHooks.NewGuid", text, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }
}
