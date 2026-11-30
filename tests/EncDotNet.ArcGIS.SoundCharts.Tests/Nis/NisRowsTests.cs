using EncDotNet.S100.Datasets.Nis;
using EncDotNet.SoundCharts.Nis;

namespace EncDotNet.SoundCharts.Tests.Nis;

public sealed class NisRowsTests
{
    private static readonly Dictionary<int, string> Subtypes = new()
    {
        [50] = "BOYSPP_BuoySpecialPurpose",
        [65] = "LIGHTS_Light",
        [7] = "Representation",
    };

    [Theory]
    [InlineData("DepthsA", "DepthsA")]
    [InlineData("nis.NIS.DepthsA", "DepthsA")]
    [InlineData("NIS.PLTS_COLLECTIONS", "PLTS_COLLECTIONS")]
    public void UnqualifiedName_DropsDatabaseAndOwner(string name, string expected)
        => Assert.Equal(expected, NisRows.UnqualifiedName(name));

    [Theory]
    [InlineData("AidsToNavigationP", true)]
    [InlineData("nis.NIS.DepthsA", true)]
    [InlineData("PLTS_COLLECTIONS", true)]
    [InlineData("NIS.PLTS_FREL", false)]
    [InlineData("GDB_Items", false)]
    public void IsFeatureTable_NeedsSubtypeAndLongNameOutsideBookkeepingTables(string name, bool expected)
        => Assert.Equal(expected, NisRows.IsFeatureTable(name, ["OBJECTID", "fcsubtype", "LNAM", "DSNM"]));

    [Fact]
    public void IsFeatureTable_FalseWithoutLongName()
        => Assert.False(NisRows.IsFeatureTable("DepthsA", ["OBJECTID", "FCSubtype"]));

    [Theory]
    [InlineData(50, "BOYSPP")]
    [InlineData((short)65, "LIGHTS")]
    [InlineData(7, "Representation")]
    [InlineData(99, "99")]
    [InlineData(null, "")]
    public void ObjectClassOf_TakesTheAcronymOfTheSubtypeName(object? code, string expected)
        => Assert.Equal(expected, NisRows.ObjectClassOf(code, Subtypes));

    [Fact]
    public void NormalizeValue_GivesTheModelsTypes()
    {
        Assert.Equal(3, NisRows.NormalizeValue((short)3));
        Assert.Equal(4, NisRows.NormalizeValue((byte)4));
        Assert.Equal(1.5, NisRows.NormalizeValue(1.5f));
        Assert.Null(NisRows.NormalizeValue(DBNull.Value));
        Assert.Equal(new DateTime(2026, 1, 2, 3, 0, 0, DateTimeKind.Utc), NisRows.NormalizeValue(new DateTimeOffset(2026, 1, 2, 4, 0, 0, TimeSpan.FromHours(1))));
        Assert.Equal("1,11", NisRows.NormalizeValue("1,11"));
    }

    [Fact]
    public void CreateFeature_ReadsTheNisFieldsAndKeepsEveryNonNullValue()
    {
        var geometry = NisGeometry.FromPoint(new NisPosition(-120.1, 39.1));
        var feature = NisRows.CreateFeature(
            "nis.NIS.AidsToNavigationP",
            42,
            [
                new("FCSubtype", (short)50),
                new("LNAM", "0226000123450001"),
                new("DSNM", "US5CA98M.005"),
                new("PLTS_COMP_SCALE", 12000),
                new("IS_DELETE", (short)0),
                new("COLOUR", "1,11"),
                new("CATLIT", null),
                new("VALNMR", 5.5f),
            ],
            Subtypes,
            geometry);

        Assert.Equal("AidsToNavigationP", feature.FeatureClass);
        Assert.Equal("BOYSPP", feature.ObjectClass);
        Assert.Equal(42, feature.ObjectId);
        Assert.Equal("0226000123450001", feature.LongName);
        Assert.Equal("US5CA98M.005", feature.DatasetName);
        Assert.Equal(12000, feature.CompilationScale);
        Assert.False(feature.IsDeleted);
        Assert.Same(geometry, feature.Geometry);
        Assert.Equal("1,11", feature.Attributes["colour"]);
        Assert.Equal(5.5, feature.Attributes["VALNMR"]);
        Assert.False(feature.Attributes.ContainsKey("CATLIT"));
    }

    [Fact]
    public void CreateFeature_MarksADeletedRow()
    {
        var feature = NisRows.CreateFeature("DepthsA", 1, [new("FCSubtype", 7), new("IS_DELETE", (short)1)], Subtypes, null);

        Assert.True(feature.IsDeleted);
    }

    [Fact]
    public void CreateRelationship_ReadsAFrelRow()
    {
        Assert.Equal(
            new NisRelationship("A", "B", NisRelationshipKind.Peer),
            NisRows.CreateRelationship("A", "B", (short)3));
        Assert.Null(NisRows.CreateRelationship("A", null, 1));
        Assert.Null(NisRows.CreateRelationship("A", "B", 4));
    }
}
