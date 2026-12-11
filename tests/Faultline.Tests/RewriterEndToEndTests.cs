using System.Diagnostics;
using System.Reflection;
using System.Runtime.Loader;
using Faultline;
using Faultline.Interception;
using Faultline.Rewriter;
using Faultline.Testing;
using Faultline.TestSubject;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Faultline.Tests;

public sealed class RewriterEndToEndTests
{
    [Fact]
    public void TestSubjectAssembly_WasRewrittenByMsBuild_AndIsIdempotent()
    {
        var subjectAssembly = typeof(UnmodifiedWorker).Assembly;
        Assert.NotNull(subjectAssembly.GetCustomAttribute<FaultlineRewrittenAttribute>());

        var faultlinePath = typeof(SimWorld).Assembly.Location;
        var rewriter = new AssemblyRewriter();
        var secondPass = rewriter.RewriteFile(subjectAssembly.Location, faultlinePath);

        Assert.True(secondPass.Skipped);
        Assert.Equal(0, secondPass.RewrittenCallCount);
    }

    [Fact]
    public void UnmodifiedBclCode_FastForwardsVirtualTime_AndReplaysDeterministically()
    {
        static UnmodifiedWorker.Snapshot RunWithSeed(ulong seed)
        {
            var sw = Stopwatch.StartNew();
            var world = new SimWorld(new SimWorldOptions
            {
                Seed = seed,
                StartTime = new DateTimeOffset(2026, 5, 1, 0, 0, 0, TimeSpan.Zero),
            });

            var snapshot = world.Run(_ => UnmodifiedWorker.SleepAndSampleAsync(TimeSpan.FromMinutes(15)));

            sw.Stop();
            Assert.True(sw.Elapsed < TimeSpan.FromSeconds(1), $"Expected virtual time, took {sw.Elapsed}");
            Assert.Equal(new DateTime(2026, 5, 1, 0, 15, 0, DateTimeKind.Utc), snapshot.UtcNow);
            Assert.Equal(new DateTimeOffset(2026, 5, 1, 0, 15, 0, TimeSpan.Zero), snapshot.OffsetNow);
            Assert.Equal(TimeSpan.TicksPerDay + TimeSpan.FromMinutes(15).Ticks, snapshot.Timestamp);
            return snapshot;
        }

        var first = RunWithSeed(seed: 1337);
        var replay = RunWithSeed(seed: 1337);
        var different = RunWithSeed(seed: 1338);

        Assert.Equal(first, replay);
        Assert.NotEqual(first.IdV4, different.IdV4);
        Assert.NotEqual(first.SharedRandomValue, different.SharedRandomValue);
        Assert.NotEqual(first.NewRandomValue, different.NewRandomValue);
    }

    [Fact]
    public void UnmodifiedConcurrentCode_WithTaskRunAndRandom_ReplaysBitForBit()
    {
        static List<string> RunTrace(ulong seed)
        {
            var world = new SimWorld(seed);
            return world.Run(_ => UnmodifiedWorker.RunConcurrentWorkersAsync(workerCount: 4, stepsPerWorker: 5));
        }

        var baseline = RunTrace(seed: 987654321);
        Assert.Equal(20, baseline.Count);

        for (var i = 0; i < 10; i++)
        {
            Assert.Equal(baseline, RunTrace(seed: 987654321));
        }
    }

    [Fact]
    public void UnmodifiedTaskRun_ExploresDifferentInterleavingsAcrossSeeds()
    {
        var observed = new HashSet<string>();

        for (ulong seed = 1; seed <= 25; seed++)
        {
            var world = new SimWorld(seed);
            var order = world.Run(_ => UnmodifiedWorker.RaceTwoBackgroundTasksAsync());
            observed.Add(string.Join(",", order));
        }

        Assert.True(observed.Count > 1, "Expected rewritten Task.Run + Task.Delay(0) to explore multiple interleavings across seeds.");
    }

    [Fact]
    public void UnmodifiedCode_InsideMultiHostCluster_SeesPerHostClockOffset()
    {
        var world = new SimWorld(new SimWorldOptions
        {
            Seed = 55,
            StartTime = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero),
        });

        UnmodifiedWorker.Snapshot? snapA = null;
        UnmodifiedWorker.Snapshot? snapB = null;

        world.Run(async sim =>
        {
            sim.AddHost("alpha", async _ =>
            {
                snapA = await UnmodifiedWorker.SleepAndSampleAsync(TimeSpan.FromSeconds(10));
            }, clockOffset: TimeSpan.FromSeconds(4));

            sim.AddHost("beta", async _ =>
            {
                snapB = await UnmodifiedWorker.SleepAndSampleAsync(TimeSpan.FromSeconds(10));
            }, clockOffset: TimeSpan.FromSeconds(-2));

            await sim.DelayAsync(TimeSpan.FromSeconds(20));
        });

        Assert.NotNull(snapA);
        Assert.NotNull(snapB);
        Assert.Equal(new DateTime(2026, 1, 1, 0, 0, 14, DateTimeKind.Utc), snapA!.UtcNow);
        Assert.Equal(new DateTime(2026, 1, 1, 0, 0, 8, DateTimeKind.Utc), snapB!.UtcNow);
    }

    [Fact]
    public async Task RewrittenAssembly_StillWorksNormallyOutsideSimulation()
    {
        Assert.False(SimContext.IsSimulating);

        var snapshot = await UnmodifiedWorker.SleepAndSampleAsync(TimeSpan.FromMilliseconds(1));

        Assert.True((DateTime.UtcNow - snapshot.UtcNow).Duration() < TimeSpan.FromSeconds(5));
        Assert.NotEqual(Guid.Empty, snapshot.IdV4);
        Assert.NotEqual(Guid.Empty, snapshot.IdV7);
    }

    [Fact]
    public void UnmodifiedPeriodicTimer_AndCtsConstructor_RunInVirtualTime()
    {
        var sw = Stopwatch.StartNew();
        var world = new SimWorld(new SimWorldOptions
        {
            Seed = 314,
            StartTime = new DateTimeOffset(2026, 7, 1, 0, 0, 0, TimeSpan.Zero),
        });

        List<DateTime>? ticks = null;
        var cancelled = false;

        world.Run(async _ =>
        {
            ticks = await UnmodifiedNetworkClient.TickPeriodicTimerAsync(TimeSpan.FromSeconds(10), tickCount: 3);
            cancelled = await UnmodifiedNetworkClient.WaitUntilCtorCancelledAsync(TimeSpan.FromMinutes(2));
        });

        sw.Stop();
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(1), $"Expected instant virtual time, took {sw.Elapsed}");
        Assert.True(cancelled);
        Assert.NotNull(ticks);
        Assert.Equal(
            [
                new DateTime(2026, 7, 1, 0, 0, 10, DateTimeKind.Utc),
                new DateTime(2026, 7, 1, 0, 0, 20, DateTimeKind.Utc),
                new DateTime(2026, 7, 1, 0, 0, 30, DateTimeKind.Utc),
            ],
            ticks);
        Assert.Equal(TimeSpan.FromSeconds(150), world.Elapsed);
    }

    [Fact]
    public void UnmodifiedRandomNumberGenerator_AndDateTimeToday_AreDeterministic()
    {
        static (string FilledHex, string GenHex, DateTime Today, int TickCount) Sample(ulong seed)
        {
            var world = new SimWorld(new SimWorldOptions
            {
                Seed = seed,
                StartTime = new DateTimeOffset(2026, 8, 15, 14, 30, 0, TimeSpan.Zero),
            });

            return world.Run(async sim =>
            {
                await sim.DelayAsync(TimeSpan.FromMilliseconds(250));
                var (filled, gen, today, ticks) = UnmodifiedNetworkClient.SampleCryptoAndClock();
                return (Convert.ToHexString(filled), Convert.ToHexString(gen), today, ticks);
            });
        }

        var first = Sample(777);
        var replay = Sample(777);
        var other = Sample(778);

        Assert.Equal(first, replay);
        Assert.Equal(new DateTime(2026, 8, 15, 0, 0, 0, DateTimeKind.Utc), first.Today);
        Assert.Equal(250, first.TickCount);
        Assert.NotEqual(first.FilledHex, other.FilledHex);
        Assert.NotEqual(first.GenHex, other.GenHex);
    }

    [Fact]
    public void AssemblyRewriter_RewriteDirectory_InstrumentsFreshAssemblyAndSkipsSecondPass()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"faultline-rewriter-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            const string source = """
                using System;
                using System.Threading;
                using System.Threading.Tasks;
                public static class SampleTarget
                {
                    public static async Task<Guid> RunAsync()
                    {
                        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                        cts.CancelAfter(1000);
                        await Task.Delay(10, cts.Token);
                        _ = new Random().Next();
                        _ = Random.Shared.Next();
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
                "SampleTarget",
                [CSharpSyntaxTree.ParseText(source)],
                tpa,
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

            var targetDll = Path.Combine(tempDir, "SampleTarget.dll");
            var emitResult = compilation.Emit(targetDll);
            Assert.True(emitResult.Success);

            var faultlinePath = typeof(SimWorld).Assembly.Location;
            var rewriter = new AssemblyRewriter();

            var firstPass = rewriter.RewriteDirectory(tempDir, faultlinePath);
            Assert.Single(firstPass);
            Assert.False(firstPass[0].Skipped);
            Assert.True(firstPass[0].RewrittenCallCount >= 6);

            var secondPass = rewriter.RewriteDirectory(tempDir, faultlinePath, includeAssemblies: ["SampleTarget"]);
            Assert.Single(secondPass);
            Assert.True(secondPass[0].Skipped);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void SeededRandomHook_PreservesBclOutsideSim_AndResetsCleanlyAcrossSimRunsWhenCached()
    {
        // Outside simulation: exact parity with new Random(seed).
        var expected = new Random(12345);
        var hooked = Faultline.Interception.SimRandomHooks.CreateRandom(12345);

        Assert.Equal(expected.Next(), hooked.Next());
        Assert.Equal(expected.Next(100), hooked.Next(100));
        Assert.Equal(expected.Next(10, 50), hooked.Next(10, 50));
        Assert.Equal(expected.NextInt64(), hooked.NextInt64());
        Assert.Equal(expected.NextDouble(), hooked.NextDouble());
        Assert.Equal(expected.NextSingle(), hooked.NextSingle());

        var expectedBytes = new byte[8];
        var hookedBytes = new byte[8];
        expected.NextBytes(expectedBytes);
        hooked.NextBytes(hookedBytes);
        Assert.Equal(expectedBytes, hookedBytes);

        // Inside simulation: reusing the SAME pre-created/cached Random instance across
        // repeated SimWorld runs resets deterministically to each world's seed!
        static (int A, int B, int C, long L, double D, float F, string Hex) SampleWithCached(Random cached, ulong seed)
        {
            return new SimWorld(seed).Run(_ =>
            {
                var buf = new byte[4];
                cached.NextBytes(buf);
                return Task.FromResult((
                    cached.Next(),
                    cached.Next(1000),
                    cached.Next(10, 20),
                    cached.NextInt64(),
                    cached.NextDouble(),
                    cached.NextSingle(),
                    Convert.ToHexString(buf)));
            });
        }

        var run1 = SampleWithCached(hooked, seed: 42);
        var run2 = SampleWithCached(hooked, seed: 42);
        var otherSeed = SampleWithCached(hooked, seed: 43);

        Assert.Equal(run1, run2);
        Assert.NotEqual(run1, otherSeed);
    }

    [Fact]
    public void RewriteSeededRandom_EliminatesThreadStaticSeededRandomLeakAcrossReplays()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"faultline-seeded-rng-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            const string source = """
                using System;
                using System.Diagnostics;
                public static class ThreadStaticVendorRandom
                {
                    [ThreadStatic]
                    private static Random? _random;

                    private static Random Current => _random ??= new Random((int)Stopwatch.GetTimestamp());

                    public static int NextJitterMs() => Current.Next(0, 5000);
                }
                """;

            var tpa = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
                .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
                .Where(p => Path.GetFileName(p).StartsWith("System.", StringComparison.OrdinalIgnoreCase))
                .Select(p => (MetadataReference)MetadataReference.CreateFromFile(p))
                .ToArray();

            var compilation = CSharpCompilation.Create(
                "ThreadStaticVendorRandomLib",
                [CSharpSyntaxTree.ParseText(source)],
                tpa,
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

            var defaultDll = Path.Combine(tempDir, "DefaultMode.dll");
            var seededDll = Path.Combine(tempDir, "SeededMode.dll");
            Assert.True(compilation.Emit(defaultDll).Success);
            File.Copy(defaultDll, seededDll);

            var faultlinePath = typeof(SimWorld).Assembly.Location;
            var rewriter = new AssemblyRewriter();

            // Default mode does NOT rewrite new Random(int) — only Stopwatch.GetTimestamp().
            var defaultResult = rewriter.RewriteFile(defaultDll, faultlinePath);
            Assert.Equal(1, defaultResult.RewrittenCallCount);

            // Opt-in --rewrite-seeded-random rewrites both Stopwatch.GetTimestamp() and new Random(int).
            using var cliOut = new StringWriter();
            using var cliErr = new StringWriter();
            var exitCode = RewriterCli.Run(
                ["--faultline", faultlinePath, "--file", seededDll, "--rewrite-seeded-random"],
                cliOut,
                cliErr);
            Assert.Equal(0, exitCode);
            Assert.Equal(string.Empty, cliErr.ToString());
            Assert.Contains("Rewrote 2 call(s)", cliOut.ToString(), StringComparison.Ordinal);

            // Load rewritten DLL and prove [ThreadStatic] Random is now 100% deterministic across replays!
            var alc = new System.Runtime.Loader.AssemblyLoadContext("SeededRandomTestAlc", isCollectible: true);
            try
            {
                var asm = alc.LoadFromAssemblyPath(seededDll);
                var method = asm.GetType("ThreadStaticVendorRandom")!.GetMethod("NextJitterMs")!;

                var replayVal = Faultline.Testing.SimRunner.AssertDeterministic(
                    seed: 99,
                    _ => Task.FromResult((int)method.Invoke(null, null)!),
                    runs: 5);

                var otherSeedVal = new SimWorld(100).Run(_ => Task.FromResult((int)method.Invoke(null, null)!));
                Assert.InRange(replayVal, 0, 4999);
                Assert.NotEqual(replayVal, otherSeedVal);
            }
            finally
            {
                alc.Unload();
            }
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task Rewritten_CustomHttpMessageHandler_DoesNotEscapeToThreadPool()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"faultline-httpclient-handler-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            const string source = """
                using System;
                using System.Net;
                using System.Net.Http;
                using System.Threading;
                using System.Threading.Tasks;

                public sealed class CustomAsyncHandler : HttpMessageHandler
                {
                    public int DisposedCount { get; private set; }

                    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
                    {
                        await Task.Delay(TimeSpan.FromMilliseconds(15), cancellationToken);
                        if (request.RequestUri!.AbsolutePath == "/fail")
                        {
                            throw new HttpRequestException("simulated boom");
                        }

                        return new HttpResponseMessage(HttpStatusCode.OK)
                        {
                            Content = new StringContent("ok:" + DateTime.UtcNow.Ticks),
                        };
                    }

                    protected override void Dispose(bool disposing)
                    {
                        if (disposing)
                        {
                            DisposedCount++;
                        }

                        base.Dispose(disposing);
                    }
                }

                public static class HttpClientHandlerCaller
                {
                    public static async Task<string> CallAsync(CustomAsyncHandler handler, bool disposeHandler, string path, CancellationToken ct)
                    {
                        using var client = disposeHandler
                            ? new HttpClient(handler)
                            : new HttpClient(handler, disposeHandler: false);
                        using var resp = await client.GetAsync("https://example.test" + path, ct);
                        return await resp.Content.ReadAsStringAsync(ct);
                    }
                }
                """;

            var tpa = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
                .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
                .Where(p => Path.GetFileName(p).StartsWith("System.", StringComparison.OrdinalIgnoreCase))
                .Select(p => (MetadataReference)MetadataReference.CreateFromFile(p))
                .ToArray();

            var compilation = CSharpCompilation.Create(
                "CustomHttpHandlerLib",
                [CSharpSyntaxTree.ParseText(source)],
                tpa,
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

            var dllPath = Path.Combine(tempDir, "CustomHttpHandlerLib.dll");
            Assert.True(compilation.Emit(dllPath).Success);

            var faultlinePath = typeof(SimWorld).Assembly.Location;
            var rewriter = new AssemblyRewriter();
            var result = rewriter.RewriteFile(dllPath, faultlinePath);
            Assert.True(result.RewrittenCallCount >= 4);

            var alc = new System.Runtime.Loader.AssemblyLoadContext("CustomHttpHandlerAlc", isCollectible: true);
            try
            {
                var asm = alc.LoadFromAssemblyPath(dllPath);
                var handlerType = asm.GetType("CustomAsyncHandler")!;
                var callMethod = asm.GetType("HttpClientHandlerCaller")!.GetMethod("CallAsync")!;

                // 1) Inside simulation: deterministic completion, no ThreadPool escape, honors disposeHandler=false and true.
                var body = Faultline.Testing.SimRunner.AssertDeterministic(
                    seed: 7,
                    runs: 3,
                    scenario: async _ =>
                    {
                        var handler = Activator.CreateInstance(handlerType)!;
                        var r1 = await (Task<string>)callMethod.Invoke(null, [handler, false, "/ok", CancellationToken.None])!;
                        Assert.Equal(0, (int)handlerType.GetProperty("DisposedCount")!.GetValue(handler)!);

                        using var cts = Faultline.Interception.SimTimeHooks.CreateCancellationTokenSource(TimeSpan.FromMilliseconds(5));
                        await Assert.ThrowsAnyAsync<OperationCanceledException>(
                            () => (Task<string>)callMethod.Invoke(null, [handler, false, "/slow", cts.Token])!);

                        await Assert.ThrowsAsync<HttpRequestException>(
                            () => (Task<string>)callMethod.Invoke(null, [handler, true, "/fail", CancellationToken.None])!);
                        Assert.Equal(1, (int)handlerType.GetProperty("DisposedCount")!.GetValue(handler)!);
                        return r1;
                    });

                Assert.StartsWith("ok:", body, StringComparison.Ordinal);

                // 2) Outside simulation: falls back directly to real HttpClient(handler, disposeHandler).
                var outsideHandler = Activator.CreateInstance(handlerType)!;
                var outsideResult = await (Task<string>)callMethod.Invoke(null, [outsideHandler, true, "/ok", CancellationToken.None])!;
                Assert.StartsWith("ok:", outsideResult, StringComparison.Ordinal);
                Assert.Equal(1, (int)handlerType.GetProperty("DisposedCount")!.GetValue(outsideHandler)!);
            }
            finally
            {
                alc.Unload();
            }
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void Rewriter_ExcludeTypes_SkipsRewritingAndPreemptionForMatchingTypes()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"faultline-exclude-types-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            const string source = """
                using System;
                using System.Threading;
                using System.Threading.Tasks;

                namespace Vendor.Monitoring
                {
                    public sealed class BackgroundMonitor
                    {
                        public static Task RunAsync() => Task.Run(() => { _ = DateTime.UtcNow; });
                    }
                }

                namespace Vendor.Core
                {
                    public sealed class Worker<T>
                    {
                        private int _count;
                        public DateTime Touch()
                        {
                            Interlocked.Increment(ref _count);
                            return DateTime.UtcNow;
                        }
                    }
                }
                """;

            var tpa = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
                .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
                .Where(p => Path.GetFileName(p).StartsWith("System.", StringComparison.OrdinalIgnoreCase))
                .Select(p => (MetadataReference)MetadataReference.CreateFromFile(p))
                .ToArray();

            var compilation = CSharpCompilation.Create(
                "ExcludeTypesLib",
                [CSharpSyntaxTree.ParseText(source)],
                tpa,
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

            var dllPath = Path.Combine(tempDir, "ExcludeTypesLib.dll");
            Assert.True(compilation.Emit(dllPath).Success);

            var faultlinePath = typeof(SimWorld).Assembly.Location;
            using var cliOut = new StringWriter();
            using var cliErr = new StringWriter();
            var exitCode = RewriterCli.Run(
                [
                    "--faultline", faultlinePath,
                    "--file", dllPath,
                    "--preempt",
                    "--exclude-types", "BackgroundMonitor",
                ],
                cliOut,
                cliErr);

            Assert.Equal(0, exitCode);
            Assert.Equal(string.Empty, cliErr.ToString());
            // Only Worker<T>.Touch() should be rewritten (1 DateTime.UtcNow + 2 Interlocked pre/post preemptions); BackgroundMonitor is skipped.
            Assert.Contains("Rewrote 1 call(s), injected 2 preemption point(s)", cliOut.ToString(), StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void Rewriter_RewritesSystemTimersTimerAndTcsSubclassAndPostInterlockedPreemption()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"faultline-redis-hooks-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            const string source = """
                using System;
                using System.Threading;
                using System.Threading.Tasks;
                using System.Timers;

                namespace RedisPatterns
                {
                    public sealed class DerivedTcs<T> : TaskCompletionSource<T>
                    {
                        public DerivedTcs(object? state)
                            : base(state, TaskCreationOptions.RunContinuationsAsynchronously)
                        {
                        }
                    }

                    public sealed class DerivedNonGenericTcs : TaskCompletionSource
                    {
                        public DerivedNonGenericTcs()
                            : base(TaskCreationOptions.RunContinuationsAsynchronously)
                        {
                        }
                    }

                    public sealed class TimerAndRaceSubject
                    {
                        private int _count;
                        public bool TimerRunning { get; private set; }

                        public async Task<int> RunTimerAsync()
                        {
                            var fired = 0;
                            using var timer = new System.Timers.Timer(100.0);
                            timer.AutoReset = true;
                            timer.Elapsed += (_, _) => fired++;
                            timer.Start();
                            await Task.Delay(350);
                            timer.Stop();
                            return fired;
                        }

                        public Task<int[]> CompleteDerivedTcsWithWhenAllAsync()
                        {
                            var a = new DerivedTcs<int>("a");
                            var b = new DerivedTcs<int>("b");
                            var c = new DerivedNonGenericTcs();
                            var whenAll = Task.WhenAll(a.Task, b.Task);
                            a.TrySetResult(10);
                            b.TrySetResult(20);
                            c.TrySetResult();
                            return whenAll;
                        }

                        public void StartOne()
                        {
                            if (Interlocked.Increment(ref _count) == 1)
                            {
                                TimerRunning = true;
                            }
                        }

                        public void StopOne()
                        {
                            if (Interlocked.Decrement(ref _count) == 0)
                            {
                                TimerRunning = false;
                            }
                        }

                        public int Count => Volatile.Read(ref _count);
                    }
                }
                """;

            var tpa = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
                .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
                .Where(p => Path.GetFileName(p).StartsWith("System.", StringComparison.OrdinalIgnoreCase))
                .Select(p => (MetadataReference)MetadataReference.CreateFromFile(p))
                .ToArray();

            var compilation = CSharpCompilation.Create(
                "RedisPatternsLib",
                [CSharpSyntaxTree.ParseText(source)],
                tpa,
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

            var dllPath = Path.Combine(tempDir, "RedisPatternsLib.dll");
            Assert.True(compilation.Emit(dllPath).Success);

            var rewriter = new AssemblyRewriter();
            var rewriteResult = rewriter.RewriteFile(
                dllPath,
                typeof(SimWorld).Assembly.Location,
                new RewriteOptions { InjectPreemptionPoints = true });

            Assert.False(rewriteResult.Skipped);
            Assert.True(rewriteResult.RewrittenCallCount >= 7);
            Assert.True(rewriteResult.InjectedPreemptionCount >= 4);

            var alc = new AssemblyLoadContext($"RedisPatterns-{Guid.NewGuid():N}", isCollectible: true);
            try
            {
                var asm = alc.LoadFromAssemblyPath(dllPath);
                var subjectType = asm.GetType("RedisPatterns.TimerAndRaceSubject", throwOnError: true)!;
                var runTimer = subjectType.GetMethod("RunTimerAsync")!;
                var completeTcs = subjectType.GetMethod("CompleteDerivedTcsWithWhenAllAsync")!;
                var startOne = subjectType.GetMethod("StartOne")!;
                var stopOne = subjectType.GetMethod("StopOne")!;
                var countProp = subjectType.GetProperty("Count")!;
                var timerRunningProp = subjectType.GetProperty("TimerRunning")!;

                // 1. Rewritten System.Timers.Timer + TaskCompletionSource<T> subclass run deterministically
                var (fired, vals) = SimRunner.AssertDeterministic(
                    seed: 77,
                    runs: 3,
                    scenario: async _ =>
                    {
                        var subject = Activator.CreateInstance(subjectType)!;
                        var f = await (Task<int>)runTimer.Invoke(subject, null)!;
                        var v = await (Task<int[]>)completeTcs.Invoke(subject, null)!;
                        return (f, v[0] + v[1]);
                    });
                Assert.Equal(3, fired);
                Assert.Equal(30, vals);

                // 2. Post-Interlocked preemption catches the lost-start race deterministically
                var ex = Assert.Throws<SimScheduleFailureException>(() =>
                    SimRunner.ExploreSchedules(
                        scenario: async _ =>
                        {
                            var subject = Activator.CreateInstance(subjectType)!;
                            startOne.Invoke(subject, null);
                            var tStop = SimSchedulerHooks.Run(() => stopOne.Invoke(subject, null));
                            var tStart = SimSchedulerHooks.Run(() => startOne.Invoke(subject, null));
                            await Task.WhenAll(tStop, tStart);
                            Assert.Equal(1, (int)countProp.GetValue(subject)!);
                            Assert.True((bool)timerRunningProp.GetValue(subject)!, "Lost-start race left TimerRunning=false");
                        },
                        options: new SimScheduleExplorationOptions { MaxPreemptions = 1, MaxSchedules = 40 }));
                Assert.Contains("Lost-start race", ex.Message, StringComparison.Ordinal);
            }
            finally
            {
                alc.Unload();
            }
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task RewrittenTaskYield_StaysOnSimulationThreadEvenWhenSyncContextCleared()
    {
        var (simThreadId, afterYieldThreadId, stillSimulating) = SimRunner.AssertDeterministic(
            seed: 42,
            runs: 3,
            scenario: async _ =>
            {
                var before = Environment.CurrentManagedThreadId;
                var after = await UnmodifiedNetworkClient.YieldAfterClearingSyncContextAsync();
                return (before, after, SimContext.IsSimulating);
            });

        Assert.Equal(simThreadId, afterYieldThreadId);
        Assert.True(stillSimulating);

        // Outside simulation, SimContinuationHooks.Yield() transparently falls back to Task.Yield().
        await SimContinuationHooks.Yield();
    }

    [Fact]
    public void RewrittenTier1AndTier2BclApis_AreDeterministicAcrossReplays()
    {
        var result = SimRunner.AssertDeterministic(
            seed: 99,
            runs: 3,
            scenario: async sim =>
            {
                (int StateContinuation, int FactoryResult, int AsyncEnumSum, long Frequency, int RngInt, string Hex, string HostName, string SyncFileText) output = default;
                var done = new TaskCompletionSource();
                sim.AddHost("app-node", async _ =>
                {
                    output = await UnmodifiedNetworkClient.ExerciseTier1AndTier2Async();
                    done.TrySetResult();
                });
                await done.Task;
                return output;
            });

        Assert.Equal(42, result.StateContinuation);
        Assert.Equal(42, result.FactoryResult);
        Assert.Equal(3, result.AsyncEnumSum);
        Assert.Equal(TimeSpan.TicksPerSecond, result.Frequency);
        Assert.InRange(result.RngInt, 10, 999);
        Assert.Equal(8, result.Hex.Length);
        Assert.Equal("app-node", result.HostName);
        Assert.Equal("hello-tier2", result.SyncFileText);
    }
}
