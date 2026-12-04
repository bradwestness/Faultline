using AsmResolver.DotNet;

namespace Faultline.Rewriter;

/// <summary>
/// Detected C# async compilation mode of a compiled .NET assembly.
/// </summary>
public enum RuntimeAsyncMode
{
    /// <summary>
    /// No compiler-generated async methods were found in the assembly.
    /// </summary>
    Unknown,

    /// <summary>
    /// Async methods were compiled as classic C# <c>IAsyncStateMachine</c> structs (<c>runtime-async=off</c>).
    /// </summary>
    StateMachine,

    /// <summary>
    /// Async methods were compiled using .NET 11 runtime-async (<c>MethodImplAttributes.Async</c>, <c>runtime-async=on</c>).
    /// </summary>
    RuntimeAsync,
}

/// <summary>
/// Summary of an assembly's detected async compilation mode and target framework support for runtime-async.
/// </summary>
public sealed record RuntimeAsyncModeReport(
    string AssemblyPath,
    RuntimeAsyncMode Mode,
    bool SupportsRuntimeAsync,
    int RuntimeAsyncMethodCount,
    int StateMachineMethodCount);

/// <summary>
/// Describes a <c>runtime-async</c> compilation mode mismatch between a test assembly and a rewritten target assembly.
/// </summary>
public sealed record RuntimeAsyncModeMismatch(
    string ReferenceAssemblyPath,
    RuntimeAsyncMode ReferenceMode,
    string TargetAssemblyPath,
    RuntimeAsyncMode TargetMode)
{
    /// <summary>
    /// Formats this mismatch as a canonical MSBuild warning (<c>FLW001</c>) recognized by <c>&lt;Exec&gt;</c>.
    /// </summary>
    public string FormatMsBuildWarning()
    {
        var refName = Path.GetFileName(ReferenceAssemblyPath);
        var targetName = Path.GetFileName(TargetAssemblyPath);
        return $"Faultline.Rewriter : warning FLW001: Assembly '{targetName}' is compiled with {FormatMode(TargetMode)}, "
            + $"which does not match test assembly '{refName}' ({FormatMode(ReferenceMode)}). "
            + "Align <Features>runtime-async=on|off</Features> across projects or set "
            + "<FaultlineCheckRuntimeAsyncMode>false</FaultlineCheckRuntimeAsyncMode> to suppress.";
    }

    private static string FormatMode(RuntimeAsyncMode mode)
        => mode switch
        {
            RuntimeAsyncMode.RuntimeAsync => "runtime-async=on",
            RuntimeAsyncMode.StateMachine => "runtime-async=off (state-machine)",
            _ => "unknown",
        };
}

/// <summary>
/// Inspects compiled .NET assemblies via AsmResolver to detect <c>runtime-async=on</c> vs <c>runtime-async=off</c>
/// compilation mode mismatches between a test assembly and its rewritten subject assemblies.
/// </summary>
public static class RuntimeAsyncModeInspector
{
    private const ushort RuntimeAsyncImplFlag = 0x2000;
    private const string AsyncStateMachineAttributeFullName = "System.Runtime.CompilerServices.AsyncStateMachineAttribute";
    private const string TargetFrameworkAttributeFullName = "System.Runtime.Versioning.TargetFrameworkAttribute";
    private const string NetCoreAppPrefix = ".NETCoreApp,Version=v";

    /// <summary>
    /// Inspects the compiled assembly at <paramref name="assemblyPath"/>.
    /// </summary>
    public static RuntimeAsyncModeReport InspectFile(string assemblyPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(assemblyPath);
        var module = ModuleDefinition.FromFile(assemblyPath);
        return InspectModule(module, assemblyPath);
    }

    /// <summary>
    /// Inspects an already-loaded <see cref="ModuleDefinition"/>.
    /// </summary>
    public static RuntimeAsyncModeReport InspectModule(ModuleDefinition module, string assemblyPath)
    {
        ArgumentNullException.ThrowIfNull(module);
        ArgumentException.ThrowIfNullOrWhiteSpace(assemblyPath);

        var runtimeAsyncCount = 0;
        var stateMachineCount = 0;

        foreach (var type in module.GetAllTypes())
        {
            foreach (var method in type.Methods)
            {
                if (((ushort)method.ImplAttributes & RuntimeAsyncImplFlag) != 0)
                {
                    runtimeAsyncCount++;
                    continue;
                }

                if (HasAsyncStateMachineAttribute(method))
                {
                    stateMachineCount++;
                }
            }
        }

        var mode = runtimeAsyncCount > 0
            ? RuntimeAsyncMode.RuntimeAsync
            : stateMachineCount > 0
                ? RuntimeAsyncMode.StateMachine
                : RuntimeAsyncMode.Unknown;

        var supportsRuntimeAsync = runtimeAsyncCount > 0 || TargetsNet11OrGreater(module);
        return new RuntimeAsyncModeReport(assemblyPath, mode, supportsRuntimeAsync, runtimeAsyncCount, stateMachineCount);
    }

    /// <summary>
    /// Compares <paramref name="referenceAssemblyPath"/> (typically the test assembly) against each assembly in
    /// <paramref name="targetAssemblyPaths"/> and returns any actionable <c>runtime-async</c> mode mismatches.
    /// Pre-.NET 11 dependencies (for example <c>net8.0</c> or <c>net10.0</c> NuGet packages) are ignored when
    /// the test assembly uses <c>runtime-async=on</c>.
    /// </summary>
    public static IReadOnlyList<RuntimeAsyncModeMismatch> FindMismatches(
        string referenceAssemblyPath,
        IEnumerable<string> targetAssemblyPaths)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(referenceAssemblyPath);
        ArgumentNullException.ThrowIfNull(targetAssemblyPaths);

        if (!File.Exists(referenceAssemblyPath))
        {
            return [];
        }

        var reference = InspectFile(referenceAssemblyPath);
        if (reference.Mode == RuntimeAsyncMode.Unknown)
        {
            return [];
        }

        var referenceFullPath = Path.GetFullPath(referenceAssemblyPath);
        var mismatches = new List<RuntimeAsyncModeMismatch>();

        foreach (var targetPath in targetAssemblyPaths)
        {
            if (string.IsNullOrWhiteSpace(targetPath)
                || !File.Exists(targetPath)
                || string.Equals(Path.GetFullPath(targetPath), referenceFullPath, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var target = InspectFile(targetPath);
            if (TryCreateMismatch(reference, target) is { } mismatch)
            {
                mismatches.Add(mismatch);
            }
        }

        return mismatches;
    }

    internal static RuntimeAsyncModeMismatch? TryCreateMismatch(
        RuntimeAsyncModeReport reference,
        RuntimeAsyncModeReport target)
    {
        if (reference.Mode == RuntimeAsyncMode.Unknown
            || target.Mode == RuntimeAsyncMode.Unknown
            || reference.Mode == target.Mode)
        {
            return null;
        }

        // Pre-.NET 11 vendor/NuGet assemblies cannot be compiled with runtime-async=on.
        if (reference.Mode == RuntimeAsyncMode.RuntimeAsync && !target.SupportsRuntimeAsync)
        {
            return null;
        }

        return new RuntimeAsyncModeMismatch(
            reference.AssemblyPath,
            reference.Mode,
            target.AssemblyPath,
            target.Mode);
    }

    private static bool HasAsyncStateMachineAttribute(MethodDefinition method)
    {
        foreach (var attribute in method.CustomAttributes)
        {
            if (attribute.Constructor?.DeclaringType?.FullName == AsyncStateMachineAttributeFullName)
            {
                return true;
            }
        }

        return false;
    }

    private static bool TargetsNet11OrGreater(ModuleDefinition module)
    {
        if (module.Assembly is null)
        {
            return false;
        }

        foreach (var attribute in module.Assembly.CustomAttributes)
        {
            if (attribute.Constructor?.DeclaringType?.FullName != TargetFrameworkAttributeFullName)
            {
                continue;
            }

            if (attribute.Signature is not { FixedArguments.Count: > 0 })
            {
                continue;
            }

            var frameworkName = attribute.Signature.FixedArguments[0].Element?.ToString();
            if (frameworkName is null
                || !frameworkName.StartsWith(NetCoreAppPrefix, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            var versionText = frameworkName[NetCoreAppPrefix.Length..];
            return Version.TryParse(versionText, out var version) && version.Major >= 11;
        }

        return false;
    }
}
