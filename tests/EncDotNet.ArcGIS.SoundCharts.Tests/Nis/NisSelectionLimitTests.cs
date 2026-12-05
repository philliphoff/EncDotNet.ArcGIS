using EncDotNet.SoundCharts.Nis;

namespace EncDotNet.SoundCharts.Tests.Nis;

public sealed class NisSelectionLimitTests
{
    [Fact]
    public void Allot_UnderTheCap_TakesEverything()
    {
        var (take, omitted) = NisSelectionLimit.Allot([3, 0, 5], 10);

        Assert.Equal([3L, 0L, 5L], take);
        Assert.Equal(0, omitted);
    }

    [Fact]
    public void Allot_OverTheCap_FillsLayersInOrder()
    {
        var (take, omitted) = NisSelectionLimit.Allot([4, 5, 6], 7);

        Assert.Equal([4L, 3L, 0L], take);
        Assert.Equal(8, omitted);
    }

    [Fact]
    public void Allot_ExactlyTheCap_LeavesNothingOut()
    {
        var (take, omitted) = NisSelectionLimit.Allot([2, 3], 5);

        Assert.Equal([2L, 3L], take);
        Assert.Equal(0, omitted);
    }

    [Fact]
    public void Allot_NoLayers_TakesNothing()
    {
        var (take, omitted) = NisSelectionLimit.Allot([], NisSelectionLimit.MaxFeatures);

        Assert.Empty(take);
        Assert.Equal(0, omitted);
    }

    [Fact]
    public void Allot_NegativeCount_Throws()
        => Assert.Throws<ArgumentOutOfRangeException>(() => NisSelectionLimit.Allot([1, -1], 10));

    [Fact]
    public void Allot_NegativeMax_Throws()
        => Assert.Throws<ArgumentOutOfRangeException>(() => NisSelectionLimit.Allot([1], -1));
}
