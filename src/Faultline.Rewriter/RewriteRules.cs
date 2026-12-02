using System.Collections.Immutable;
using AsmResolver.DotNet.Signatures;

namespace Faultline.Rewriter;

public sealed record RewriteRule(
    string SourceType,
    string SourceMethod,
    ImmutableArray<string> SourceParameterTypes,
    int GenericParameterCount,
    bool IsConstructor,
    bool IsInstanceMethod,
    string TargetType,
    string TargetMethod);

public static class DefaultRewriteRules
{
    public static IReadOnlyList<RewriteRule> All { get; } =
    [
        // Time
        Call("System.DateTime", "get_UtcNow", [], "Faultline.Interception.SimTimeHooks", "GetUtcNow"),
        Call("System.DateTime", "get_Now", [], "Faultline.Interception.SimTimeHooks", "GetNow"),
        Call("System.DateTime", "get_Today", [], "Faultline.Interception.SimTimeHooks", "GetToday"),
        Call("System.DateTimeOffset", "get_UtcNow", [], "Faultline.Interception.SimTimeHooks", "GetDateTimeOffsetUtcNow"),
        Call("System.DateTimeOffset", "get_Now", [], "Faultline.Interception.SimTimeHooks", "GetDateTimeOffsetNow"),
        Call("System.Diagnostics.Stopwatch", "GetTimestamp", [], "Faultline.Interception.SimTimeHooks", "GetTimestamp"),
        Call("System.Environment", "get_TickCount64", [], "Faultline.Interception.SimTimeHooks", "GetTickCount64"),
        Call("System.Environment", "get_TickCount", [], "Faultline.Interception.SimTimeHooks", "GetTickCount"),
        Call("System.TimeProvider", "get_System", [], "Faultline.Interception.SimTimeHooks", "GetSystemTimeProvider"),
        Ctor("System.Threading.PeriodicTimer", ["System.TimeSpan"], "Faultline.Interception.SimTimeHooks", "CreatePeriodicTimer"),

        // Timers / Task.Delay
        Call("System.Threading.Tasks.Task", "Delay", ["System.Int32"], "Faultline.Interception.SimTimeHooks", "Delay"),
        Call("System.Threading.Tasks.Task", "Delay", ["System.Int32", "System.Threading.CancellationToken"], "Faultline.Interception.SimTimeHooks", "Delay"),
        Call("System.Threading.Tasks.Task", "Delay", ["System.TimeSpan"], "Faultline.Interception.SimTimeHooks", "Delay"),
        Call("System.Threading.Tasks.Task", "Delay", ["System.TimeSpan", "System.Threading.CancellationToken"], "Faultline.Interception.SimTimeHooks", "Delay"),

        // Randomness & GUIDs
        Call("System.Random", "get_Shared", [], "Faultline.Interception.SimRandomHooks", "GetSharedRandom"),
        Ctor("System.Random", [], "Faultline.Interception.SimRandomHooks", "CreateRandom"),
        Call("System.Guid", "NewGuid", [], "Faultline.Interception.SimRandomHooks", "NewGuid"),
        Call("System.Guid", "CreateVersion7", [], "Faultline.Interception.SimRandomHooks", "CreateVersion7"),
        Call("System.Guid", "CreateVersion7", ["System.DateTimeOffset"], "Faultline.Interception.SimRandomHooks", "CreateVersion7"),
        Call("System.Security.Cryptography.RandomNumberGenerator", "Fill", ["System.Span`1<System.Byte>"], "Faultline.Interception.SimRandomHooks", "FillCryptoBytes"),
        Call("System.Security.Cryptography.RandomNumberGenerator", "GetBytes", ["System.Int32"], "Faultline.Interception.SimRandomHooks", "GetCryptoBytes"),

        // Task scheduling & ThreadPool
        Call("System.Threading.Tasks.Task", "Run", ["System.Action"], "Faultline.Interception.SimSchedulerHooks", "Run"),
        Call("System.Threading.Tasks.Task", "Run", ["System.Action", "System.Threading.CancellationToken"], "Faultline.Interception.SimSchedulerHooks", "Run"),
        Call("System.Threading.Tasks.Task", "Run", ["System.Func`1<System.Threading.Tasks.Task>"], "Faultline.Interception.SimSchedulerHooks", "Run"),
        Call("System.Threading.Tasks.Task", "Run", ["System.Func`1<System.Threading.Tasks.Task>", "System.Threading.CancellationToken"], "Faultline.Interception.SimSchedulerHooks", "Run"),
        GenericCall("System.Threading.Tasks.Task", "Run", 1, ["System.Func`1<!!0>"], "Faultline.Interception.SimSchedulerHooks", "Run"),
        GenericCall("System.Threading.Tasks.Task", "Run", 1, ["System.Func`1<!!0>", "System.Threading.CancellationToken"], "Faultline.Interception.SimSchedulerHooks", "Run"),
        GenericCall("System.Threading.Tasks.Task", "Run", 1, ["System.Func`1<System.Threading.Tasks.Task`1<!!0>>"], "Faultline.Interception.SimSchedulerHooks", "Run"),
        GenericCall("System.Threading.Tasks.Task", "Run", 1, ["System.Func`1<System.Threading.Tasks.Task`1<!!0>>", "System.Threading.CancellationToken"], "Faultline.Interception.SimSchedulerHooks", "Run"),
        Call("System.Threading.ThreadPool", "QueueUserWorkItem", ["System.Threading.WaitCallback"], "Faultline.Interception.SimSchedulerHooks", "QueueUserWorkItem"),
        Call("System.Threading.ThreadPool", "QueueUserWorkItem", ["System.Threading.WaitCallback", "System.Object"], "Faultline.Interception.SimSchedulerHooks", "QueueUserWorkItem"),
        InstanceCall("System.Threading.Tasks.TaskFactory", "StartNew", ["System.Action"], "Faultline.Interception.SimSchedulerHooks", "StartNew"),
        InstanceCall("System.Threading.Tasks.TaskFactory", "StartNew", ["System.Action", "System.Threading.CancellationToken"], "Faultline.Interception.SimSchedulerHooks", "StartNew"),
        GenericInstanceCall("System.Threading.Tasks.TaskFactory", "StartNew", 1, ["System.Func`1<!!0>"], "Faultline.Interception.SimSchedulerHooks", "StartNew"),
        GenericInstanceCall("System.Threading.Tasks.TaskFactory", "StartNew", 1, ["System.Func`1<!!0>", "System.Threading.CancellationToken"], "Faultline.Interception.SimSchedulerHooks", "StartNew"),

        // Cancellation timers
        Ctor("System.Threading.CancellationTokenSource", ["System.Int32"], "Faultline.Interception.SimTimeHooks", "CreateCancellationTokenSource"),
        Ctor("System.Threading.CancellationTokenSource", ["System.TimeSpan"], "Faultline.Interception.SimTimeHooks", "CreateCancellationTokenSource"),
        InstanceCall("System.Threading.CancellationTokenSource", "CancelAfter", ["System.Int32"], "Faultline.Interception.SimTimeHooks", "CancelAfter"),
        InstanceCall("System.Threading.CancellationTokenSource", "CancelAfter", ["System.TimeSpan"], "Faultline.Interception.SimTimeHooks", "CancelAfter"),

        // Networking / HTTP / DNS
        Ctor("System.Net.Http.SocketsHttpHandler", [], "Faultline.Interception.SimNetworkHooks", "CreateSocketsHttpHandler"),
        Ctor("System.Net.Http.HttpClient", [], "Faultline.Interception.SimNetworkHooks", "CreateHttpClient"),
        Call("System.Net.Dns", "GetHostAddressesAsync", ["System.String"], "Faultline.Interception.SimNetworkHooks", "GetHostAddressesAsync"),
        Call("System.Net.Dns", "GetHostAddressesAsync", ["System.String", "System.Threading.CancellationToken"], "Faultline.Interception.SimNetworkHooks", "GetHostAddressesAsync"),
        Call("System.Net.Dns", "GetHostEntryAsync", ["System.String"], "Faultline.Interception.SimNetworkHooks", "GetHostEntryAsync"),
        Call("System.Net.Dns", "GetHostEntryAsync", ["System.String", "System.Threading.CancellationToken"], "Faultline.Interception.SimNetworkHooks", "GetHostEntryAsync"),

        // Filesystem (System.IO.File)
        Call("System.IO.File", "ReadAllBytesAsync", ["System.String", "System.Threading.CancellationToken"], "Faultline.Interception.SimFileHooks", "ReadAllBytesAsync"),
        Call("System.IO.File", "WriteAllBytesAsync", ["System.String", "System.Byte[]", "System.Threading.CancellationToken"], "Faultline.Interception.SimFileHooks", "WriteAllBytesAsync"),
        Call("System.IO.File", "ReadAllTextAsync", ["System.String", "System.Threading.CancellationToken"], "Faultline.Interception.SimFileHooks", "ReadAllTextAsync"),
        Call("System.IO.File", "WriteAllTextAsync", ["System.String", "System.String", "System.Threading.CancellationToken"], "Faultline.Interception.SimFileHooks", "WriteAllTextAsync"),
        Call("System.IO.File", "Exists", ["System.String"], "Faultline.Interception.SimFileHooks", "Exists"),
        Call("System.IO.File", "Delete", ["System.String"], "Faultline.Interception.SimFileHooks", "Delete"),
    ];

    public static string FormatTypeSignature(TypeSignature signature) => signature switch
    {
        GenericParameterSignature gp => gp.ParameterType == GenericParameterType.Method
            ? $"!!{gp.Index}"
            : $"!{gp.Index}",
        GenericInstanceTypeSignature gi =>
            $"{gi.GenericType.FullName}<{string.Join(",", gi.TypeArguments.Select(FormatTypeSignature))}>",
        SzArrayTypeSignature arr => $"{FormatTypeSignature(arr.BaseType)}[]",
        ByReferenceTypeSignature byRef => $"{FormatTypeSignature(byRef.BaseType)}&",
        _ => signature.FullName,
    };

    private static RewriteRule Call(
        string sourceType,
        string sourceMethod,
        ImmutableArray<string> paramTypes,
        string targetType,
        string targetMethod)
        => new(sourceType, sourceMethod, paramTypes, GenericParameterCount: 0, IsConstructor: false, IsInstanceMethod: false, targetType, targetMethod);

    private static RewriteRule InstanceCall(
        string sourceType,
        string sourceMethod,
        ImmutableArray<string> paramTypes,
        string targetType,
        string targetMethod)
        => new(sourceType, sourceMethod, paramTypes, GenericParameterCount: 0, IsConstructor: false, IsInstanceMethod: true, targetType, targetMethod);

    private static RewriteRule GenericCall(
        string sourceType,
        string sourceMethod,
        int genericParamCount,
        ImmutableArray<string> paramTypes,
        string targetType,
        string targetMethod)
        => new(sourceType, sourceMethod, paramTypes, genericParamCount, IsConstructor: false, IsInstanceMethod: false, targetType, targetMethod);

    private static RewriteRule GenericInstanceCall(
        string sourceType,
        string sourceMethod,
        int genericParamCount,
        ImmutableArray<string> paramTypes,
        string targetType,
        string targetMethod)
        => new(sourceType, sourceMethod, paramTypes, genericParamCount, IsConstructor: false, IsInstanceMethod: true, targetType, targetMethod);

    private static RewriteRule Ctor(
        string sourceType,
        ImmutableArray<string> paramTypes,
        string targetType,
        string targetMethod)
        => new(sourceType, ".ctor", paramTypes, GenericParameterCount: 0, IsConstructor: true, IsInstanceMethod: false, targetType, targetMethod);
}
