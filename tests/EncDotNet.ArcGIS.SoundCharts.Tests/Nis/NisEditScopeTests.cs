using EncDotNet.SoundCharts.Nis;

namespace EncDotNet.SoundCharts.Tests.Nis;

public sealed class NisEditScopeTests
{
    [Fact]
    public void Of_RefreshWithNoMembers_RebuildsNothing()
    {
        // A map view's Refresh: Unknown, no members, invalidated.
        Assert.Equal(NisEditReach.None, NisEditScope.Of(NisEditKind.Unknown, 0, invalidated: true));
        Assert.Equal(NisEditReach.None, NisEditScope.Of(NisEditKind.Unknown, 0, invalidated: false));
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(3, false)]
    public void Of_Save_RebuildsNothing(int members, bool invalidated)
        => Assert.Equal(NisEditReach.None, NisEditScope.Of(NisEditKind.Save, members, invalidated));

    [Theory]
    [InlineData(NisEditKind.Operation)]
    [InlineData(NisEditKind.Undo)]
    [InlineData(NisEditKind.Redo)]
    [InlineData(NisEditKind.Unknown)]
    public void Of_EditWithMembers_RebuildsTheirPreviews(NisEditKind kind)
        => Assert.Equal(NisEditReach.Members, NisEditScope.Of(kind, 2, invalidated: false));

    [Theory]
    [InlineData(NisEditKind.Discard, 0, false)]
    [InlineData(NisEditKind.Reconcile, 0, true)]
    [InlineData(NisEditKind.Post, 4, true)]
    [InlineData(NisEditKind.Operation, 0, false)]
    [InlineData(NisEditKind.Unknown, 1, true)]
    public void Of_UnsaidOrInvalidated_RebuildsEveryPreview(NisEditKind kind, int members, bool invalidated)
        => Assert.Equal(NisEditReach.All, NisEditScope.Of(kind, members, invalidated));

    [Fact]
    public void Of_NegativeMemberCount_Throws()
        => Assert.Throws<ArgumentOutOfRangeException>(() => NisEditScope.Of(NisEditKind.Operation, -1, false));

    [Theory]
    [InlineData("Operation", NisEditKind.Operation)]
    [InlineData("Save", NisEditKind.Save)]
    [InlineData("Post", NisEditKind.Post)]
    [InlineData("Unknown", NisEditKind.Unknown)]
    [InlineData("SomethingNew", NisEditKind.Unknown)]
    [InlineData("3", NisEditKind.Unknown)]
    [InlineData(null, NisEditKind.Unknown)]
    public void KindOf_ReadsProsNames(string? name, NisEditKind expected)
        => Assert.Equal(expected, NisEditScope.KindOf(name));
}
