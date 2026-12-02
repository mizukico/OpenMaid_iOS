namespace Ome.Platform.Ios.Tests;

/// <summary>
/// The font-coverage page needs two facts from the managed layer: the font's cmap and the game's character set.
/// These tests pin both against the real fonts and the real character list when this machine has them.
/// </summary>
public sealed class FontCoverageTests
{
    private static readonly string Fonts = Environment.GetEnvironmentVariable("OME_FONT_DIR")
        ?? @"D:\Open-work\bots\frontend2\artifacts\fonts";

    private static readonly string HanziList = Environment.GetEnvironmentVariable("OME_HANZI_LIST")
        ?? @"D:\Open-work\bots\frontend2\repo\internal\docs\ios\hanzi-3656.txt";

    [Fact]
    public void ParseListKeepsOrderAndDropsDuplicatesAndWhitespace()
    {
        IReadOnlyList<string> list = HanziCoverage.ParseList("这 这\n么\t么\r\n说");

        Assert.Equal(["这", "么", "说"], list);
    }

    [Fact]
    public void MeasureReportsMissingCharactersAndCounts()
    {
        FontCoverageReport report = HanziCoverage.Measure("stub", ["这", "么", "说"], ch => ch != '么');

        Assert.Equal(3, report.Total);
        Assert.Equal(2, report.Covered);
        Assert.Equal(["么"], report.Missing);
        Assert.Equal(1, report.MissingCount);
        Assert.Equal(2.0 / 3.0, report.Coverage, 6);
    }

    [Fact]
    public void AgeExtendCoversTwoThirdsOfTheGameCharacters()
    {
        if (!File.Exists(HanziList) || !File.Exists(Path.Combine(Fonts, "AGE-EXTEND.disk.ttf")))
        {
            return;
        }

        IReadOnlyList<string> characters = HanziCoverage.ParseList(File.ReadAllText(HanziList));
        IReadOnlySet<int> cmap = FontCmap.CodePoints(File.ReadAllBytes(Path.Combine(Fonts, "AGE-EXTEND.disk.ttf")));
        FontCoverageReport report = HanziCoverage.Measure("AGE Extend", characters, cmap);

        Assert.Equal(3_656, report.Total);
        Assert.Equal(15_067, cmap.Count);
        Assert.Equal(2_651, report.Covered);
        Assert.Equal(1_005, report.MissingCount);
        Assert.Equal("这", report.Missing[0]);
    }

    [Fact]
    public void NotoSansScCoversEveryGameCharacter()
    {
        if (!File.Exists(HanziList) || !File.Exists(Path.Combine(Fonts, "NotoSansSC-Regular.otf")))
        {
            return;
        }

        IReadOnlyList<string> characters = HanziCoverage.ParseList(File.ReadAllText(HanziList));
        IReadOnlySet<int> cmap = FontCmap.CodePoints(File.ReadAllBytes(Path.Combine(Fonts, "NotoSansSC-Regular.otf")));
        FontCoverageReport report = HanziCoverage.Measure("Noto Sans SC", characters, cmap);

        Assert.Equal(3_656, report.Total);
        Assert.Equal(3_656, report.Covered);
        Assert.Empty(report.Missing);
        Assert.Equal(1.0, report.Coverage, 6);
    }
}
