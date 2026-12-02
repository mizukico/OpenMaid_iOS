namespace Ome.Platform.Ios.Tests;

/// <summary>
/// Multi-work identity (#W125): the validator recognises each registered work from its own <c>SYSTEM4.BIN</c> bytes,
/// still refuses unknown magics, and refuses a directory that mixes two works' data.
/// </summary>
public sealed class GameTitlesTests
{
    private static readonly string ArterialData = Environment.GetEnvironmentVariable("OME_GAME_DATA") ?? @"F:\download\CKDDM";

    private static readonly string MadouData = Environment.GetEnvironmentVariable("OME_MADOU_DATA") ?? @"F:\download\MDQK";

    [Fact]
    public void RegisteredWorksCarryTheirOwnIdentity()
    {
        GameTitle arterial = GameTitles.ByKey(GameTitles.Arterial)!;
        GameTitle madou = GameTitles.ByKey(GameTitles.Madou)!;

        Assert.Equal(14_400, arterial.System4Bytes);
        Assert.Equal("S4IC438 ", arterial.IndexSignature);
        Assert.Equal(14_812, madou.System4Bytes);
        Assert.Equal("S4IC443 ", madou.IndexSignature);
        // The 8th byte tells them apart: arterial has 0x0b, madou a space.
        Assert.Equal(0x0b, arterial.System4Magic[8]);
        Assert.Equal(0x20, madou.System4Magic[7]);

        Assert.Equal(GameTitles.Arterial, GameTitles.Detect(arterial.System4Magic)!.Key);
        Assert.Equal(GameTitles.Madou, GameTitles.Detect(madou.System4Magic)!.Key);
        Assert.Null(GameTitles.Detect([0x53, 0x59, 0x53, 0x39, 0x39, 0x39, 0x39, 0x20]));
    }

    [Fact]
    public void MadouDirectoryIsRecognisedAndPassesItsOwnChecks()
    {
        if (!Directory.Exists(MadouData))
        {
            return;
        }

        GameDataValidationResult result = GameDataValidator.Validate(MadouData);

        Assert.Equal(GameTitles.Madou, result.TitleKey);
        Assert.True(result.Ok, string.Join("; ", result.Failed.Select(c => $"{c.Id}: {c.Detail}")));
        // Madou has six DATA archives and one APPEND layer, so 26 checks vs arterial's 38 (4 append layers).
        Assert.Equal(26, result.Checks.Count);
        Assert.Equal("S4IC", result.Fingerprint.Sys4IniSignature);   // the family; the work itself is TitleKey
    }

    [Fact]
    public void ArterialStillPassesAfterMultiWorkDetection()
    {
        if (!Directory.Exists(ArterialData))
        {
            return;
        }

        GameDataValidationResult result = GameDataValidator.Validate(ArterialData);

        Assert.Equal(GameTitles.Arterial, result.TitleKey);
        Assert.True(result.Ok);
        Assert.Equal(38, result.Checks.Count);
    }

    [Fact]
    public void MixedWorksAreRefusedWithAClearReason()
    {
        if (!Directory.Exists(MadouData) || !Directory.Exists(ArterialData))
        {
            return;
        }

        string root = Path.Combine(Path.GetTempPath(), "ome-mixed-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            // Identity says madou, but the index is arterial's: two works' data in one directory.
            File.Copy(Path.Combine(MadouData, "SYSTEM4.BIN"), Path.Combine(root, "SYSTEM4.BIN"));
            File.Copy(Path.Combine(ArterialData, "SYS4INI.BIN"), Path.Combine(root, "SYS4INI.BIN"));

            GameDataValidationResult result = GameDataValidator.Validate(root);

            Assert.False(result.Ok);
            Assert.Equal(GameTitles.Madou, result.TitleKey);      // identity itself is clear
            GameDataCheck parses = Assert.Single(result.Failed, c => c.Id == "index.sys4ini.parses");
            Assert.Contains("混放", parses.Detail);
            Assert.Contains(result.Notes, n => n.Contains("混放", StringComparison.Ordinal));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void LibraryEntryCarriesTheWorkKeyAsItsId()
    {
        if (!Directory.Exists(MadouData))
        {
            return;
        }

        string documents = Path.Combine(Path.GetTempPath(), "ome-title-" + Guid.NewGuid().ToString("N"));
        string game = Path.Combine(documents, "Games", "some-folder");
        Directory.CreateDirectory(game);
        try
        {
            File.Copy(Path.Combine(MadouData, "SYSTEM4.BIN"), Path.Combine(game, "SYSTEM4.BIN"));

            IReadOnlyList<GameLibraryEntry> entries = GameLibrary.ScanDocuments(documents);

            GameLibraryEntry entry = Assert.Single(entries);
            Assert.Equal(GameTitles.Madou, entry.Id);            // the work key, not the folder name
            Assert.Equal(GameTitles.Madou, entry.TitleKey);
            Assert.Equal("some-folder", Path.GetFileName(entry.Directory));
        }
        finally
        {
            Directory.Delete(documents, recursive: true);
        }
    }
}
