using System.Runtime.Loader;
using AsmResolver.DotNet;
using AsmResolver.DotNet.Code.Cil;
using AsmResolver.PE.DotNet.Cil;
using Faultline.Rewriter;
using Faultline.Testing;
using Faultline.TestSubject;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Faultline.Tests;

public sealed class SimPreemptionTests
{
    [Fact]
    public void SimYield_OutsideSimulation_IsNoOp()
    {
        Sim.Yield();
        Sim.EnterSyncLock();
        Sim.ExitSyncLock();
        Assert.False(SimContext.IsSimulating);
    }

    [Fact]
    public void HandPlacedSimYield_CatchesCheckThenActRace_AndReplaysDeterministically()
    {
        static int RunRace(ulong seed)
        {
            var claimed = false;
            var winners = 0;

            var world = new SimWorld(seed);
            world.Run(async sim =>
            {
                var t1 = sim.AddHost("a").RunTaskAsync(() =>
                {
                    if (!claimed)
                    {
                        Sim.Yield();
                        claimed = true;
                        winners++;
                    }

                    return Task.CompletedTask;
                });

                var t2 = sim.AddHost("b").RunTaskAsync(() =>
                {
                    if (!claimed)
                    {
                        Sim.Yield();
                        claimed = true;
                        winners++;
                    }

                    return Task.CompletedTask;
                });

                await Task.WhenAll(t1, t2);
            });

            return winners;
        }

        ulong? failingSeed = null;
        for (ulong seed = 1; seed <= 50; seed++)
        {
            if (RunRace(seed) == 2)
            {
                failingSeed = seed;
                break;
            }
        }

        Assert.NotNull(failingSeed);

        // Same seed must reproduce the exact race every time.
        for (var i = 0; i < 5; i++)
        {
            Assert.Equal(2, RunRace(failingSeed.Value));
        }
    }

    [Fact]
    public void HandPlacedSimYield_FifoPolicy_InterleavesDeterministically()
    {
        var log = new List<string>();
        var world = new SimWorld(new SimWorldOptions
        {
            Seed = 1,
            SchedulingPolicy = SimSchedulingPolicy.Fifo,
        });

        world.Run(async sim =>
        {
            var a = sim.AddHost("a").RunTaskAsync(() =>
            {
                log.Add("a1");
                Sim.Yield();
                log.Add("a2");
                return Task.CompletedTask;
            });

            var b = sim.AddHost("b").RunTaskAsync(() =>
            {
                log.Add("b1");
                return Task.CompletedTask;
            });

            await Task.WhenAll(a, b);
        });

        Assert.Equal(["a1", "b1", "a2"], log);
        Assert.True(world.Engine.SyncPreemptionCount >= 1);
    }

    [Fact]
    public void HandPlacedSimYield_RespectsMaxSyncPreemptionDepthAndMaxSteps()
    {
        var world = new SimWorld(new SimWorldOptions
        {
            Seed = 1,
            SchedulingPolicy = SimSchedulingPolicy.Fifo,
            MaxSyncPreemptionDepth = 2,
        });

        world.Run(async sim =>
        {
            var a = sim.AddHost("a").RunTaskAsync(() =>
            {
                Sim.Yield();
                return Task.CompletedTask;
            });

            var b = sim.AddHost("b").RunTaskAsync(() =>
            {
                Sim.Yield();
                return Task.CompletedTask;
            });

            var c = sim.AddHost("c").RunTaskAsync(() =>
            {
                Sim.Yield();
                return Task.CompletedTask;
            });

            await Task.WhenAll(a, b, c);
        });

        var budgetWorld = new SimWorld(new SimWorldOptions
        {
            Seed = 1,
            SchedulingPolicy = SimSchedulingPolicy.Fifo,
            MaxSteps = 5,
        });

        Assert.Throws<SimTimeoutException>(() =>
        {
            budgetWorld.Run(async sim =>
            {
                var h = sim.AddHost("spin");
                var tasks = Enumerable.Range(0, 10)
                    .Select(_ => h.RunTaskAsync(() =>
                    {
                        Sim.Yield();
                        return Task.CompletedTask;
                    }))
                    .ToArray();

                await Task.WhenAll(tasks);
            });
        });
    }

    [Fact]
    public void RewrittenVolatileCheckThenAct_CatchesDoubleClaimRaceDeterministically()
    {
        static int RunVolatileRace(ulong seed)
        {
            var state = new UnmodifiedLockFreeState();
            var world = new SimWorld(seed);

            world.Run(async sim =>
            {
                var t1 = sim.AddHost("worker-1").RunTaskAsync(() =>
                {
                    state.TryClaimRacy();
                    return Task.CompletedTask;
                });

                var t2 = sim.AddHost("worker-2").RunTaskAsync(() =>
                {
                    state.TryClaimRacy();
                    return Task.CompletedTask;
                });

                await Task.WhenAll(t1, t2);
            });

            return state.ClaimCount;
        }

        ulong? doubleClaimSeed = null;
        for (ulong seed = 1; seed <= 50; seed++)
        {
            if (RunVolatileRace(seed) == 2)
            {
                doubleClaimSeed = seed;
                break;
            }
        }

        Assert.NotNull(doubleClaimSeed);

        for (var i = 0; i < 5; i++)
        {
            Assert.Equal(2, RunVolatileRace(doubleClaimSeed.Value));
        }
    }

    [Fact]
    public void RewrittenCasLoop_RemainsLinearizableUnderSynchronousPreemption()
    {
        for (ulong seed = 1; seed <= 25; seed++)
        {
            var state = new UnmodifiedLockFreeState();
            var world = new SimWorld(seed);

            world.Run(async sim =>
            {
                var tasks = Enumerable.Range(0, 4)
                    .Select(i => sim.AddHost($"h-{i}").RunTaskAsync(() =>
                    {
                        for (var step = 0; step < 3; step++)
                        {
                            state.IncrementWithCasLoop();
                        }

                        return Task.CompletedTask;
                    }))
                    .ToArray();

                await Task.WhenAll(tasks);
            });

            Assert.Equal(12, state.CasValue);
            Assert.True(world.Engine.SyncPreemptionCount > 0);
        }
    }

    [Fact]
    public void RewrittenMonitorAndLock_ExploreMultipleOrdersAcrossSeeds()
    {
        var monitorOrders = new HashSet<string>();
        var lockOrders = new HashSet<string>();

        for (ulong seed = 1; seed <= 30; seed++)
        {
            var monitorState = new UnmodifiedLockFreeState();
            new SimWorld(seed).Run(async sim =>
            {
                var t1 = sim.AddHost("a").RunTaskAsync(() =>
                {
                    monitorState.RecordUnderMonitor("A");
                    return Task.CompletedTask;
                });
                var t2 = sim.AddHost("b").RunTaskAsync(() =>
                {
                    monitorState.RecordUnderMonitor("B");
                    return Task.CompletedTask;
                });
                await Task.WhenAll(t1, t2);
            });
            monitorOrders.Add(string.Join(",", monitorState.LockOrder));

            var lockState = new UnmodifiedLockFreeState();
            new SimWorld(seed).Run(async sim =>
            {
                var t1 = sim.AddHost("a").RunTaskAsync(() =>
                {
                    lockState.RecordUnderLock("A");
                    return Task.CompletedTask;
                });
                var t2 = sim.AddHost("b").RunTaskAsync(() =>
                {
                    lockState.RecordUnderLock("B");
                    return Task.CompletedTask;
                });
                await Task.WhenAll(t1, t2);
            });
            lockOrders.Add(string.Join(",", lockState.LockOrder));
        }

        Assert.True(monitorOrders.Count > 1, "Expected Monitor preemption to explore multiple orderings.");
        Assert.True(lockOrders.Count > 1, "Expected Lock preemption to explore multiple orderings.");
    }

    [Fact]
    public void PreemptionInsideLockAndMonitorCriticalSections_NeverCausesSameThreadReentrancy()
    {
        for (ulong seed = 1; seed <= 50; seed++)
        {
            var lockState = new UnmodifiedLockFreeState();
            var lockWins = 0;
            new SimWorld(seed).Run(async sim =>
            {
                var tasks = Enumerable.Range(0, 6)
                    .Select(i => sim.AddHost($"l-{i}").RunTaskAsync(() =>
                    {
                        if (lockState.TryInitUnderLock())
                        {
                            lockWins++;
                        }

                        return Task.CompletedTask;
                    }))
                    .ToArray();
                await Task.WhenAll(tasks);
            });
            Assert.Equal(1, lockWins);
            Assert.Equal(1, lockState.LockInitWinners);

            var monitorState = new UnmodifiedLockFreeState();
            var monitorWins = 0;
            new SimWorld(seed).Run(async sim =>
            {
                var tasks = Enumerable.Range(0, 6)
                    .Select(i => sim.AddHost($"m-{i}").RunTaskAsync(() =>
                    {
                        if (monitorState.TryInitUnderMonitor())
                        {
                            monitorWins++;
                        }

                        return Task.CompletedTask;
                    }))
                    .ToArray();
                await Task.WhenAll(tasks);
            });
            Assert.Equal(1, monitorWins);
            Assert.Equal(1, monitorState.MonitorInitWinners);

            // Inter-procedural helper called inside lock (_lockGate) and lock (_monitorGate) must also never re-enter.
            var helperLockState = new UnmodifiedLockFreeState();
            var helperLockWins = 0;
            new SimWorld(seed).Run(async sim =>
            {
                var tasks = Enumerable.Range(0, 6)
                    .Select(i => sim.AddHost($"hl-{i}").RunTaskAsync(() =>
                    {
                        if (helperLockState.TryInitViaHelperUnderLock())
                        {
                            helperLockWins++;
                        }

                        return Task.CompletedTask;
                    }))
                    .ToArray();
                await Task.WhenAll(tasks);
            });
            Assert.Equal(1, helperLockWins);
            Assert.Equal(1, helperLockState.HelperInitWinners);

            var helperMonitorState = new UnmodifiedLockFreeState();
            var helperMonitorWins = 0;
            new SimWorld(seed).Run(async sim =>
            {
                var tasks = Enumerable.Range(0, 6)
                    .Select(i => sim.AddHost($"hm-{i}").RunTaskAsync(() =>
                    {
                        if (helperMonitorState.TryInitViaHelperUnderMonitor())
                        {
                            helperMonitorWins++;
                        }

                        return Task.CompletedTask;
                    }))
                    .ToArray();
                await Task.WhenAll(tasks);
            });
            Assert.Equal(1, helperMonitorWins);
            Assert.Equal(1, helperMonitorState.HelperInitWinners);
        }

        // Exception thrown inside lock must restore lock-hold depth so subsequent preemption outside lock still works.
        var log = new List<string>();
        var world = new SimWorld(new SimWorldOptions
        {
            Seed = 1,
            SchedulingPolicy = SimSchedulingPolicy.Fifo,
        });
        world.Run(async sim =>
        {
            var state = new UnmodifiedLockFreeState();
            Assert.Throws<InvalidOperationException>(() => state.ThrowInsideLock());

            var a = sim.AddHost("a").RunTaskAsync(() =>
            {
                log.Add("a1");
                Sim.Yield();
                log.Add("a2");
                return Task.CompletedTask;
            });
            var b = sim.AddHost("b").RunTaskAsync(() =>
            {
                log.Add("b1");
                return Task.CompletedTask;
            });
            await Task.WhenAll(a, b);
        });
        Assert.Equal(["a1", "b1", "a2"], log);
    }

    [Fact]
    public void AssemblyRewriter_SkipsYieldInjectionInsideLockProtectedFinallyBlocks()
    {
        const string source = """
            using System.Threading;
            namespace Sample.Locked
            {
                public sealed class GuardedInit
                {
                    private readonly Lock _lock = new();
                    private readonly object _obj = new();
                    private int _a;
                    private int _b;

                    public void InitLock()
                    {
                        if (Volatile.Read(ref _a) == 1) return;
                        lock (_lock)
                        {
                            Interlocked.Increment(ref _b);
                            Volatile.Write(ref _a, 1);
                        }
                    }

                    public void InitMonitor()
                    {
                        if (Volatile.Read(ref _b) == 1) return;
                        lock (_obj)
                        {
                            Interlocked.Increment(ref _a);
                            Volatile.Write(ref _b, 1);
                        }
                    }
                }
            }
            """;

        var tempDir = Path.Combine(Path.GetTempPath(), $"faultline-lock-skip-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var dll = CompileToTempDll(source, Path.Combine(tempDir, "locked.dll"));
            var result = new AssemblyRewriter().RewriteFile(
                dll,
                typeof(SimWorld).Assembly.Location,
                new RewriteOptions { InjectPreemptionPoints = true });

            // InitLock: Volatile.Read (outside) + Lock.EnterScope + post-Lock.Scope.Dispose = 3 yields (Interlocked + Volatile.Write inside lock skipped).
            // InitMonitor: Volatile.Read (outside) + Monitor.Enter + post-Monitor.Exit = 3 yields (Interlocked + Volatile.Write inside lock skipped).
            Assert.Equal(6, result.InjectedPreemptionCount);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void AssemblyRewriter_PreemptionOptions_FilterByAssemblyTypeAndWildcard()
    {
        const string source = """
            using System.Threading;
            namespace Sample.LockFree
            {
                public sealed class CounterA
                {
                    private int _x;
                    private string? _ref;
                    private readonly object _gate = new();
                    public void Touch()
                    {
                        var v = Volatile.Read(ref _x);
                        Volatile.Write(ref _x, v + 1);
                        Interlocked.Exchange(ref _ref, "ok");
                        Monitor.Enter(_gate);
                        Monitor.Exit(_gate);
                    }
                }
            }
            namespace Sample.Other
            {
                public sealed class CounterB
                {
                    private int _y;
                    public int Inc() => Interlocked.Increment(ref _y);
                }
            }
            """;

        var tempDir = Path.Combine(Path.GetTempPath(), $"faultline-preempt-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var faultlinePath = typeof(SimWorld).Assembly.Location;
            var rewriter = new AssemblyRewriter();

            // 1. Default (opt-out): 0 preemption points injected.
            var dllNone = CompileToTempDll(source, Path.Combine(tempDir, "none.dll"));
            var resNone = rewriter.RewriteFile(dllNone, faultlinePath);
            Assert.Equal(0, resNone.InjectedPreemptionCount);

            // 2. Whole-assembly opt-in: both CounterA (6 calls incl. post-Interlocked & post-Monitor.Exit) and CounterB (2 calls incl. post-Interlocked) = 8 preemption points.
            var dllAll = CompileToTempDll(source, Path.Combine(tempDir, "all.dll"));
            var resAll = rewriter.RewriteFile(dllAll, faultlinePath, new RewriteOptions { InjectPreemptionPoints = true });
            Assert.Equal(8, resAll.InjectedPreemptionCount);

            // 3. Wildcard filter (Sample.LockFree.*): only CounterA (6 calls).
            var dllWildcard = CompileToTempDll(source, Path.Combine(tempDir, "wildcard.dll"));
            var resWildcard = rewriter.RewriteFile(dllWildcard, faultlinePath, new RewriteOptions
            {
                PreemptionTypes = ["Sample.LockFree.*"],
            });
            Assert.Equal(6, resWildcard.InjectedPreemptionCount);
            // 4. Simple type name filter (CounterB): only CounterB (2 calls).
            var dllSimple = CompileToTempDll(source, Path.Combine(tempDir, "simple.dll"));
            var resSimple = rewriter.RewriteFile(dllSimple, faultlinePath, new RewriteOptions
            {
                PreemptionTypes = ["CounterB"],
            });
            Assert.Equal(2, resSimple.InjectedPreemptionCount);
            // 5. CLI --preempt and --preempt-types flags.
            var dllCli = CompileToTempDll(source, Path.Combine(tempDir, "cli.dll"));
            var exitCode = RewriterCli.Run(["--faultline", faultlinePath, "--file", dllCli, "--preempt-types", "Sample.Other.CounterB"]);
            Assert.Equal(0, exitCode);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void PreemptionInjector_MatchesGenericTypeWithoutArity_AndInjectsConcurrentCollectionYields()
    {
        const string source = """
            using System.Collections.Concurrent;
            using System.Threading;

            namespace Sample.Caching
            {
                public sealed class GenericCache<TKey, TValue> where TKey : notnull
                {
                    private readonly ConcurrentDictionary<TKey, TValue> _map = new();
                    private readonly ConcurrentQueue<TKey> _queue = new();
                    private readonly ReaderWriterLockSlim _rwLock = new();

                    public TValue GetOrInsert(TKey key, TValue val)
                    {
                        if (_map.TryGetValue(key, out var existing))
                        {
                            return existing;
                        }

                        _queue.Enqueue(key);
                        return _map.GetOrAdd(key, val);
                    }

                    public void TouchLock()
                    {
                        _rwLock.EnterReadLock();
                        try
                        {
                            _ = _map.TryGetValue(default!, out _);
                        }
                        finally
                        {
                            _rwLock.ExitReadLock();
                        }
                    }
                }
            }
            """;

        var tempDir = Path.Combine(Path.GetTempPath(), $"faultline-generic-preempt-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var tpa = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
                .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
                .Where(p => Path.GetFileName(p).StartsWith("System.", StringComparison.OrdinalIgnoreCase))
                .Select(p => (MetadataReference)MetadataReference.CreateFromFile(p))
                .ToArray();

            var compilation = CSharpCompilation.Create(
                "GenericPreemptLib",
                [CSharpSyntaxTree.ParseText(source)],
                tpa,
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

            var dllPath = Path.Combine(tempDir, "GenericPreemptLib.dll");
            Assert.True(compilation.Emit(dllPath).Success);

            var faultlinePath = typeof(SimWorld).Assembly.Location;
            var rewriter = new AssemblyRewriter();
            // Filter uses bare generic name without `2 suffix!
            var result = rewriter.RewriteFile(dllPath, faultlinePath, new RewriteOptions
            {
                PreemptionTypes = ["GenericCache"],
            });

            // Expect yields before TryGetValue, Enqueue, GetOrAdd, EnterReadLock, and after ExitReadLock
            // (the TryGetValue inside _rwLock try/finally is lock-protected and must NOT get a yield).
            Assert.Equal(5, result.InjectedPreemptionCount);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void PreemptionInjector_InjectsPostUnlockYields_ForLockExitAndSemaphoreRelease()
    {
        const string source = """
            using System.Threading;
            using System.Threading.Tasks;

            public sealed class UnlockTarget
            {
                private readonly object _gate = new();
                private readonly SemaphoreSlim _sem = new(1, 1);
                private int _shared;

                public int WriteThenReadOutsideLock(int value)
                {
                    lock (_gate)
                    {
                        _shared = value;
                    }

                    return _shared;
                }

                public async Task<int> WriteThenReadOutsideSemaphoreAsync(int value)
                {
                    await _sem.WaitAsync();
                    try
                    {
                        _shared = value;
                    }
                    finally
                    {
                        _sem.Release();
                    }

                    return _shared;
                }
            }
            """;

        var tempDir = Path.Combine(Path.GetTempPath(), $"faultline-unlock-preempt-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var tpa = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
                .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
                .Where(p => Path.GetFileName(p).StartsWith("System.", StringComparison.OrdinalIgnoreCase))
                .Select(p => (MetadataReference)MetadataReference.CreateFromFile(p))
                .ToArray();

            var compilation = CSharpCompilation.Create(
                "UnlockPreemptLib",
                [CSharpSyntaxTree.ParseText(source)],
                tpa,
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

            var dllPath = Path.Combine(tempDir, "UnlockPreemptLib.dll");
            Assert.True(compilation.Emit(dllPath).Success);

            var faultlinePath = typeof(SimWorld).Assembly.Location;
            var rewriter = new AssemblyRewriter();
            var result = rewriter.RewriteFile(dllPath, faultlinePath, new RewriteOptions
            {
                PreemptionTypes = ["UnlockTarget"],
            });

            // Expect yields at Monitor.Enter, after Monitor.Exit, and after SemaphoreSlim.Release (rewritten to SimTimeHooks.Release).
            Assert.Equal(3, result.InjectedPreemptionCount);

            var asm = System.Reflection.Assembly.Load(File.ReadAllBytes(dllPath));
            var targetType = asm.GetType("UnlockTarget")!;
            var method = targetType.GetMethod("WriteThenReadOutsideSemaphoreAsync")!;

            var failure = Assert.Throws<SimScheduleFailureException>(() =>
                SimRunner.ExploreSchedules(
                    async sim =>
                    {
                        var instance = Activator.CreateInstance(targetType)!;
                        var t1 = sim.AddHost("a").RunTaskAsync(() => (Task<int>)method.Invoke(instance, [101])!);
                        var t2 = sim.AddHost("b").RunTaskAsync(() => (Task<int>)method.Invoke(instance, [202])!);
                        var results = await Task.WhenAll(t1, t2);
                        Assert.Equal(101, results[0]);
                        Assert.Equal(202, results[1]);
                    },
                    new SimScheduleExplorationOptions
                    {
                        Seed = 1,
                        MaxPreemptions = 2,
                        MaxSchedules = 50,
                    }));

            Assert.IsType<Xunit.Sdk.EqualException>(failure.InnerException);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void PreemptionInjector_TailPrefixedInterlockedCall_StripsTailcallSoRewrittenIlJitsCleanly()
    {
        const string source = """
            using System.Threading;
            namespace TailSample
            {
                public sealed class Counter
                {
                    private int _value;
                    public int Increment() => Interlocked.Increment(ref _value);
                }
            }
            """;

        var tempDir = Path.Combine(Path.GetTempPath(), $"faultline-tail-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var dllPath = CompileToTempDll(source, Path.Combine(tempDir, "tail.dll"));

            // Synthesize a `tail.` prefix right before `call Interlocked.Increment` (matching F# tail-call emission).
            var module = ModuleDefinition.FromFile(dllPath);
            var incMethod = module.GetAllTypes().Single(t => t.Name == "Counter").Methods.Single(m => m.Name == "Increment");
            var instructions = incMethod.CilMethodBody!.Instructions;
            var callIndex = instructions.Select((ins, idx) => (ins, idx)).Single(x => x.ins.OpCode == CilOpCodes.Call).idx;
            instructions.Insert(callIndex, new CilInstruction(CilOpCodes.Tailcall));
            instructions.CalculateOffsets();
            module.Write(dllPath);

            var rewriter = new AssemblyRewriter();
            var res = rewriter.RewriteFile(dllPath, typeof(SimWorld).Assembly.Location, new RewriteOptions { InjectPreemptionPoints = true });
            Assert.True(res.InjectedPreemptionCount >= 2);

            // Rewritten method must JIT and execute without InvalidProgramException.
            var alc = new AssemblyLoadContext($"TailSample-{Guid.NewGuid():N}", isCollectible: true);
            try
            {
                var asm = alc.LoadFromAssemblyPath(dllPath);
                var counter = Activator.CreateInstance(asm.GetType("TailSample.Counter", throwOnError: true)!)!;
                var result = (int)counter.GetType().GetMethod("Increment")!.Invoke(counter, null)!;
                Assert.Equal(1, result);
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

    private static string CompileToTempDll(string source, string outputPath)
    {
        var syntaxTree = CSharpSyntaxTree.ParseText(source);
        var refs = new MetadataReference[]
        {
            MetadataReference.CreateFromFile(typeof(object).Assembly.Location),
            MetadataReference.CreateFromFile(typeof(Interlocked).Assembly.Location),
            MetadataReference.CreateFromFile(typeof(Monitor).Assembly.Location),
        };

        var compilation = CSharpCompilation.Create(
            Path.GetFileNameWithoutExtension(outputPath),
            [syntaxTree],
            refs,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        var emitResult = compilation.Emit(outputPath);
        Assert.True(emitResult.Success, string.Join(Environment.NewLine, emitResult.Diagnostics));
        return outputPath;
    }
}
