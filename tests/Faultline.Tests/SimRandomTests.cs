using Faultline;

namespace Faultline.Tests;

public sealed class SimRandomTests
{
    [Fact]
    public void SameSeed_ProducesIdenticalSequence()
    {
        var a = new SimRandom(123456789UL);
        var b = new SimRandom(123456789UL);

        for (var i = 0; i < 100; i++)
        {
            Assert.Equal(a.NextUInt64(), b.NextUInt64());
            Assert.Equal(a.NextInt(-50, 50), b.NextInt(-50, 50));
            Assert.Equal(a.NextDouble(), b.NextDouble());
            Assert.Equal(a.NextGuid(), b.NextGuid());
            Assert.Equal(
                a.NextTimeSpan(TimeSpan.FromMilliseconds(1), TimeSpan.FromSeconds(10)),
                b.NextTimeSpan(TimeSpan.FromMilliseconds(1), TimeSpan.FromSeconds(10)));
        }
    }

    [Fact]
    public void DifferentSeeds_ProduceDifferentSequences()
    {
        var a = new SimRandom(1);
        var b = new SimRandom(2);

        Assert.NotEqual(a.NextUInt64(), b.NextUInt64());
        Assert.NotEqual(a.NextGuid(), b.NextGuid());
    }

    [Fact]
    public void Fork_IsDeterministicAndIndependent()
    {
        var parent1 = new SimRandom(999);
        var parent2 = new SimRandom(999);

        var child1 = parent1.Fork();
        var child2 = parent2.Fork();

        Assert.Equal(child1.NextUInt64(), child2.NextUInt64());
        Assert.Equal(parent1.NextUInt64(), parent2.NextUInt64());
    }

    [Fact]
    public void Shuffle_IsDeterministic()
    {
        int[] items1 = [1, 2, 3, 4, 5, 6, 7, 8, 9, 10];
        int[] items2 = [1, 2, 3, 4, 5, 6, 7, 8, 9, 10];

        new SimRandom(42).Shuffle(items1);
        new SimRandom(42).Shuffle(items2);

        Assert.Equal(items1, items2);
    }
}
