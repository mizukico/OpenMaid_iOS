using Ome.Platform.Ios.Media;

namespace Ome.Platform.Ios.Tests;

/// <summary>
/// The work → picture-budget mapping (#W131): each registered work brings its own largest-picture limits, an unknown
/// identity keeps the stricter default, and the library row shows the work's name instead of only the directory id.
/// </summary>
public sealed class GameTitleProfileTests
{
    private static readonly string ArterialData = Environment.GetEnvironmentVariable("OME_GAME_DATA") ?? @"F:\download\CKDDM";

    private static readonly string MadouData = Environment.GetEnvironmentVariable("OME_MADOU_DATA") ?? @"F:\download\MDQK";

    private static GameLibraryEntry Entry(string id, string titleKey) =>
        new(id, Path.Combine(Path.GetTempPath(), id), true, GameDataFingerprint.Empty, [], string.Empty, titleKey);

    [Fact]
    public void EachWorkGetsItsOwnPictureLimits()
    {
        ImageProfile arterial = GameTitleProfile.ForTitle(GameTitles.ByKey(GameTitles.Arterial));
        ImageProfile madou = GameTitleProfile.ForTitle(GameTitles.ByKey(GameTitles.Madou));

        Assert.Equal(2_359_296, arterial.MaxPixels);
        Assert.Equal(2048, arterial.MaxLongEdge);
        Assert.Equal(4_000_000, madou.MaxPixels);
        Assert.Equal(2080, madou.MaxLongEdge);
    }

    [Fact]
    public void AnUnknownIdentityKeepsTheStricterDefault()
    {
        Assert.Same(ImageProfile.Default, GameTitleProfile.ForTitle(null));
        Assert.Same(ImageProfile.Default, GameTitleProfile.ForEntry(Entry("test1", string.Empty)));
        Assert.Same(ImageProfile.Default, GameTitleProfile.ForEntry(Entry("whatever", "no-such-work")));
    }

    [Fact]
    public void TheEntrysTitleKeySelectsTheProfile()
    {
        Assert.Same(ImageProfile.Arterial, GameTitleProfile.ForEntry(Entry("arterial", GameTitles.Arterial)));
        Assert.Same(ImageProfile.Madou, GameTitleProfile.ForEntry(Entry("madou", GameTitles.Madou)));
    }

    [Fact]
    public void LibraryRowsShowTheWorkDisplayName()
    {
        Assert.Equal("创刻的脉动（SYS4438）", GameTitleProfile.DisplayName(Entry("arterial", GameTitles.Arterial)));
        Assert.Equal("魔导巧壳（SYS4443）", GameTitleProfile.DisplayName(Entry("madou", GameTitles.Madou)));
        // A directory whose bytes matched no work still has to be nameable: it keeps its id.
        Assert.Equal("test1", GameTitleProfile.DisplayName(Entry("test1", string.Empty)));
    }

    [Fact]
    public void ApplyingAnEntrySetsTheProcessWideBudget()
    {
        ImageProfile previous = ImageBudget.DefaultProfile;
        try
        {
            ImageProfile applied = GameTitleProfile.Apply(Entry("madou", GameTitles.Madou));

            Assert.Same(ImageProfile.Madou, applied);
            Assert.Same(ImageProfile.Madou, ImageBudget.DefaultProfile);
            // 2000×2000 is exactly the madou threshold, so it is decoded unchanged under the applied profile.
            ImagePlan plan = ImageBudget.Plan(2000, 2000);
            Assert.Equal(1.0, plan.Scale);
        }
        finally
        {
            ImageBudget.DefaultProfile = previous;
        }
    }

    [Fact]
    public void DetectFromRootReadsTheRealIdentity()
    {
        if (Directory.Exists(ArterialData))
        {
            Assert.Equal(GameTitles.Arterial, GameTitleProfile.DetectFromRoot(ArterialData)?.Key);
            Assert.Same(ImageProfile.Arterial, GameTitleProfile.ForRoot(ArterialData));
        }

        if (Directory.Exists(MadouData))
        {
            Assert.Equal(GameTitles.Madou, GameTitleProfile.DetectFromRoot(MadouData)?.Key);
            Assert.Same(ImageProfile.Madou, GameTitleProfile.ForRoot(MadouData));
        }
    }

    [Fact]
    public void AMissingOrUnknownRootFallsBackToTheDefault()
    {
        string empty = Path.Combine(Path.GetTempPath(), "ome-profile-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(empty);
        try
        {
            Assert.Null(GameTitleProfile.DetectFromRoot(empty));
            Assert.Same(ImageProfile.Default, GameTitleProfile.ForRoot(empty));
        }
        finally
        {
            Directory.Delete(empty, recursive: true);
        }
    }
}
