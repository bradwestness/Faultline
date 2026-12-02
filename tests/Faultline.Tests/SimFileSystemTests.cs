using Faultline;

namespace Faultline.Tests;

public sealed class SimFileSystemTests
{
    [Fact]
    public void FlushedWrites_SurviveCrash_WhileUnflushedWritesAreDropped()
    {
        var world = new SimWorld(seed: 101);
        string? durableAfterCrash = null;
        bool? bufferedExistsAfterCrash = null;

        world.Run(async sim =>
        {
            var host = sim.AddHost("db");
            await host.FileSystem.WriteAllTextAsync("committed.txt", "v1", flush: true);
            await host.FileSystem.WriteAllTextAsync("uncommitted.txt", "temp", flush: false);

            Assert.True(host.FileSystem.Exists("committed.txt"));
            Assert.True(host.FileSystem.Exists("uncommitted.txt"));

            host.Crash();

            durableAfterCrash = await host.FileSystem.ReadAllTextAsync("committed.txt");
            bufferedExistsAfterCrash = host.FileSystem.Exists("uncommitted.txt");
        });

        Assert.Equal("v1", durableAfterCrash);
        Assert.False(bufferedExistsAfterCrash);
    }

    [Fact]
    public void UnflushedOverwrite_RollsBackToLastFlushedStateOnCrash()
    {
        var world = new SimWorld(seed: 102);
        string? afterCrash = null;

        world.Run(async sim =>
        {
            var host = sim.AddHost("db");
            await host.FileSystem.WriteAllTextAsync("state.json", "{\"v\":1}", flush: true);
            await host.FileSystem.WriteAllTextAsync("state.json", "{\"v\":2}", flush: false);

            Assert.Equal("{\"v\":2}", await host.FileSystem.ReadAllTextAsync("state.json"));

            host.Crash();

            afterCrash = await host.FileSystem.ReadAllTextAsync("state.json");
        });

        Assert.Equal("{\"v\":1}", afterCrash);
    }

    [Fact]
    public void FlushAsync_PersistsPreviouslyBufferedWriteAcrossCrash()
    {
        var world = new SimWorld(seed: 103);
        string? afterCrash = null;

        world.Run(async sim =>
        {
            var host = sim.AddHost("db");
            await host.FileSystem.WriteAllTextAsync("checkpoint.dat", "saved", flush: false);
            await host.FileSystem.FlushAsync("checkpoint.dat");

            host.Crash();

            afterCrash = await host.FileSystem.ReadAllTextAsync("checkpoint.dat");
        });

        Assert.Equal("saved", afterCrash);
    }

    [Fact]
    public void TornWriteProbability_DeterministicallyLeavesPartialPrefixOnCrash()
    {
        static int RunAndGetLength(ulong seed)
        {
            var world = new SimWorld(seed);
            var length = 0;

            world.Run(async sim =>
            {
                var host = sim.AddHost("db");
                host.FileSystem.Config.TornWriteProbability = 1.0;

                await host.FileSystem.WriteAllTextAsync("wal.log", "0123456789ABCDEF", flush: false);
                host.Crash();

                var bytes = await host.FileSystem.ReadAllBytesAsync("wal.log");
                length = bytes.Length;
            });

            return length;
        }

        var len1 = RunAndGetLength(seed: 2026);
        var len2 = RunAndGetLength(seed: 2026);

        Assert.InRange(len1, 1, 15);
        Assert.Equal(len1, len2);
    }
}
