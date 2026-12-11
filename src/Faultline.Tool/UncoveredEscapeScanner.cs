using System.Collections.Immutable;
using AsmResolver.DotNet;
using AsmResolver.DotNet.Signatures;
using AsmResolver.PE.DotNet.Cil;
using Faultline.Rewriter;

namespace Faultline.Tool;

public sealed record UncoveredCallSite(
    string DeclaringType,
    string MethodName,
    string Signature,
    int CallCount,
    ImmutableArray<string> SampleCallers);

/// <summary>
/// Scans a compiled .NET assembly for calls into determinism-sensitive BCL types
/// (time, timers, scheduling, continuations, randomness, networking, filesystem, raw threading)
/// that are not currently intercepted by <see cref="DefaultRewriteRules.All"/>.
/// </summary>
public static class UncoveredEscapeScanner
{
    private const int MaxSampleCallers = 3;

    public static ImmutableArray<UncoveredCallSite> Scan(string assemblyPath)
    {
        var ruleMap = InspectCommand.BuildRuleMap(includeOptInRules: false);
        var module = ModuleDefinition.FromFile(assemblyPath);
        var grouped = new Dictionary<string, (string Type, string Method, int Count, List<string> Callers)>(StringComparer.Ordinal);

        foreach (var type in module.GetAllTypes())
        {
            foreach (var method in type.Methods)
            {
                if (method.CilMethodBody is not { } body)
                {
                    continue;
                }

                var caller = $"{type.FullName}.{method.Name}";
                foreach (var instruction in body.Instructions)
                {
                    if (InspectCommand.TryMatch(instruction, ruleMap, out _))
                    {
                        continue;
                    }

                    if (!TryExtractDescriptor(instruction, out var declType, out var methodName, out var signature))
                    {
                        continue;
                    }

                    if (!IsUncoveredEscapeCandidate(declType, methodName))
                    {
                        continue;
                    }

                    if (!grouped.TryGetValue(signature, out var entry))
                    {
                        entry = (declType, methodName, 0, []);
                    }

                    entry.Count++;
                    if (entry.Callers.Count < MaxSampleCallers && !entry.Callers.Contains(caller))
                    {
                        entry.Callers.Add(caller);
                    }

                    grouped[signature] = entry;
                }
            }
        }

        return
        [
            .. grouped
                .OrderByDescending(kv => kv.Value.Count)
                .ThenBy(kv => kv.Key, StringComparer.Ordinal)
                .Select(kv => new UncoveredCallSite(
                    kv.Value.Type,
                    kv.Value.Method,
                    kv.Key,
                    kv.Value.Count,
                    [.. kv.Value.Callers])),
        ];
    }

    private static bool TryExtractDescriptor(
        CilInstruction instruction,
        out string declaringType,
        out string methodName,
        out string formattedSignature)
    {
        declaringType = string.Empty;
        methodName = string.Empty;
        formattedSignature = string.Empty;

        var isNewObj = instruction.OpCode == CilOpCodes.Newobj;
        var isCall = instruction.OpCode == CilOpCodes.Call || instruction.OpCode == CilOpCodes.Callvirt;
        if (!isCall && !isNewObj)
        {
            return false;
        }

        IMethodDefOrRef? methodRef = instruction.Operand switch
        {
            MethodSpecification { Method: { } genericBase } => genericBase,
            IMethodDefOrRef directRef => directRef,
            _ => null,
        };

        if (methodRef?.DeclaringType is null || methodRef.Name is null || methodRef.Signature is null)
        {
            return false;
        }

        declaringType = methodRef.DeclaringType is TypeSpecification { Signature: GenericInstanceTypeSignature genericDecl }
            && genericDecl.GenericType is not null
            ? genericDecl.GenericType.FullName
            : methodRef.DeclaringType.FullName;

        methodName = methodRef.Name.Value;
        var paramTypes = string.Join(", ", methodRef.Signature.ParameterTypes.Select(DefaultRewriteRules.FormatTypeSignature));
        var genSuffix = methodRef.Signature.GenericParameterCount > 0 ? $"`{methodRef.Signature.GenericParameterCount}" : string.Empty;
        formattedSignature = $"{declaringType}.{methodName}{genSuffix}({paramTypes})";
        return true;
    }

    private static bool IsUncoveredEscapeCandidate(string type, string method)
        => type switch
        {
            "System.DateTime" or "System.DateTimeOffset" => method is "get_UtcNow" or "get_Now" or "get_Today",
            "System.Diagnostics.Stopwatch" => method is "GetTimestamp" or "GetElapsedTime" or ".ctor" or "StartNew" or "Start" or "Stop" or "Reset" or "Restart" or "get_Elapsed" or "get_ElapsedTicks" or "get_ElapsedMilliseconds" or "get_IsRunning",
            "System.Environment" => method is "get_TickCount" or "get_TickCount64",
            "System.TimeProvider" => method is "get_System" or "GetUtcNow" or "GetLocalNow" or "GetTimestamp" or "get_TimestampFrequency" or "GetElapsedTime" or "CreateTimer",
            "System.Threading.Timer" or "System.Timers.Timer" or "System.Threading.PeriodicTimer" => method is ".ctor" or "Change" or "Start" or "Stop" or "Close" or "Dispose" or "DisposeAsync" or "add_Elapsed" or "remove_Elapsed",
            "System.Threading.Tasks.Task" or "System.Threading.Tasks.Task`1" => method is "Run" or "Delay" or "Yield" or "WaitAsync" or "ContinueWith" or "ConfigureAwait" or "WhenEach",
            "System.Threading.Tasks.ValueTask" or "System.Threading.Tasks.ValueTask`1" => method is "ConfigureAwait",
            "System.Threading.Tasks.TaskFactory" or "System.Threading.Tasks.TaskFactory`1" => method is "StartNew" or "ContinueWhenAll" or "ContinueWhenAny" or "FromAsync",
            "System.Threading.Tasks.TaskAsyncEnumerableExtensions" or "System.Runtime.CompilerServices.ConfiguredCancelableAsyncEnumerable`1" => method is "ConfigureAwait",
            "System.Threading.ThreadPool" => method is "QueueUserWorkItem" or "UnsafeQueueUserWorkItem" or "RegisterWaitForSingleObject" or "UnsafeRegisterWaitForSingleObject",
            "System.Threading.Tasks.Parallel" => method is "For" or "ForEach" or "ForEachAsync" or "Invoke",
            "System.Threading.Thread" => method is ".ctor" or "Start" or "Sleep",
            "System.Threading.SemaphoreSlim" => method is "WaitAsync" or "Wait" or "Release",
            "System.Threading.CancellationTokenSource" => method is "CancelAfter" or "CancelAsync",
            "System.Random" => method is ".ctor" or "get_Shared",
            "System.Guid" => method is "NewGuid" or "CreateVersion7",
            "System.Security.Cryptography.RandomNumberGenerator" => method is "Fill" or "GetBytes" or "GetNonZeroBytes" or "GetInt32" or "GetItems" or "GetHexString" or "GetString" or "Shuffle",
            "System.Net.Dns" => method is "GetHostName" or "GetHostAddresses" or "GetHostAddressesAsync" or "GetHostEntry" or "GetHostEntryAsync",
            "System.Net.Sockets.TcpClient" or "System.Net.Sockets.TcpListener" or "System.Net.Sockets.UdpClient" or "System.Net.Sockets.Socket" or "System.Net.Sockets.NetworkStream" => IsSocketEscapeMethod(method),
            "System.Net.Http.HttpClient" or "System.Net.Http.SocketsHttpHandler" or "System.Net.Http.HttpClientHandler" => method == ".ctor",
            "System.IO.File" or "System.IO.FileStream" or "System.IO.Directory" => IsFileEscapeMethod(method),
            _ => false,
        };

    private static bool IsSocketEscapeMethod(string method)
        => method is ".ctor" or "Bind" or "Listen" or "Start" or "Stop" or "Accept" or "AcceptAsync" or "AcceptTcpClient" or "AcceptTcpClientAsync"
            or "Connect" or "ConnectAsync" or "Send" or "SendAsync" or "SendTo" or "SendToAsync"
            or "Receive" or "ReceiveAsync" or "ReceiveFrom" or "ReceiveFromAsync"
            or "Poll" or "Select" or "Shutdown" or "Close" or "Dispose"
            or "JoinMulticastGroup" or "DropMulticastGroup" or "GetStream"
            or "get_Available" or "get_Connected" or "get_LocalEndPoint" or "get_RemoteEndPoint" or "get_LocalEndpoint"
            or "GetSocketOption" or "SetSocketOption";

    private static bool IsFileEscapeMethod(string method)
        => method is ".ctor" or "Exists" or "Delete" or "Open" or "OpenRead" or "OpenWrite" or "Create" or "CreateDirectory"
            or "ReadAllBytes" or "ReadAllBytesAsync" or "WriteAllBytes" or "WriteAllBytesAsync"
            or "ReadAllText" or "ReadAllTextAsync" or "WriteAllText" or "WriteAllTextAsync"
            or "ReadAllLines" or "ReadAllLinesAsync" or "WriteAllLines" or "WriteAllLinesAsync"
            or "AppendAllText" or "AppendAllTextAsync" or "AppendAllLines" or "AppendAllLinesAsync"
            or "Move" or "Copy" or "Replace" or "GetFiles" or "EnumerateFiles" or "GetDirectories" or "EnumerateDirectories";
}
