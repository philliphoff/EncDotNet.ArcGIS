using EncDotNet.SoundCharts.Nis;

namespace EncDotNet.SoundCharts.Tests.Nis;

public sealed class NisPreviewNamesTests
{
    [Fact]
    public void Key_WithoutVersion_IsTheConnection()
        => Assert.Equal(@"DATABASE=C:\data\TUTORIAL_NIS.gdb", NisPreviewNames.Key(@"DATABASE=C:\data\TUTORIAL_NIS.gdb", null));

    [Fact]
    public void Key_WithVersion_AppendsIt()
        => Assert.Equal("DATABASE=nis.geodatabase|sde.DEFAULT", NisPreviewNames.Key("DATABASE=nis.geodatabase", "sde.DEFAULT"));

    [Theory]
    [InlineData(@"DATABASE=C:\data\TUTORIAL_NIS.gdb", "TUTORIAL_NIS")]
    [InlineData(@"DATABASE=C:\data\TUTORIAL_NIS.gdb\", "TUTORIAL_NIS")]
    [InlineData("DATABASE=/data/nis.gdb", "nis")]
    [InlineData(@"AUTHENTICATION_MODE=OSA;DATABASE=C:\data\Mobile NIS.geodatabase", "Mobile NIS")]
    [InlineData("SERVER=db;INSTANCE=sde:postgresql:db;DBCLIENT=postgresql;DATABASE=production;USER=nis", "production")]
    [InlineData("SERVER=db;INSTANCE=sde:oracle:db;USER=nis", "sde:oracle:db")]
    [InlineData("something else", "something else")]
    public void DisplayName_NamesTheGeodatabase(string connection, string expected)
        => Assert.Equal(expected, NisPreviewNames.DisplayName(NisPreviewNames.Key(connection, null)));

    [Fact]
    public void DisplayName_WithVersion_AddsIt()
        => Assert.Equal(
            "production (nis.Edits)",
            NisPreviewNames.DisplayName(NisPreviewNames.Key("INSTANCE=sde:postgresql:db;DATABASE=production", "nis.Edits")));
}
