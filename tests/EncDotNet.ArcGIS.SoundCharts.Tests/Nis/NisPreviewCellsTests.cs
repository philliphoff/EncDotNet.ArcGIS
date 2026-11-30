using EncDotNet.S100.Datasets.Nis;
using EncDotNet.S100.Datasets.Nis.FileGdb;
using EncDotNet.S57;
using EncDotNet.SoundCharts.Nis;

namespace EncDotNet.SoundCharts.Tests.Nis;

public sealed class NisPreviewCellsTests
{
    private static readonly DateOnly IssueDate = new(2026, 11, 29);

    [Fact]
    public void Write_WritesOneCellPerSourceCell()
    {
        using var folder = new TempFolder();

        var build = NisPreviewCells.Write(Source(("XX5TEST1.000", 10.0), ("XX5TEST2.000", 20.0)), folder.Path, IssueDate, TestContext.Current.CancellationToken);

        Assert.Equal(["XX5TEST1.000", "XX5TEST2.000"], build.Cells.Select(c => c.DatasetName));
        Assert.Equal(2, build.Changed.Count);
        Assert.Empty(build.Removed);
        Assert.Equal(2, build.FeatureCount);
        Assert.All(build.Cells, c => Assert.True(File.Exists(c.Path)));
        Assert.Equal(".000", Path.GetExtension(build.Cells[0].Path));

        // DEPARE is S-57 object class 42.
        var document = S57DocumentReader.ReadFromFile(build.Cells[0].Path, null);
        Assert.Contains(document.FeatureRecords, f => (int)f.ObjectCode == 42);
    }

    [Fact]
    public void Write_RewritesOnlyTheCellsThatChanged()
    {
        using var folder = new TempFolder();
        var first = NisPreviewCells.Write(Source(("XX5TEST1.000", 10.0), ("XX5TEST2.000", 20.0)), folder.Path, IssueDate, TestContext.Current.CancellationToken);
        var unchangedTime = File.GetLastWriteTimeUtc(first.Cells[0].Path);

        var second = NisPreviewCells.Write(Source(("XX5TEST1.000", 10.0), ("XX5TEST2.000", 25.0)), folder.Path, IssueDate, TestContext.Current.CancellationToken);

        Assert.Equal([first.Cells[1].Path], second.Changed);
        Assert.Equal(unchangedTime, File.GetLastWriteTimeUtc(first.Cells[0].Path));
    }

    [Fact]
    public void Write_RemovesTheCellOfASourceCellThatIsGone()
    {
        using var folder = new TempFolder();
        var first = NisPreviewCells.Write(Source(("XX5TEST1.000", 10.0), ("XX5TEST2.000", 20.0)), folder.Path, IssueDate, TestContext.Current.CancellationToken);

        var second = NisPreviewCells.Write(Source(("XX5TEST1.000", 10.0)), folder.Path, IssueDate, TestContext.Current.CancellationToken);

        Assert.Equal([first.Cells[1].Path], second.Removed);
        Assert.False(File.Exists(first.Cells[1].Path));
        Assert.Single(second.Cells);
    }

    [Fact]
    public void FolderName_IsStableAndDiffersByKey()
    {
        Assert.Equal(NisPreviewCells.FolderName("a|sde.DEFAULT"), NisPreviewCells.FolderName("a|sde.DEFAULT"));
        Assert.NotEqual(NisPreviewCells.FolderName("a|sde.DEFAULT"), NisPreviewCells.FolderName("a|edits"));
        Assert.Equal(16, NisPreviewCells.FolderName("a").Length);
    }

    [Fact]
    public void Write_TranslatesEsrisTutorialNisFromRowsLikeTheFileSource()
    {
        var path = TutorialNis();

        // Re-create every feature through NisRows, as the Pro source does, and
        // check the cells match the ones the file source's features give.
        var file = FileGdbNisSource.Open(path);
        var features = file.GetFeatures(new NisQuery { IncludeDeleted = true }).ToList();
        var viaRows = features.Select(f => NisRows.CreateFeature(
            f.FeatureClass,
            f.ObjectId,
            f.Attributes.Select(a => new KeyValuePair<string, object?>(a.Key, a.Value)),
            new Dictionary<int, string>(),
            f.Geometry) is var row
                ? new NisFeature
                {
                    FeatureClass = row.FeatureClass,
                    ObjectClass = f.ObjectClass,
                    ObjectId = row.ObjectId,
                    LongName = row.LongName,
                    DatasetName = row.DatasetName,
                    CompilationScale = row.CompilationScale,
                    IsDeleted = row.IsDeleted,
                    Geometry = row.Geometry,
                    Attributes = row.Attributes,
                }
                : f).ToList();

        Assert.Equal(features.Select(f => (f.LongName, f.DatasetName, f.CompilationScale, f.IsDeleted)), viaRows.Select(f => (f.LongName, f.DatasetName, f.CompilationScale, f.IsDeleted)));

        using var expected = new TempFolder();
        using var actual = new TempFolder();
        var fromFile = NisPreviewCells.Write(file, expected.Path, IssueDate, TestContext.Current.CancellationToken);
        var fromRows = NisPreviewCells.Write(new InMemoryNisSource(viaRows, file.GetRelationships()), actual.Path, IssueDate, TestContext.Current.CancellationToken);

        Assert.Equal(["US5CA98M.005", "US5NY1DM.010"], fromRows.Cells.Select(c => c.DatasetName));
        Assert.Equal(
            fromFile.Cells.Select(c => File.ReadAllBytes(c.Path)),
            fromRows.Cells.Select(c => File.ReadAllBytes(c.Path)));
    }

    private static InMemoryNisSource Source(params (string Cell, double Depth)[] cells)
        => new(cells.Select((c, i) => new NisFeature
        {
            FeatureClass = "DepthsA",
            ObjectClass = "DEPARE",
            ObjectId = i + 1,
            LongName = $"02260000{i + 1:D4}0001",
            DatasetName = c.Cell,
            CompilationScale = 20000,
            Geometry = Square(-120 + i, 39, 0.01),
            Attributes = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase) { ["DRVAL1"] = 0.0, ["DRVAL2"] = c.Depth },
        }));

    private static NisGeometry Square(double lon, double lat, double size)
        => new(NisGeometryKind.Area, [[
            new(lon, lat), new(lon, lat + size), new(lon + size, lat + size), new(lon + size, lat), new(lon, lat),
        ]]);

    // Esri's sample NIS, downloaded by EncDotNet.S100's
    // tools/nis-fixtures/fetch-tutorial-nis.sh (its tests' location).
    private static string TutorialNis()
    {
        var root = Environment.GetEnvironmentVariable("ENC_DOTNET_NIS_FIXTURES");
        if (string.IsNullOrEmpty(root))
        {
            root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".cache", "encdotnet-nis-fixtures");
        }

        var path = Path.Combine(root, "TUTORIAL_NIS.gdb");
        Assert.SkipUnless(Directory.Exists(path), $"Esri's sample NIS isn't at {path}. Run EncDotNet.S100's tools/nis-fixtures/fetch-tutorial-nis.sh to download it.");
        return path;
    }
}
