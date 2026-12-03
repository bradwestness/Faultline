using System.Collections.Immutable;
using Faultline.Analyzers;
using Faultline.Interception;
using Faultline.TestSubject;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Faultline.Tests;

public sealed class ParallelForEachAsyncTests
{
    [Fact]
    public void UnmodifiedParallelForEachAsync_RespectsDegreeExploresInterleavingsAndReplaysDeterministically()
    {
        static (List<int> Order, int Peak) Run(ulong seed)
        {
            var world = new SimWorld(seed);
            return world.Run(_ => UnmodifiedWorker.ProcessBatchWithParallelForEachAsync(Enumerable.Range(0, 10), maxDegreeOfParallelism: 3));
        }

        var baseline = Run(seed: 42);
        Assert.Equal(10, baseline.Order.Count);
        Assert.Equal(Enumerable.Range(0, 10).ToArray(), baseline.Order.Order().ToArray());
        Assert.InRange(baseline.Peak, 2, 3);

        // Exact replay on same seed.
        for (var i = 0; i < 5; i++)
        {
            var replay = Run(seed: 42);
            Assert.Equal(baseline.Order, replay.Order);
            Assert.Equal(baseline.Peak, replay.Peak);
        }

        // Different seeds explore different completion orderings.
        var distinctOrders = new HashSet<string>();
        for (ulong seed = 1; seed <= 15; seed++)
        {
            distinctOrders.Add(string.Join(",", Run(seed).Order));
        }

        Assert.True(distinctOrders.Count > 1, "Expected Parallel.ForEachAsync to explore multiple interleavings across seeds.");
    }

    [Fact]
    public void UnmodifiedParallelForEachAsync_AsyncEnumerable_ReplaysDeterministically()
    {
        static List<int> Run(ulong seed)
        {
            var world = new SimWorld(seed);
            return world.Run(_ => UnmodifiedWorker.ProcessAsyncStreamWithParallelForEachAsync(count: 8, maxDegreeOfParallelism: 3));
        }

        var first = Run(seed: 123);
        var replay = Run(seed: 123);

        Assert.Equal(8, first.Count);
        Assert.Equal(Enumerable.Range(0, 8).ToArray(), first.Order().ToArray());
        Assert.Equal(first, replay);
    }

    [Fact]
    public void SimSchedulerHooksForEachAsync_PropagatesExceptionAndCancelsSiblings()
    {
        var world = new SimWorld(seed: 7);
        var siblingCancelled = false;

        var ex = Assert.Throws<InvalidOperationException>(() =>
        {
            world.Run(async sim =>
            {
                await SimSchedulerHooks.ForEachAsync(
                    Enumerable.Range(0, 6),
                    new ParallelOptions { MaxDegreeOfParallelism = 3 },
                    async (item, ct) =>
                    {
                        if (item == 0)
                        {
                            await sim.DelayAsync(TimeSpan.FromMilliseconds(5), ct);
                            throw new InvalidOperationException("item-0-failed");
                        }

                        try
                        {
                            await sim.DelayAsync(TimeSpan.FromSeconds(10), ct);
                        }
                        catch (OperationCanceledException)
                        {
                            siblingCancelled = true;
                            throw;
                        }
                    });
            });
        });

        Assert.Equal("item-0-failed", ex.Message);
        Assert.True(siblingCancelled);
    }

    [Fact]
    public void SimSchedulerHooksForEachAsync_HonorsExternalCancellationAndOverloads()
    {
        var world = new SimWorld(seed: 9);

        world.Run(async sim =>
        {
            // Default unbounded (-1) overload.
            var seen = new List<int>();
            await SimSchedulerHooks.ForEachAsync(Enumerable.Range(0, 4), async (i, ct) =>
            {
                await sim.DelayAsync(TimeSpan.FromMilliseconds(1), ct);
                seen.Add(i);
            });
            Assert.Equal(4, seen.Count);

            // External CancellationToken overload.
            using var cts = new CancellationTokenSource();
            SimTimeHooks.CancelAfter(cts, TimeSpan.FromMilliseconds(10));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                SimSchedulerHooks.ForEachAsync(Enumerable.Range(0, 5), cts.Token, async (_, ct) =>
                {
                    await sim.DelayAsync(TimeSpan.FromSeconds(5), ct);
                }));

            // AsyncEnumerable default and CT overloads.
            static async IAsyncEnumerable<int> Items()
            {
                for (var i = 0; i < 3; i++)
                {
                    yield return i;
                    await Task.Yield();
                }
            }

            var asyncSeen = new List<int>();
            await SimSchedulerHooks.ForEachAsync(Items(), async (i, ct) =>
            {
                await sim.DelayAsync(TimeSpan.FromMilliseconds(1), ct);
                asyncSeen.Add(i);
            });
            Assert.Equal(3, asyncSeen.Count);

            using var asyncCts = new CancellationTokenSource();
            asyncCts.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                SimSchedulerHooks.ForEachAsync(Items(), asyncCts.Token, (_, _) => ValueTask.CompletedTask));
        });
    }

    [Fact]
    public async Task SimSchedulerHooksForEachAsync_OutsideSimulation_PassesThroughToRealParallel()
    {
        var count = 0;
        await SimSchedulerHooks.ForEachAsync(Enumerable.Range(0, 4), (_, _) =>
        {
            Interlocked.Increment(ref count);
            return ValueTask.CompletedTask;
        });
        Assert.Equal(4, count);

        static async IAsyncEnumerable<int> Stream()
        {
            yield return 1;
            yield return 2;
            await Task.CompletedTask;
        }

        await SimSchedulerHooks.ForEachAsync(Stream(), (_, _) =>
        {
            Interlocked.Increment(ref count);
            return ValueTask.CompletedTask;
        });
        Assert.Equal(6, count);
    }

    [Fact]
    public async Task FL0002_ExemptsParallelForEachAsync_WhileStillFlaggingSynchronousParallel()
    {
        const string code = """
            using System.Collections.Generic;
            using System.Threading;
            using System.Threading.Tasks;

            public static class Demo
            {
                public static Task SafeAsync(IEnumerable<int> items)
                    => Parallel.ForEachAsync(items, (_, _) => ValueTask.CompletedTask);

                public static void UnsafeSync()
                    => Parallel.For(0, 10, _ => { });
            }
            """;

        var tree = CSharpSyntaxTree.ParseText(code);
        var refs = new MetadataReference[]
        {
            MetadataReference.CreateFromFile(typeof(object).Assembly.Location),
            MetadataReference.CreateFromFile(typeof(Parallel).Assembly.Location),
            MetadataReference.CreateFromFile(typeof(Enumerable).Assembly.Location),
            MetadataReference.CreateFromFile(typeof(ValueTask).Assembly.Location),
            MetadataReference.CreateFromFile(Path.Combine(Path.GetDirectoryName(typeof(object).Assembly.Location)!, "System.Runtime.dll")),
        };

        var compilation = CSharpCompilation.Create(
            "AnalyzerCheck",
            [tree],
            refs,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        var withAnalyzers = compilation.WithAnalyzers(ImmutableArray.Create<DiagnosticAnalyzer>(new NonDeterminismAnalyzer()));
        var diagnostics = await withAnalyzers.GetAnalyzerDiagnosticsAsync();

        var fl0002 = diagnostics.Where(d => d.Id == NonDeterminismAnalyzer.ParallelExecutionId).ToArray();
        Assert.Single(fl0002);
        Assert.Contains("Parallel.For", fl0002[0].GetMessage(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }
}
