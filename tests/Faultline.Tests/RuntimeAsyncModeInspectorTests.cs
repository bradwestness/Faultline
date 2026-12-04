using AsmResolver;
using AsmResolver.DotNet;
using AsmResolver.DotNet.Signatures;
using AsmResolver.PE.DotNet.Metadata.Tables;
using Faultline.Rewriter;
using Faultline.TestSubject;

namespace Faultline.Tests;

public sealed class RuntimeAsyncModeInspectorTests
{
    private const MethodImplAttributes RuntimeAsyncFlag = (MethodImplAttributes)0x2000;

    [Fact]
    public void InspectFile_LiveCompiledAssemblies_MatchActiveCompilationMode()
    {
        var testDll = typeof(RuntimeAsyncModeInspectorTests).Assembly.Location;
        var subjectDll = typeof(UnmodifiedTokenManager).Assembly.Location;

        var testReport = RuntimeAsyncModeInspector.InspectFile(testDll);
        var subjectReport = RuntimeAsyncModeInspector.InspectFile(subjectDll);

#if RUNTIME_ASYNC
        Assert.Equal(RuntimeAsyncMode.RuntimeAsync, testReport.Mode);
        Assert.Equal(RuntimeAsyncMode.RuntimeAsync, subjectReport.Mode);
        Assert.True(testReport.RuntimeAsyncMethodCount > 0);
        Assert.True(subjectReport.RuntimeAsyncMethodCount > 0);
        Assert.True(subjectReport.SupportsRuntimeAsync);
#else
        Assert.Equal(RuntimeAsyncMode.StateMachine, testReport.Mode);
        Assert.Equal(RuntimeAsyncMode.StateMachine, subjectReport.Mode);
        Assert.True(testReport.StateMachineMethodCount > 0);
        Assert.True(subjectReport.StateMachineMethodCount > 0);
#endif

        var mismatches = RuntimeAsyncModeInspector.FindMismatches(testDll, [subjectDll, testDll]);
        Assert.Empty(mismatches);
    }

    [Fact]
    public void FindMismatches_DetectsBothDirectionsAndIgnoresPreNet11VendorAssemblies()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"faultline-ra-mode-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);

        try
        {
            var net11RuntimeAsync = CreateSyntheticAssembly(
                Path.Combine(tempDir, "Net11RuntimeAsync.dll"),
                "Net11RuntimeAsync",
                ".NETCoreApp,Version=v11.0",
                emitRuntimeAsyncMethod: true,
                emitStateMachineMethod: false);

            var net11StateMachine = CreateSyntheticAssembly(
                Path.Combine(tempDir, "Net11StateMachine.dll"),
                "Net11StateMachine",
                ".NETCoreApp,Version=v11.0",
                emitRuntimeAsyncMethod: false,
                emitStateMachineMethod: true);

            var net8Vendor = CreateSyntheticAssembly(
                Path.Combine(tempDir, "Net8Vendor.dll"),
                "Net8Vendor",
                ".NETCoreApp,Version=v8.0",
                emitRuntimeAsyncMethod: false,
                emitStateMachineMethod: true);

            var syncOnly = CreateSyntheticAssembly(
                Path.Combine(tempDir, "SyncOnly.dll"),
                "SyncOnly",
                ".NETCoreApp,Version=v11.0",
                emitRuntimeAsyncMethod: false,
                emitStateMachineMethod: false);

            // 1. RuntimeAsync test assembly vs Net11 StateMachine subject -> FLW001 mismatch!
            //    Net8 vendor and SyncOnly must NOT produce false positives.
            var mismatchesOnVsOff = RuntimeAsyncModeInspector.FindMismatches(
                net11RuntimeAsync,
                [net11StateMachine, net8Vendor, syncOnly, Path.Combine(tempDir, "Missing.dll")]);

            var mismatch1 = Assert.Single(mismatchesOnVsOff);
            Assert.Equal(RuntimeAsyncMode.RuntimeAsync, mismatch1.ReferenceMode);
            Assert.Equal(RuntimeAsyncMode.StateMachine, mismatch1.TargetMode);
            var warning1 = mismatch1.FormatMsBuildWarning();
            Assert.Contains("warning FLW001:", warning1, StringComparison.Ordinal);
            Assert.Contains("Net11StateMachine.dll", warning1, StringComparison.Ordinal);
            Assert.Contains("runtime-async=off", warning1, StringComparison.Ordinal);
            Assert.Contains("runtime-async=on", warning1, StringComparison.Ordinal);

            // 2. StateMachine test assembly vs Net11 RuntimeAsync subject -> FLW001 mismatch!
            var mismatchesOffVsOn = RuntimeAsyncModeInspector.FindMismatches(
                net11StateMachine,
                [net11RuntimeAsync, net8Vendor, syncOnly]);

            var mismatch2 = Assert.Single(mismatchesOffVsOn);
            Assert.Equal(RuntimeAsyncMode.StateMachine, mismatch2.ReferenceMode);
            Assert.Equal(RuntimeAsyncMode.RuntimeAsync, mismatch2.TargetMode);
            Assert.Contains("warning FLW001:", mismatch2.FormatMsBuildWarning(), StringComparison.Ordinal);

            // 3. SyncOnly reference (Unknown) or missing reference -> no mismatches.
            Assert.Empty(RuntimeAsyncModeInspector.FindMismatches(syncOnly, [net11RuntimeAsync, net11StateMachine]));
            Assert.Empty(RuntimeAsyncModeInspector.FindMismatches(Path.Combine(tempDir, "MissingRef.dll"), [net11RuntimeAsync]));
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void RewriterCli_CheckRuntimeAsyncFlag_EmitsMsBuildWarningOnMismatch()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"faultline-ra-cli-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);

        try
        {
            var refDll = CreateSyntheticAssembly(
                Path.Combine(tempDir, "Tests.dll"),
                "Tests",
                ".NETCoreApp,Version=v11.0",
                emitRuntimeAsyncMethod: true,
                emitStateMachineMethod: false);

            var targetDll = CreateSyntheticAssembly(
                Path.Combine(tempDir, "Subject.dll"),
                "Subject",
                ".NETCoreApp,Version=v11.0",
                emitRuntimeAsyncMethod: false,
                emitStateMachineMethod: true);

            var faultlineDll = typeof(SimWorld).Assembly.Location;

            using var writer = new StringWriter();
            using var errorWriter = new StringWriter();
            var exitCode = RewriterCli.Run(
                [
                    "--faultline", faultlineDll,
                    "--file", targetDll,
                    "--check-runtime-async", refDll,
                ],
                writer,
                errorWriter);
            Assert.Equal(0, exitCode);
            Assert.Equal(string.Empty, errorWriter.ToString());

            var output = writer.ToString();
            Assert.Contains("Faultline.Rewriter : warning FLW001:", output, StringComparison.Ordinal);
            Assert.Contains("Subject.dll", output, StringComparison.Ordinal);
            Assert.Contains("Tests.dll", output, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    private static string CreateSyntheticAssembly(
        string outputPath,
        string assemblyName,
        string targetFrameworkName,
        bool emitRuntimeAsyncMethod,
        bool emitStateMachineMethod)
    {
        var assembly = new AssemblyDefinition(assemblyName, new Version(1, 0, 0, 0));
        var module = new ModuleDefinition($"{assemblyName}.dll", KnownCorLibs.SystemRuntime_v8_0_0_0);
        assembly.Modules.Add(module);

        var importer = module.DefaultImporter;
        var corlib = module.CorLibTypeFactory;

        // Add [assembly: TargetFrameworkAttribute(targetFrameworkName)]
        var tfmAttrType = new TypeReference(
            corlib.CorLibScope,
            "System.Runtime.Versioning",
            "TargetFrameworkAttribute");
        var tfmCtor = new MemberReference(
            tfmAttrType,
            ".ctor",
            MethodSignature.CreateInstance(corlib.Void, [corlib.String]));
        var tfmSig = new CustomAttributeSignature();
        tfmSig.FixedArguments.Add(new CustomAttributeArgument(corlib.String, (Utf8String)targetFrameworkName));
        assembly.CustomAttributes.Add(new CustomAttribute((ICustomAttributeType)importer.ImportMethod(tfmCtor), tfmSig));

        var type = new TypeDefinition(
            assemblyName,
            "Sample",
            TypeAttributes.Public | TypeAttributes.Class,
            corlib.Object.Type);
        module.TopLevelTypes.Add(type);

        var method = new MethodDefinition(
            "RunAsync",
            MethodAttributes.Public | MethodAttributes.Static,
            MethodSignature.CreateStatic(corlib.Void));
        if (emitRuntimeAsyncMethod)
        {
            method.ImplAttributes |= RuntimeAsyncFlag;
        }

        if (emitStateMachineMethod)
        {
            var asmAttrType = new TypeReference(
                corlib.CorLibScope,
                "System.Runtime.CompilerServices",
                "AsyncStateMachineAttribute");
            var typeType = new TypeReference(corlib.CorLibScope, "System", "Type").ToTypeSignature(isValueType: false);
            var asmCtor = new MemberReference(
                asmAttrType,
                ".ctor",
                MethodSignature.CreateInstance(corlib.Void, [typeType]));
            var asmSig = new CustomAttributeSignature();
            asmSig.FixedArguments.Add(new CustomAttributeArgument(typeType, corlib.Object));
            method.CustomAttributes.Add(new CustomAttribute((ICustomAttributeType)importer.ImportMethod(asmCtor), asmSig));
        }

        type.Methods.Add(method);
        module.Write(outputPath);
        return outputPath;
    }
}
