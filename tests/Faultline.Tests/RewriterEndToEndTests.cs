using System.Diagnostics;
using System.Reflection;
using Faultline;
using Faultline.Interception;
using Faultline.Rewriter;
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
            Assert.Equal(TimeSpan.FromMinutes(15).Ticks, snapshot.Timestamp);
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
}
