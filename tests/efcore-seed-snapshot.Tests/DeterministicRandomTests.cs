namespace EfCoreSeedSnapshot.Tests;

public class DeterministicRandomTests
{
    [Fact]
    public void For_SameInputs_ProducesSameSequence()
    {
        var a = DeterministicRandom.For(42, "email", "x@y.z");
        var b = DeterministicRandom.For(42, "email", "x@y.z");

        Assert.Equal(Enumerable.Range(0, 5).Select(_ => a.NextUInt64()), Enumerable.Range(0, 5).Select(_ => b.NextUInt64()));
    }

    [Fact]
    public void For_DifferentSeedOrParts_ProducesDifferentValues()
    {
        var baseline = DeterministicRandom.For(1, "a", "b").NextUInt64();

        Assert.NotEqual(baseline, DeterministicRandom.For(2, "a", "b").NextUInt64());
        Assert.NotEqual(baseline, DeterministicRandom.For(1, "ab").NextUInt64());
        Assert.NotEqual(baseline, DeterministicRandom.For(1, "a", null).NextUInt64());
    }

    [Fact]
    public void Next_StaysWithinBounds()
    {
        var random = new DeterministicRandom(7);

        Assert.All(Enumerable.Range(0, 1000).Select(_ => random.Next(10)), v => Assert.InRange(v, 0, 9));
        Assert.Throws<ArgumentOutOfRangeException>(() => random.Next(0));
    }
}
