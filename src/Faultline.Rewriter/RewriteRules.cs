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
    string TargetMethod,
    bool IsGenericDeclaringType = false,
    bool IsValueTypeReceiver = false,
    bool CallvirtOnly = false,
    int DeclaringGenericParameterCount = 0);

public static class DefaultRewriteRules
{
    /// <summary>
    /// Opt-in rewrite rule replacing <c>new Random(int)</c> with <c>SimRandomHooks.CreateRandom(int)</c>.
    /// Enabled when <see cref="RewriteOptions.RewriteSeededRandom"/> is <see langword="true"/> so libraries that
    /// cache seeded <see cref="Random"/> instances in <c>static</c> or <c>[ThreadStatic]</c> fields (such as
    /// <c>netstandard2.0</c> thread-local RNG wrappers) do not leak PRNG state across simulation runs.
    /// </summary>
    public static RewriteRule SeededRandomRule { get; } =
        Ctor("System.Random", ["System.Int32"], "Faultline.Interception.SimRandomHooks", "CreateRandom");

    public static IReadOnlyList<RewriteRule> All { get; } =
    [
        // Time
        Call("System.DateTime", "get_UtcNow", [], "Faultline.Interception.SimTimeHooks", "GetUtcNow"),
        Call("System.DateTime", "get_Now", [], "Faultline.Interception.SimTimeHooks", "GetNow"),
        Call("System.DateTime", "get_Today", [], "Faultline.Interception.SimTimeHooks", "GetToday"),
        Call("System.DateTimeOffset", "get_UtcNow", [], "Faultline.Interception.SimTimeHooks", "GetDateTimeOffsetUtcNow"),
        Call("System.DateTimeOffset", "get_Now", [], "Faultline.Interception.SimTimeHooks", "GetDateTimeOffsetNow"),
        Call("System.Diagnostics.Stopwatch", "GetTimestamp", [], "Faultline.Interception.SimTimeHooks", "GetTimestamp"),
        Call("System.Diagnostics.Stopwatch", "GetElapsedTime", ["System.Int64"], "Faultline.Interception.SimTimeHooks", "GetElapsedTime"),
        Call("System.Diagnostics.Stopwatch", "GetElapsedTime", ["System.Int64", "System.Int64"], "Faultline.Interception.SimTimeHooks", "GetElapsedTime"),
        Ctor("System.Diagnostics.Stopwatch", [], "Faultline.Interception.SimStopwatchHooks", "CreateStopwatch"),
        Call("System.Diagnostics.Stopwatch", "StartNew", [], "Faultline.Interception.SimStopwatchHooks", "StartNewStopwatch"),
        InstanceCall("System.Diagnostics.Stopwatch", "Start", [], "Faultline.Interception.SimStopwatchHooks", "Start"),
        InstanceCall("System.Diagnostics.Stopwatch", "Stop", [], "Faultline.Interception.SimStopwatchHooks", "Stop"),
        InstanceCall("System.Diagnostics.Stopwatch", "Reset", [], "Faultline.Interception.SimStopwatchHooks", "Reset"),
        InstanceCall("System.Diagnostics.Stopwatch", "Restart", [], "Faultline.Interception.SimStopwatchHooks", "Restart"),
        InstanceCall("System.Diagnostics.Stopwatch", "get_Elapsed", [], "Faultline.Interception.SimStopwatchHooks", "GetElapsed"),
        InstanceCall("System.Diagnostics.Stopwatch", "get_ElapsedTicks", [], "Faultline.Interception.SimStopwatchHooks", "GetElapsedTicks"),
        InstanceCall("System.Diagnostics.Stopwatch", "get_ElapsedMilliseconds", [], "Faultline.Interception.SimStopwatchHooks", "GetElapsedMilliseconds"),
        InstanceCall("System.Diagnostics.Stopwatch", "get_IsRunning", [], "Faultline.Interception.SimStopwatchHooks", "GetIsRunning"),
        Call("System.Environment", "get_TickCount64", [], "Faultline.Interception.SimTimeHooks", "GetTickCount64"),
        Call("System.Environment", "get_TickCount", [], "Faultline.Interception.SimTimeHooks", "GetTickCount"),
        Call("System.TimeProvider", "get_System", [], "Faultline.Interception.SimTimeHooks", "GetSystemTimeProvider"),
        VirtualInstanceCall("System.TimeProvider", "GetUtcNow", [], "Faultline.Interception.SimTimeHooks", "GetUtcNow"),
        VirtualInstanceCall("System.TimeProvider", "GetLocalNow", [], "Faultline.Interception.SimTimeHooks", "GetLocalNow"),
        VirtualInstanceCall("System.TimeProvider", "GetTimestamp", [], "Faultline.Interception.SimTimeHooks", "GetTimestamp"),
        VirtualInstanceCall("System.TimeProvider", "GetElapsedTime", ["System.Int64"], "Faultline.Interception.SimTimeHooks", "GetElapsedTime"),
        VirtualInstanceCall("System.TimeProvider", "GetElapsedTime", ["System.Int64", "System.Int64"], "Faultline.Interception.SimTimeHooks", "GetElapsedTime"),
        VirtualInstanceCall("System.TimeProvider", "CreateTimer", ["System.Threading.TimerCallback", "System.Object", "System.TimeSpan", "System.TimeSpan"], "Faultline.Interception.SimTimeHooks", "CreateTimer"),
        Ctor("System.Threading.PeriodicTimer", ["System.TimeSpan"], "Faultline.Interception.SimTimeHooks", "CreatePeriodicTimer"),
        Ctor("System.Threading.PeriodicTimer", ["System.TimeSpan", "System.TimeProvider"], "Faultline.Interception.SimTimeHooks", "CreatePeriodicTimer"),

        // Timers / Task.Delay
        Call("System.Threading.Tasks.Task", "Delay", ["System.Int32"], "Faultline.Interception.SimTimeHooks", "Delay"),
        Call("System.Threading.Tasks.Task", "Delay", ["System.Int32", "System.Threading.CancellationToken"], "Faultline.Interception.SimTimeHooks", "Delay"),
        Call("System.Threading.Tasks.Task", "Delay", ["System.TimeSpan"], "Faultline.Interception.SimTimeHooks", "Delay"),
        Call("System.Threading.Tasks.Task", "Delay", ["System.TimeSpan", "System.Threading.CancellationToken"], "Faultline.Interception.SimTimeHooks", "Delay"),
        Call("System.Threading.Tasks.Task", "Delay", ["System.TimeSpan", "System.TimeProvider"], "Faultline.Interception.SimTimeHooks", "Delay"),
        Call("System.Threading.Tasks.Task", "Delay", ["System.TimeSpan", "System.TimeProvider", "System.Threading.CancellationToken"], "Faultline.Interception.SimTimeHooks", "Delay"),
        InstanceCall("System.Threading.Tasks.Task", "WaitAsync", ["System.Threading.CancellationToken"], "Faultline.Interception.SimTimeHooks", "WaitAsync"),
        InstanceCall("System.Threading.Tasks.Task", "WaitAsync", ["System.TimeSpan"], "Faultline.Interception.SimTimeHooks", "WaitAsync"),
        InstanceCall("System.Threading.Tasks.Task", "WaitAsync", ["System.TimeSpan", "System.Threading.CancellationToken"], "Faultline.Interception.SimTimeHooks", "WaitAsync"),
        InstanceCall("System.Threading.Tasks.Task", "WaitAsync", ["System.TimeSpan", "System.TimeProvider"], "Faultline.Interception.SimTimeHooks", "WaitAsync"),
        InstanceCall("System.Threading.Tasks.Task", "WaitAsync", ["System.TimeSpan", "System.TimeProvider", "System.Threading.CancellationToken"], "Faultline.Interception.SimTimeHooks", "WaitAsync"),
        GenericTypeInstanceCall("System.Threading.Tasks.Task`1", "WaitAsync", 1, ["System.Threading.CancellationToken"], "Faultline.Interception.SimTimeHooks", "WaitAsync"),
        GenericTypeInstanceCall("System.Threading.Tasks.Task`1", "WaitAsync", 1, ["System.TimeSpan"], "Faultline.Interception.SimTimeHooks", "WaitAsync"),
        GenericTypeInstanceCall("System.Threading.Tasks.Task`1", "WaitAsync", 1, ["System.TimeSpan", "System.Threading.CancellationToken"], "Faultline.Interception.SimTimeHooks", "WaitAsync"),
        GenericTypeInstanceCall("System.Threading.Tasks.Task`1", "WaitAsync", 1, ["System.TimeSpan", "System.TimeProvider"], "Faultline.Interception.SimTimeHooks", "WaitAsync"),
        GenericTypeInstanceCall("System.Threading.Tasks.Task`1", "WaitAsync", 1, ["System.TimeSpan", "System.TimeProvider", "System.Threading.CancellationToken"], "Faultline.Interception.SimTimeHooks", "WaitAsync"),
        InstanceCall("System.Threading.SemaphoreSlim", "WaitAsync", [], "Faultline.Interception.SimTimeHooks", "WaitAsync"),
        InstanceCall("System.Threading.SemaphoreSlim", "WaitAsync", ["System.Threading.CancellationToken"], "Faultline.Interception.SimTimeHooks", "WaitAsync"),
        InstanceCall("System.Threading.SemaphoreSlim", "WaitAsync", ["System.Int32"], "Faultline.Interception.SimTimeHooks", "WaitAsync"),
        InstanceCall("System.Threading.SemaphoreSlim", "WaitAsync", ["System.TimeSpan"], "Faultline.Interception.SimTimeHooks", "WaitAsync"),
        InstanceCall("System.Threading.SemaphoreSlim", "WaitAsync", ["System.Int32", "System.Threading.CancellationToken"], "Faultline.Interception.SimTimeHooks", "WaitAsync"),
        InstanceCall("System.Threading.SemaphoreSlim", "WaitAsync", ["System.TimeSpan", "System.Threading.CancellationToken"], "Faultline.Interception.SimTimeHooks", "WaitAsync"),
        InstanceCall("System.Threading.SemaphoreSlim", "Release", [], "Faultline.Interception.SimTimeHooks", "Release"),
        InstanceCall("System.Threading.SemaphoreSlim", "Release", ["System.Int32"], "Faultline.Interception.SimTimeHooks", "Release"),

        // Randomness & GUIDs
        Call("System.Random", "get_Shared", [], "Faultline.Interception.SimRandomHooks", "GetSharedRandom"),
        Ctor("System.Random", [], "Faultline.Interception.SimRandomHooks", "CreateRandom"),
        Call("System.Guid", "NewGuid", [], "Faultline.Interception.SimRandomHooks", "NewGuid"),
        Call("System.Guid", "CreateVersion7", [], "Faultline.Interception.SimRandomHooks", "CreateVersion7"),
        Call("System.Guid", "CreateVersion7", ["System.DateTimeOffset"], "Faultline.Interception.SimRandomHooks", "CreateVersion7"),
        Call("System.Security.Cryptography.RandomNumberGenerator", "Fill", ["System.Span`1<System.Byte>"], "Faultline.Interception.SimRandomHooks", "FillCryptoBytes"),
        Call("System.Security.Cryptography.RandomNumberGenerator", "GetBytes", ["System.Int32"], "Faultline.Interception.SimRandomHooks", "GetCryptoBytes"),
        VirtualInstanceCall("System.Security.Cryptography.RandomNumberGenerator", "GetBytes", ["System.Byte[]"], "Faultline.Interception.SimRandomHooks", "GetCryptoBytes"),
        VirtualInstanceCall("System.Security.Cryptography.RandomNumberGenerator", "GetBytes", ["System.Byte[]", "System.Int32", "System.Int32"], "Faultline.Interception.SimRandomHooks", "GetCryptoBytes"),
        VirtualInstanceCall("System.Security.Cryptography.RandomNumberGenerator", "GetBytes", ["System.Span`1<System.Byte>"], "Faultline.Interception.SimRandomHooks", "GetCryptoBytes"),
        VirtualInstanceCall("System.Security.Cryptography.RandomNumberGenerator", "GetNonZeroBytes", ["System.Byte[]"], "Faultline.Interception.SimRandomHooks", "GetNonZeroCryptoBytes"),
        VirtualInstanceCall("System.Security.Cryptography.RandomNumberGenerator", "GetNonZeroBytes", ["System.Span`1<System.Byte>"], "Faultline.Interception.SimRandomHooks", "GetNonZeroCryptoBytes"),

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
        GenericCall("System.Threading.ThreadPool", "QueueUserWorkItem", 1, ["System.Action`1<!!0>", "!!0", "System.Boolean"], "Faultline.Interception.SimSchedulerHooks", "QueueUserWorkItem"),
        Call("System.Threading.ThreadPool", "UnsafeQueueUserWorkItem", ["System.Threading.WaitCallback", "System.Object"], "Faultline.Interception.SimSchedulerHooks", "UnsafeQueueUserWorkItem"),
        GenericCall("System.Threading.ThreadPool", "UnsafeQueueUserWorkItem", 1, ["System.Action`1<!!0>", "!!0", "System.Boolean"], "Faultline.Interception.SimSchedulerHooks", "UnsafeQueueUserWorkItem"),
        Call("System.Threading.ThreadPool", "UnsafeQueueUserWorkItem", ["System.Threading.IThreadPoolWorkItem", "System.Boolean"], "Faultline.Interception.SimSchedulerHooks", "UnsafeQueueUserWorkItem"),
        InstanceCall("System.Threading.Tasks.TaskFactory", "StartNew", ["System.Action"], "Faultline.Interception.SimSchedulerHooks", "StartNew"),
        InstanceCall("System.Threading.Tasks.TaskFactory", "StartNew", ["System.Action", "System.Threading.CancellationToken"], "Faultline.Interception.SimSchedulerHooks", "StartNew"),
        InstanceCall("System.Threading.Tasks.TaskFactory", "StartNew", ["System.Action", "System.Threading.Tasks.TaskCreationOptions"], "Faultline.Interception.SimSchedulerHooks", "StartNew"),
        InstanceCall("System.Threading.Tasks.TaskFactory", "StartNew", ["System.Action", "System.Threading.CancellationToken", "System.Threading.Tasks.TaskCreationOptions", "System.Threading.Tasks.TaskScheduler"], "Faultline.Interception.SimSchedulerHooks", "StartNew"),
        InstanceCall("System.Threading.Tasks.TaskFactory", "StartNew", ["System.Action`1<System.Object>", "System.Object"], "Faultline.Interception.SimSchedulerHooks", "StartNew"),
        InstanceCall("System.Threading.Tasks.TaskFactory", "StartNew", ["System.Action`1<System.Object>", "System.Object", "System.Threading.CancellationToken"], "Faultline.Interception.SimSchedulerHooks", "StartNew"),
        InstanceCall("System.Threading.Tasks.TaskFactory", "StartNew", ["System.Action`1<System.Object>", "System.Object", "System.Threading.Tasks.TaskCreationOptions"], "Faultline.Interception.SimSchedulerHooks", "StartNew"),
        InstanceCall("System.Threading.Tasks.TaskFactory", "StartNew", ["System.Action`1<System.Object>", "System.Object", "System.Threading.CancellationToken", "System.Threading.Tasks.TaskCreationOptions", "System.Threading.Tasks.TaskScheduler"], "Faultline.Interception.SimSchedulerHooks", "StartNew"),
        GenericInstanceCall("System.Threading.Tasks.TaskFactory", "StartNew", 1, ["System.Func`1<!!0>"], "Faultline.Interception.SimSchedulerHooks", "StartNew"),
        GenericInstanceCall("System.Threading.Tasks.TaskFactory", "StartNew", 1, ["System.Func`1<!!0>", "System.Threading.CancellationToken"], "Faultline.Interception.SimSchedulerHooks", "StartNew"),
        GenericInstanceCall("System.Threading.Tasks.TaskFactory", "StartNew", 1, ["System.Func`1<!!0>", "System.Threading.Tasks.TaskCreationOptions"], "Faultline.Interception.SimSchedulerHooks", "StartNew"),
        GenericInstanceCall("System.Threading.Tasks.TaskFactory", "StartNew", 1, ["System.Func`1<!!0>", "System.Threading.CancellationToken", "System.Threading.Tasks.TaskCreationOptions", "System.Threading.Tasks.TaskScheduler"], "Faultline.Interception.SimSchedulerHooks", "StartNew"),
        GenericInstanceCall("System.Threading.Tasks.TaskFactory", "StartNew", 1, ["System.Func`2<System.Object,!!0>", "System.Object"], "Faultline.Interception.SimSchedulerHooks", "StartNew"),
        GenericInstanceCall("System.Threading.Tasks.TaskFactory", "StartNew", 1, ["System.Func`2<System.Object,!!0>", "System.Object", "System.Threading.CancellationToken"], "Faultline.Interception.SimSchedulerHooks", "StartNew"),
        GenericInstanceCall("System.Threading.Tasks.TaskFactory", "StartNew", 1, ["System.Func`2<System.Object,!!0>", "System.Object", "System.Threading.Tasks.TaskCreationOptions"], "Faultline.Interception.SimSchedulerHooks", "StartNew"),
        GenericInstanceCall("System.Threading.Tasks.TaskFactory", "StartNew", 1, ["System.Func`2<System.Object,!!0>", "System.Object", "System.Threading.CancellationToken", "System.Threading.Tasks.TaskCreationOptions", "System.Threading.Tasks.TaskScheduler"], "Faultline.Interception.SimSchedulerHooks", "StartNew"),
        InstanceCall("System.Threading.Tasks.Task", "ContinueWith", ["System.Action`1<System.Threading.Tasks.Task>"], "Faultline.Interception.SimContinuationHooks", "ContinueWith"),
        InstanceCall("System.Threading.Tasks.Task", "ContinueWith", ["System.Action`1<System.Threading.Tasks.Task>", "System.Threading.CancellationToken"], "Faultline.Interception.SimContinuationHooks", "ContinueWith"),
        InstanceCall("System.Threading.Tasks.Task", "ContinueWith", ["System.Action`1<System.Threading.Tasks.Task>", "System.Threading.Tasks.TaskContinuationOptions"], "Faultline.Interception.SimContinuationHooks", "ContinueWith"),
        InstanceCall("System.Threading.Tasks.Task", "ContinueWith", ["System.Action`1<System.Threading.Tasks.Task>", "System.Threading.Tasks.TaskScheduler"], "Faultline.Interception.SimContinuationHooks", "ContinueWith"),
        InstanceCall("System.Threading.Tasks.Task", "ContinueWith", ["System.Action`1<System.Threading.Tasks.Task>", "System.Threading.CancellationToken", "System.Threading.Tasks.TaskContinuationOptions", "System.Threading.Tasks.TaskScheduler"], "Faultline.Interception.SimContinuationHooks", "ContinueWith"),
        GenericInstanceCall("System.Threading.Tasks.Task", "ContinueWith", 1, ["System.Func`2<System.Threading.Tasks.Task,!!0>"], "Faultline.Interception.SimContinuationHooks", "ContinueWith"),
        GenericInstanceCall("System.Threading.Tasks.Task", "ContinueWith", 1, ["System.Func`2<System.Threading.Tasks.Task,!!0>", "System.Threading.CancellationToken"], "Faultline.Interception.SimContinuationHooks", "ContinueWith"),
        GenericInstanceCall("System.Threading.Tasks.Task", "ContinueWith", 1, ["System.Func`2<System.Threading.Tasks.Task,!!0>", "System.Threading.Tasks.TaskContinuationOptions"], "Faultline.Interception.SimContinuationHooks", "ContinueWith"),
        GenericInstanceCall("System.Threading.Tasks.Task", "ContinueWith", 1, ["System.Func`2<System.Threading.Tasks.Task,!!0>", "System.Threading.Tasks.TaskScheduler"], "Faultline.Interception.SimContinuationHooks", "ContinueWith"),
        GenericInstanceCall("System.Threading.Tasks.Task", "ContinueWith", 1, ["System.Func`2<System.Threading.Tasks.Task,!!0>", "System.Threading.CancellationToken", "System.Threading.Tasks.TaskContinuationOptions", "System.Threading.Tasks.TaskScheduler"], "Faultline.Interception.SimContinuationHooks", "ContinueWith"),
        GenericTypeInstanceCall("System.Threading.Tasks.Task`1", "ContinueWith", 1, ["System.Action`1<System.Threading.Tasks.Task`1<!0>>"], "Faultline.Interception.SimContinuationHooks", "ContinueWith"),
        GenericTypeInstanceCall("System.Threading.Tasks.Task`1", "ContinueWith", 1, ["System.Action`1<System.Threading.Tasks.Task`1<!0>>", "System.Threading.CancellationToken"], "Faultline.Interception.SimContinuationHooks", "ContinueWith"),
        GenericTypeInstanceCall("System.Threading.Tasks.Task`1", "ContinueWith", 1, ["System.Action`1<System.Threading.Tasks.Task`1<!0>>", "System.Threading.Tasks.TaskContinuationOptions"], "Faultline.Interception.SimContinuationHooks", "ContinueWith"),
        GenericTypeInstanceCall("System.Threading.Tasks.Task`1", "ContinueWith", 1, ["System.Action`1<System.Threading.Tasks.Task`1<!0>>", "System.Threading.Tasks.TaskScheduler"], "Faultline.Interception.SimContinuationHooks", "ContinueWith"),
        GenericTypeInstanceCall("System.Threading.Tasks.Task`1", "ContinueWith", 1, ["System.Action`1<System.Threading.Tasks.Task`1<!0>>", "System.Threading.CancellationToken", "System.Threading.Tasks.TaskContinuationOptions", "System.Threading.Tasks.TaskScheduler"], "Faultline.Interception.SimContinuationHooks", "ContinueWith"),
        GenericTypeGenericInstanceCall("System.Threading.Tasks.Task`1", "ContinueWith", 1, 1, ["System.Func`2<System.Threading.Tasks.Task`1<!0>,!!0>"], "Faultline.Interception.SimContinuationHooks", "ContinueWith"),
        GenericTypeGenericInstanceCall("System.Threading.Tasks.Task`1", "ContinueWith", 1, 1, ["System.Func`2<System.Threading.Tasks.Task`1<!0>,!!0>", "System.Threading.CancellationToken"], "Faultline.Interception.SimContinuationHooks", "ContinueWith"),
        GenericTypeGenericInstanceCall("System.Threading.Tasks.Task`1", "ContinueWith", 1, 1, ["System.Func`2<System.Threading.Tasks.Task`1<!0>,!!0>", "System.Threading.Tasks.TaskContinuationOptions"], "Faultline.Interception.SimContinuationHooks", "ContinueWith"),
        GenericTypeGenericInstanceCall("System.Threading.Tasks.Task`1", "ContinueWith", 1, 1, ["System.Func`2<System.Threading.Tasks.Task`1<!0>,!!0>", "System.Threading.Tasks.TaskScheduler"], "Faultline.Interception.SimContinuationHooks", "ContinueWith"),
        GenericTypeGenericInstanceCall("System.Threading.Tasks.Task`1", "ContinueWith", 1, 1, ["System.Func`2<System.Threading.Tasks.Task`1<!0>,!!0>", "System.Threading.CancellationToken", "System.Threading.Tasks.TaskContinuationOptions", "System.Threading.Tasks.TaskScheduler"], "Faultline.Interception.SimContinuationHooks", "ContinueWith"),
        GenericCall("System.Threading.Tasks.Parallel", "ForEachAsync", 1, ["System.Collections.Generic.IEnumerable`1<!!0>", "System.Func`3<!!0,System.Threading.CancellationToken,System.Threading.Tasks.ValueTask>"], "Faultline.Interception.SimSchedulerHooks", "ForEachAsync"),
        GenericCall("System.Threading.Tasks.Parallel", "ForEachAsync", 1, ["System.Collections.Generic.IEnumerable`1<!!0>", "System.Threading.CancellationToken", "System.Func`3<!!0,System.Threading.CancellationToken,System.Threading.Tasks.ValueTask>"], "Faultline.Interception.SimSchedulerHooks", "ForEachAsync"),
        GenericCall("System.Threading.Tasks.Parallel", "ForEachAsync", 1, ["System.Collections.Generic.IEnumerable`1<!!0>", "System.Threading.Tasks.ParallelOptions", "System.Func`3<!!0,System.Threading.CancellationToken,System.Threading.Tasks.ValueTask>"], "Faultline.Interception.SimSchedulerHooks", "ForEachAsync"),
        GenericCall("System.Threading.Tasks.Parallel", "ForEachAsync", 1, ["System.Collections.Generic.IAsyncEnumerable`1<!!0>", "System.Func`3<!!0,System.Threading.CancellationToken,System.Threading.Tasks.ValueTask>"], "Faultline.Interception.SimSchedulerHooks", "ForEachAsync"),
        GenericCall("System.Threading.Tasks.Parallel", "ForEachAsync", 1, ["System.Collections.Generic.IAsyncEnumerable`1<!!0>", "System.Threading.CancellationToken", "System.Func`3<!!0,System.Threading.CancellationToken,System.Threading.Tasks.ValueTask>"], "Faultline.Interception.SimSchedulerHooks", "ForEachAsync"),
        GenericCall("System.Threading.Tasks.Parallel", "ForEachAsync", 1, ["System.Collections.Generic.IAsyncEnumerable`1<!!0>", "System.Threading.Tasks.ParallelOptions", "System.Func`3<!!0,System.Threading.CancellationToken,System.Threading.Tasks.ValueTask>"], "Faultline.Interception.SimSchedulerHooks", "ForEachAsync"),
        InstanceCall("System.Threading.Tasks.Task", "ConfigureAwait", ["System.Boolean"], "Faultline.Interception.SimSchedulerHooks", "ConfigureAwait"),
        InstanceCall("System.Threading.Tasks.Task", "ConfigureAwait", ["System.Threading.Tasks.ConfigureAwaitOptions"], "Faultline.Interception.SimSchedulerHooks", "ConfigureAwait"),
        GenericTypeInstanceCall("System.Threading.Tasks.Task`1", "ConfigureAwait", 1, ["System.Boolean"], "Faultline.Interception.SimSchedulerHooks", "ConfigureAwait"),
        GenericTypeInstanceCall("System.Threading.Tasks.Task`1", "ConfigureAwait", 1, ["System.Threading.Tasks.ConfigureAwaitOptions"], "Faultline.Interception.SimSchedulerHooks", "ConfigureAwait"),
        ValueTypeInstanceCall("System.Threading.Tasks.ValueTask", "ConfigureAwait", ["System.Boolean"], "Faultline.Interception.SimSchedulerHooks", "ConfigureAwait"),
        GenericTypeInstanceCall("System.Threading.Tasks.ValueTask`1", "ConfigureAwait", 1, ["System.Boolean"], "Faultline.Interception.SimSchedulerHooks", "ConfigureAwait", isValueTypeReceiver: true),
        GenericCall("System.Threading.Tasks.TaskAsyncEnumerableExtensions", "ConfigureAwait", 1, ["System.Collections.Generic.IAsyncEnumerable`1<!!0>", "System.Boolean"], "Faultline.Interception.SimSchedulerHooks", "ConfigureAwait"),
        Call("System.Threading.Tasks.TaskAsyncEnumerableExtensions", "ConfigureAwait", ["System.IAsyncDisposable", "System.Boolean"], "Faultline.Interception.SimSchedulerHooks", "ConfigureAwait"),
        Ctor("System.Threading.Tasks.TaskCompletionSource", ["System.Threading.Tasks.TaskCreationOptions"], "Faultline.Interception.SimSchedulerHooks", "CreateTaskCompletionSource"),
        Ctor("System.Threading.Tasks.TaskCompletionSource", ["System.Object", "System.Threading.Tasks.TaskCreationOptions"], "Faultline.Interception.SimSchedulerHooks", "CreateTaskCompletionSource"),
        GenericTypeCtor("System.Threading.Tasks.TaskCompletionSource`1", 1, ["System.Threading.Tasks.TaskCreationOptions"], "Faultline.Interception.SimSchedulerHooks", "CreateTaskCompletionSource"),
        GenericTypeCtor("System.Threading.Tasks.TaskCompletionSource`1", 1, ["System.Object", "System.Threading.Tasks.TaskCreationOptions"], "Faultline.Interception.SimSchedulerHooks", "CreateTaskCompletionSource"),
        GenericTypeInstanceCall("System.Threading.Channels.ChannelReader`1", "ReadAllAsync", 1, ["System.Threading.CancellationToken"], "Faultline.Interception.SimChannelHooks", "ReadAllAsync"),
        Call("System.Threading.Tasks.Task", "WhenEach", ["System.Collections.Generic.IEnumerable`1<System.Threading.Tasks.Task>"], "Faultline.Interception.SimChannelHooks", "WhenEach"),
        Call("System.Threading.Tasks.Task", "WhenEach", ["System.Threading.Tasks.Task[]"], "Faultline.Interception.SimChannelHooks", "WhenEach"),
        Call("System.Threading.Tasks.Task", "WhenEach", ["System.ReadOnlySpan`1<System.Threading.Tasks.Task>"], "Faultline.Interception.SimChannelHooks", "WhenEach"),
        GenericCall("System.Threading.Tasks.Task", "WhenEach", 1, ["System.Collections.Generic.IEnumerable`1<System.Threading.Tasks.Task`1<!!0>>"], "Faultline.Interception.SimChannelHooks", "WhenEach"),
        GenericCall("System.Threading.Tasks.Task", "WhenEach", 1, ["System.Threading.Tasks.Task`1<!!0>[]"], "Faultline.Interception.SimChannelHooks", "WhenEach"),
        GenericCall("System.Threading.Tasks.Task", "WhenEach", 1, ["System.ReadOnlySpan`1<System.Threading.Tasks.Task`1<!!0>>"], "Faultline.Interception.SimChannelHooks", "WhenEach"),

        // Cancellation timers & System.Threading.Timer
        Ctor("System.Threading.CancellationTokenSource", ["System.Int32"], "Faultline.Interception.SimTimeHooks", "CreateCancellationTokenSource"),
        Ctor("System.Threading.CancellationTokenSource", ["System.TimeSpan"], "Faultline.Interception.SimTimeHooks", "CreateCancellationTokenSource"),
        Ctor("System.Threading.CancellationTokenSource", ["System.TimeSpan", "System.TimeProvider"], "Faultline.Interception.SimTimeHooks", "CreateCancellationTokenSource"),
        InstanceCall("System.Threading.CancellationTokenSource", "CancelAfter", ["System.Int32"], "Faultline.Interception.SimTimeHooks", "CancelAfter"),
        InstanceCall("System.Threading.CancellationTokenSource", "CancelAfter", ["System.TimeSpan"], "Faultline.Interception.SimTimeHooks", "CancelAfter"),
        InstanceCall("System.Threading.CancellationTokenSource", "CancelAsync", [], "Faultline.Interception.SimTimeHooks", "CancelAsync"),
        Ctor("System.Threading.Timer", ["System.Threading.TimerCallback"], "Faultline.Interception.SimTimerHooks", "CreateTimer"),
        Ctor("System.Threading.Timer", ["System.Threading.TimerCallback", "System.Object", "System.Int32", "System.Int32"], "Faultline.Interception.SimTimerHooks", "CreateTimer"),
        Ctor("System.Threading.Timer", ["System.Threading.TimerCallback", "System.Object", "System.Int64", "System.Int64"], "Faultline.Interception.SimTimerHooks", "CreateTimer"),
        Ctor("System.Threading.Timer", ["System.Threading.TimerCallback", "System.Object", "System.UInt32", "System.UInt32"], "Faultline.Interception.SimTimerHooks", "CreateTimer"),
        Ctor("System.Threading.Timer", ["System.Threading.TimerCallback", "System.Object", "System.TimeSpan", "System.TimeSpan"], "Faultline.Interception.SimTimerHooks", "CreateTimer"),
        InstanceCall("System.Threading.Timer", "Change", ["System.Int32", "System.Int32"], "Faultline.Interception.SimTimerHooks", "Change"),
        InstanceCall("System.Threading.Timer", "Change", ["System.Int64", "System.Int64"], "Faultline.Interception.SimTimerHooks", "Change"),
        InstanceCall("System.Threading.Timer", "Change", ["System.UInt32", "System.UInt32"], "Faultline.Interception.SimTimerHooks", "Change"),
        InstanceCall("System.Threading.Timer", "Change", ["System.TimeSpan", "System.TimeSpan"], "Faultline.Interception.SimTimerHooks", "Change"),
        InstanceCall("System.Threading.Timer", "Dispose", [], "Faultline.Interception.SimTimerHooks", "Dispose"),
        InstanceCall("System.Threading.Timer", "DisposeAsync", [], "Faultline.Interception.SimTimerHooks", "DisposeAsync"),

        // Networking / HTTP / DNS / TCP / Socket
        Ctor("System.Net.Http.SocketsHttpHandler", [], "Faultline.Interception.SimNetworkHooks", "CreateSocketsHttpHandler"),
        Ctor("System.Net.Http.HttpClientHandler", [], "Faultline.Interception.SimNetworkHooks", "CreateHttpClientHandler"),
        Ctor("System.Net.Http.HttpClient", [], "Faultline.Interception.SimNetworkHooks", "CreateHttpClient"),
        Ctor("System.Net.Http.HttpClient", ["System.Net.Http.HttpMessageHandler"], "Faultline.Interception.SimNetworkHooks", "CreateHttpClient"),
        Ctor("System.Net.Http.HttpClient", ["System.Net.Http.HttpMessageHandler", "System.Boolean"], "Faultline.Interception.SimNetworkHooks", "CreateHttpClient"),
        Call("System.Net.Dns", "GetHostAddressesAsync", ["System.String"], "Faultline.Interception.SimNetworkHooks", "GetHostAddressesAsync"),
        Call("System.Net.Dns", "GetHostAddressesAsync", ["System.String", "System.Threading.CancellationToken"], "Faultline.Interception.SimNetworkHooks", "GetHostAddressesAsync"),
        Call("System.Net.Dns", "GetHostAddressesAsync", ["System.String", "System.Net.Sockets.AddressFamily", "System.Threading.CancellationToken"], "Faultline.Interception.SimNetworkHooks", "GetHostAddressesAsync"),
        Call("System.Net.Dns", "GetHostEntryAsync", ["System.String"], "Faultline.Interception.SimNetworkHooks", "GetHostEntryAsync"),
        Call("System.Net.Dns", "GetHostEntryAsync", ["System.String", "System.Threading.CancellationToken"], "Faultline.Interception.SimNetworkHooks", "GetHostEntryAsync"),
        Call("System.Net.Dns", "GetHostEntryAsync", ["System.String", "System.Net.Sockets.AddressFamily", "System.Threading.CancellationToken"], "Faultline.Interception.SimNetworkHooks", "GetHostEntryAsync"),
        Ctor("System.Net.Sockets.TcpClient", [], "Faultline.Interception.SimTcpHooks", "CreateTcpClient"),
        Ctor("System.Net.Sockets.TcpClient", ["System.Net.Sockets.AddressFamily"], "Faultline.Interception.SimTcpHooks", "CreateTcpClient"),
        InstanceCall("System.Net.Sockets.TcpClient", "ConnectAsync", ["System.String", "System.Int32"], "Faultline.Interception.SimTcpHooks", "ConnectAsync"),
        InstanceCall("System.Net.Sockets.TcpClient", "ConnectAsync", ["System.String", "System.Int32", "System.Threading.CancellationToken"], "Faultline.Interception.SimTcpHooks", "ConnectAsync"),
        InstanceCall("System.Net.Sockets.TcpClient", "ConnectAsync", ["System.Net.IPAddress", "System.Int32"], "Faultline.Interception.SimTcpHooks", "ConnectAsync"),
        InstanceCall("System.Net.Sockets.TcpClient", "ConnectAsync", ["System.Net.IPAddress", "System.Int32", "System.Threading.CancellationToken"], "Faultline.Interception.SimTcpHooks", "ConnectAsync"),
        InstanceCall("System.Net.Sockets.TcpClient", "ConnectAsync", ["System.Net.IPEndPoint", "System.Threading.CancellationToken"], "Faultline.Interception.SimTcpHooks", "ConnectAsync"),
        InstanceCall("System.Net.Sockets.TcpClient", "GetStream", [], "Faultline.Interception.SimTcpHooks", "GetStream"),
        InstanceCall("System.Net.Sockets.TcpClient", "get_Connected", [], "Faultline.Interception.SimTcpHooks", "GetConnected"),
        InstanceCall("System.Net.Sockets.TcpClient", "Close", [], "Faultline.Interception.SimTcpHooks", "CloseClient"),
        InstanceCall("System.Net.Sockets.TcpClient", "Dispose", [], "Faultline.Interception.SimTcpHooks", "DisposeClient"),
        Ctor("System.Net.Sockets.TcpListener", ["System.Net.IPAddress", "System.Int32"], "Faultline.Interception.SimTcpHooks", "CreateTcpListener"),
        Ctor("System.Net.Sockets.TcpListener", ["System.Net.IPEndPoint"], "Faultline.Interception.SimTcpHooks", "CreateTcpListener"),
        InstanceCall("System.Net.Sockets.TcpListener", "Start", [], "Faultline.Interception.SimTcpHooks", "StartListener"),
        InstanceCall("System.Net.Sockets.TcpListener", "Start", ["System.Int32"], "Faultline.Interception.SimTcpHooks", "StartListener"),
        InstanceCall("System.Net.Sockets.TcpListener", "Stop", [], "Faultline.Interception.SimTcpHooks", "StopListener"),
        InstanceCall("System.Net.Sockets.TcpListener", "Dispose", [], "Faultline.Interception.SimTcpHooks", "DisposeListener"),
        InstanceCall("System.Net.Sockets.TcpListener", "AcceptTcpClientAsync", [], "Faultline.Interception.SimTcpHooks", "AcceptTcpClientAsync"),
        InstanceCall("System.Net.Sockets.TcpListener", "AcceptTcpClientAsync", ["System.Threading.CancellationToken"], "Faultline.Interception.SimTcpHooks", "AcceptTcpClientAsync"),
        InstanceCall("System.Net.Sockets.TcpListener", "get_LocalEndpoint", [], "Faultline.Interception.SimTcpHooks", "GetLocalEndpoint"),
        Ctor("System.Net.Sockets.Socket", ["System.Net.Sockets.AddressFamily", "System.Net.Sockets.SocketType", "System.Net.Sockets.ProtocolType"], "Faultline.Interception.SimSocketHooks", "CreateSocket"),
        Ctor("System.Net.Sockets.Socket", ["System.Net.Sockets.SocketType", "System.Net.Sockets.ProtocolType"], "Faultline.Interception.SimSocketHooks", "CreateSocket"),
        InstanceCall("System.Net.Sockets.Socket", "Bind", ["System.Net.EndPoint"], "Faultline.Interception.SimSocketHooks", "Bind"),
        InstanceCall("System.Net.Sockets.Socket", "Listen", [], "Faultline.Interception.SimSocketHooks", "Listen"),
        InstanceCall("System.Net.Sockets.Socket", "Listen", ["System.Int32"], "Faultline.Interception.SimSocketHooks", "Listen"),
        InstanceCall("System.Net.Sockets.Socket", "AcceptAsync", [], "Faultline.Interception.SimSocketHooks", "AcceptAsync"),
        InstanceCall("System.Net.Sockets.Socket", "AcceptAsync", ["System.Threading.CancellationToken"], "Faultline.Interception.SimSocketHooks", "AcceptAsync"),
        InstanceCall("System.Net.Sockets.Socket", "ConnectAsync", ["System.Net.EndPoint"], "Faultline.Interception.SimSocketHooks", "ConnectAsync"),
        InstanceCall("System.Net.Sockets.Socket", "ConnectAsync", ["System.Net.EndPoint", "System.Threading.CancellationToken"], "Faultline.Interception.SimSocketHooks", "ConnectAsync"),
        InstanceCall("System.Net.Sockets.Socket", "ConnectAsync", ["System.String", "System.Int32"], "Faultline.Interception.SimSocketHooks", "ConnectAsync"),
        InstanceCall("System.Net.Sockets.Socket", "ConnectAsync", ["System.String", "System.Int32", "System.Threading.CancellationToken"], "Faultline.Interception.SimSocketHooks", "ConnectAsync"),
        InstanceCall("System.Net.Sockets.Socket", "ConnectAsync", ["System.Net.IPAddress", "System.Int32"], "Faultline.Interception.SimSocketHooks", "ConnectAsync"),
        InstanceCall("System.Net.Sockets.Socket", "ConnectAsync", ["System.Net.IPAddress", "System.Int32", "System.Threading.CancellationToken"], "Faultline.Interception.SimSocketHooks", "ConnectAsync"),
        InstanceCall("System.Net.Sockets.Socket", "SendAsync", ["System.ReadOnlyMemory`1<System.Byte>", "System.Net.Sockets.SocketFlags", "System.Threading.CancellationToken"], "Faultline.Interception.SimSocketHooks", "SendAsync"),
        InstanceCall("System.Net.Sockets.Socket", "SendAsync", ["System.ReadOnlyMemory`1<System.Byte>", "System.Threading.CancellationToken"], "Faultline.Interception.SimSocketHooks", "SendAsync"),
        InstanceCall("System.Net.Sockets.Socket", "SendAsync", ["System.ArraySegment`1<System.Byte>", "System.Net.Sockets.SocketFlags"], "Faultline.Interception.SimSocketHooks", "SendAsync"),
        InstanceCall("System.Net.Sockets.Socket", "ReceiveAsync", ["System.Memory`1<System.Byte>", "System.Net.Sockets.SocketFlags", "System.Threading.CancellationToken"], "Faultline.Interception.SimSocketHooks", "ReceiveAsync"),
        InstanceCall("System.Net.Sockets.Socket", "ReceiveAsync", ["System.Memory`1<System.Byte>", "System.Threading.CancellationToken"], "Faultline.Interception.SimSocketHooks", "ReceiveAsync"),
        InstanceCall("System.Net.Sockets.Socket", "ReceiveAsync", ["System.ArraySegment`1<System.Byte>", "System.Net.Sockets.SocketFlags"], "Faultline.Interception.SimSocketHooks", "ReceiveAsync"),
        InstanceCall("System.Net.Sockets.Socket", "Shutdown", ["System.Net.Sockets.SocketShutdown"], "Faultline.Interception.SimSocketHooks", "Shutdown"),
        InstanceCall("System.Net.Sockets.Socket", "Close", [], "Faultline.Interception.SimSocketHooks", "Close"),
        InstanceCall("System.Net.Sockets.Socket", "Dispose", [], "Faultline.Interception.SimSocketHooks", "Dispose"),

        // UdpClient & Multicast (System.Net.Sockets.UdpClient)
        Ctor("System.Net.Sockets.UdpClient", [], "Faultline.Interception.SimUdpHooks", "CreateUdpClient"),
        Ctor("System.Net.Sockets.UdpClient", ["System.Net.Sockets.AddressFamily"], "Faultline.Interception.SimUdpHooks", "CreateUdpClient"),
        Ctor("System.Net.Sockets.UdpClient", ["System.Int32"], "Faultline.Interception.SimUdpHooks", "CreateUdpClient"),
        Ctor("System.Net.Sockets.UdpClient", ["System.Int32", "System.Net.Sockets.AddressFamily"], "Faultline.Interception.SimUdpHooks", "CreateUdpClient"),
        Ctor("System.Net.Sockets.UdpClient", ["System.Net.IPEndPoint"], "Faultline.Interception.SimUdpHooks", "CreateUdpClient"),
        Ctor("System.Net.Sockets.UdpClient", ["System.String", "System.Int32"], "Faultline.Interception.SimUdpHooks", "CreateUdpClient"),
        InstanceCall("System.Net.Sockets.UdpClient", "Connect", ["System.String", "System.Int32"], "Faultline.Interception.SimUdpHooks", "Connect"),
        InstanceCall("System.Net.Sockets.UdpClient", "Connect", ["System.Net.IPAddress", "System.Int32"], "Faultline.Interception.SimUdpHooks", "Connect"),
        InstanceCall("System.Net.Sockets.UdpClient", "Connect", ["System.Net.IPEndPoint"], "Faultline.Interception.SimUdpHooks", "Connect"),
        InstanceCall("System.Net.Sockets.UdpClient", "SendAsync", ["System.Byte[]", "System.Int32"], "Faultline.Interception.SimUdpHooks", "SendAsync"),
        InstanceCall("System.Net.Sockets.UdpClient", "SendAsync", ["System.Byte[]", "System.Int32", "System.String", "System.Int32"], "Faultline.Interception.SimUdpHooks", "SendAsync"),
        InstanceCall("System.Net.Sockets.UdpClient", "SendAsync", ["System.Byte[]", "System.Int32", "System.Net.IPEndPoint"], "Faultline.Interception.SimUdpHooks", "SendAsync"),
        InstanceCall("System.Net.Sockets.UdpClient", "SendAsync", ["System.ReadOnlyMemory`1<System.Byte>", "System.Threading.CancellationToken"], "Faultline.Interception.SimUdpHooks", "SendAsync"),
        InstanceCall("System.Net.Sockets.UdpClient", "SendAsync", ["System.ReadOnlyMemory`1<System.Byte>", "System.String", "System.Int32", "System.Threading.CancellationToken"], "Faultline.Interception.SimUdpHooks", "SendAsync"),
        InstanceCall("System.Net.Sockets.UdpClient", "SendAsync", ["System.ReadOnlyMemory`1<System.Byte>", "System.Net.IPEndPoint", "System.Threading.CancellationToken"], "Faultline.Interception.SimUdpHooks", "SendAsync"),
        InstanceCall("System.Net.Sockets.UdpClient", "ReceiveAsync", [], "Faultline.Interception.SimUdpHooks", "ReceiveAsync"),
        InstanceCall("System.Net.Sockets.UdpClient", "ReceiveAsync", ["System.Threading.CancellationToken"], "Faultline.Interception.SimUdpHooks", "ReceiveAsync"),
        InstanceCall("System.Net.Sockets.UdpClient", "JoinMulticastGroup", ["System.Net.IPAddress"], "Faultline.Interception.SimUdpHooks", "JoinMulticastGroup"),
        InstanceCall("System.Net.Sockets.UdpClient", "JoinMulticastGroup", ["System.Net.IPAddress", "System.Int32"], "Faultline.Interception.SimUdpHooks", "JoinMulticastGroup"),
        InstanceCall("System.Net.Sockets.UdpClient", "DropMulticastGroup", ["System.Net.IPAddress"], "Faultline.Interception.SimUdpHooks", "DropMulticastGroup"),
        InstanceCall("System.Net.Sockets.UdpClient", "get_MulticastLoopback", [], "Faultline.Interception.SimUdpHooks", "GetMulticastLoopback"),
        InstanceCall("System.Net.Sockets.UdpClient", "set_MulticastLoopback", ["System.Boolean"], "Faultline.Interception.SimUdpHooks", "SetMulticastLoopback"),
        InstanceCall("System.Net.Sockets.UdpClient", "Close", [], "Faultline.Interception.SimUdpHooks", "Close"),
        InstanceCall("System.Net.Sockets.UdpClient", "Dispose", [], "Faultline.Interception.SimUdpHooks", "Dispose"),

        // Filesystem (System.IO.File & System.IO.FileStream)
        Call("System.IO.File", "ReadAllBytesAsync", ["System.String", "System.Threading.CancellationToken"], "Faultline.Interception.SimFileHooks", "ReadAllBytesAsync"),
        Call("System.IO.File", "WriteAllBytesAsync", ["System.String", "System.Byte[]", "System.Threading.CancellationToken"], "Faultline.Interception.SimFileHooks", "WriteAllBytesAsync"),
        Call("System.IO.File", "WriteAllBytesAsync", ["System.String", "System.ReadOnlyMemory`1<System.Byte>", "System.Threading.CancellationToken"], "Faultline.Interception.SimFileHooks", "WriteAllBytesAsync"),
        Call("System.IO.File", "ReadAllTextAsync", ["System.String", "System.Threading.CancellationToken"], "Faultline.Interception.SimFileHooks", "ReadAllTextAsync"),
        Call("System.IO.File", "ReadAllTextAsync", ["System.String", "System.Text.Encoding", "System.Threading.CancellationToken"], "Faultline.Interception.SimFileHooks", "ReadAllTextAsync"),
        Call("System.IO.File", "WriteAllTextAsync", ["System.String", "System.String", "System.Threading.CancellationToken"], "Faultline.Interception.SimFileHooks", "WriteAllTextAsync"),
        Call("System.IO.File", "WriteAllTextAsync", ["System.String", "System.String", "System.Text.Encoding", "System.Threading.CancellationToken"], "Faultline.Interception.SimFileHooks", "WriteAllTextAsync"),
        Call("System.IO.File", "ReadAllLinesAsync", ["System.String", "System.Threading.CancellationToken"], "Faultline.Interception.SimFileHooks", "ReadAllLinesAsync"),
        Call("System.IO.File", "ReadAllLinesAsync", ["System.String", "System.Text.Encoding", "System.Threading.CancellationToken"], "Faultline.Interception.SimFileHooks", "ReadAllLinesAsync"),
        Call("System.IO.File", "WriteAllLinesAsync", ["System.String", "System.Collections.Generic.IEnumerable`1<System.String>", "System.Threading.CancellationToken"], "Faultline.Interception.SimFileHooks", "WriteAllLinesAsync"),
        Call("System.IO.File", "WriteAllLinesAsync", ["System.String", "System.Collections.Generic.IEnumerable`1<System.String>", "System.Text.Encoding", "System.Threading.CancellationToken"], "Faultline.Interception.SimFileHooks", "WriteAllLinesAsync"),
        Call("System.IO.File", "AppendAllTextAsync", ["System.String", "System.String", "System.Threading.CancellationToken"], "Faultline.Interception.SimFileHooks", "AppendAllTextAsync"),
        Call("System.IO.File", "AppendAllTextAsync", ["System.String", "System.String", "System.Text.Encoding", "System.Threading.CancellationToken"], "Faultline.Interception.SimFileHooks", "AppendAllTextAsync"),
        Call("System.IO.File", "AppendAllLinesAsync", ["System.String", "System.Collections.Generic.IEnumerable`1<System.String>", "System.Threading.CancellationToken"], "Faultline.Interception.SimFileHooks", "AppendAllLinesAsync"),
        Call("System.IO.File", "AppendAllLinesAsync", ["System.String", "System.Collections.Generic.IEnumerable`1<System.String>", "System.Text.Encoding", "System.Threading.CancellationToken"], "Faultline.Interception.SimFileHooks", "AppendAllLinesAsync"),
        Call("System.IO.File", "Exists", ["System.String"], "Faultline.Interception.SimFileHooks", "Exists"),
        Call("System.IO.File", "Delete", ["System.String"], "Faultline.Interception.SimFileHooks", "Delete"),
        Call("System.IO.File", "Open", ["System.String", "System.IO.FileMode"], "Faultline.Interception.SimFileHooks", "Open"),
        Call("System.IO.File", "Open", ["System.String", "System.IO.FileMode", "System.IO.FileAccess"], "Faultline.Interception.SimFileHooks", "Open"),
        Call("System.IO.File", "Open", ["System.String", "System.IO.FileMode", "System.IO.FileAccess", "System.IO.FileShare"], "Faultline.Interception.SimFileHooks", "Open"),
        Call("System.IO.File", "OpenRead", ["System.String"], "Faultline.Interception.SimFileHooks", "OpenRead"),
        Call("System.IO.File", "OpenWrite", ["System.String"], "Faultline.Interception.SimFileHooks", "OpenWrite"),
        Call("System.IO.File", "Create", ["System.String"], "Faultline.Interception.SimFileHooks", "Create"),
        Ctor("System.IO.FileStream", ["System.String", "System.IO.FileMode"], "Faultline.Interception.SimFileHooks", "CreateFileStream"),
        Ctor("System.IO.FileStream", ["System.String", "System.IO.FileMode", "System.IO.FileAccess"], "Faultline.Interception.SimFileHooks", "CreateFileStream"),
        Ctor("System.IO.FileStream", ["System.String", "System.IO.FileMode", "System.IO.FileAccess", "System.IO.FileShare"], "Faultline.Interception.SimFileHooks", "CreateFileStream"),
        Ctor("System.IO.FileStream", ["System.String", "System.IO.FileMode", "System.IO.FileAccess", "System.IO.FileShare", "System.Int32"], "Faultline.Interception.SimFileHooks", "CreateFileStream"),
        Ctor("System.IO.FileStream", ["System.String", "System.IO.FileMode", "System.IO.FileAccess", "System.IO.FileShare", "System.Int32", "System.Boolean"], "Faultline.Interception.SimFileHooks", "CreateFileStream"),
        Ctor("System.IO.FileStream", ["System.String", "System.IO.FileMode", "System.IO.FileAccess", "System.IO.FileShare", "System.Int32", "System.IO.FileOptions"], "Faultline.Interception.SimFileHooks", "CreateFileStream"),
        Ctor("System.IO.FileStream", ["System.String", "System.IO.FileStreamOptions"], "Faultline.Interception.SimFileHooks", "CreateFileStream"),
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

    private static RewriteRule VirtualInstanceCall(
        string sourceType,
        string sourceMethod,
        ImmutableArray<string> paramTypes,
        string targetType,
        string targetMethod)
        => new(sourceType, sourceMethod, paramTypes, GenericParameterCount: 0, IsConstructor: false, IsInstanceMethod: true, targetType, targetMethod, CallvirtOnly: true);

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

    private static RewriteRule ValueTypeInstanceCall(
        string sourceType,
        string sourceMethod,
        ImmutableArray<string> paramTypes,
        string targetType,
        string targetMethod)
        => new(sourceType, sourceMethod, paramTypes, GenericParameterCount: 0, IsConstructor: false, IsInstanceMethod: true, targetType, targetMethod, IsValueTypeReceiver: true);

    private static RewriteRule GenericTypeInstanceCall(
        string sourceType,
        string sourceMethod,
        int genericParamCount,
        ImmutableArray<string> paramTypes,
        string targetType,
        string targetMethod,
        bool isValueTypeReceiver = false)
        => new(sourceType, sourceMethod, paramTypes, genericParamCount, IsConstructor: false, IsInstanceMethod: true, targetType, targetMethod, IsGenericDeclaringType: true, IsValueTypeReceiver: isValueTypeReceiver, DeclaringGenericParameterCount: genericParamCount);

    private static RewriteRule GenericTypeGenericInstanceCall(
        string sourceType,
        string sourceMethod,
        int declaringGenericParamCount,
        int methodGenericParamCount,
        ImmutableArray<string> paramTypes,
        string targetType,
        string targetMethod)
        => new(sourceType, sourceMethod, paramTypes, declaringGenericParamCount + methodGenericParamCount, IsConstructor: false, IsInstanceMethod: true, targetType, targetMethod, IsGenericDeclaringType: true, DeclaringGenericParameterCount: declaringGenericParamCount);

    private static RewriteRule Ctor(
        string sourceType,
        ImmutableArray<string> paramTypes,
        string targetType,
        string targetMethod)
        => new(sourceType, ".ctor", paramTypes, GenericParameterCount: 0, IsConstructor: true, IsInstanceMethod: false, targetType, targetMethod);

    private static RewriteRule GenericTypeCtor(
        string sourceType,
        int declaringGenericParamCount,
        ImmutableArray<string> paramTypes,
        string targetType,
        string targetMethod)
        => new(sourceType, ".ctor", paramTypes, declaringGenericParamCount, IsConstructor: true, IsInstanceMethod: false, targetType, targetMethod, IsGenericDeclaringType: true, DeclaringGenericParameterCount: declaringGenericParamCount);
}
