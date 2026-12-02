using System.Text.RegularExpressions;
using Ome.Platform.Ios.Diagnostics;

namespace Ome.Platform.Ios.Tests.Diagnostics;

/// <summary>One sandbox laid out like the device's, with a fixed build stamp so lines can be compared exactly.</summary>
public sealed class DiagnosticsFixture : IDisposable
{
    public static readonly DateTimeOffset BuiltAt = new(2026, 12, 5, 4, 10, 22, TimeSpan.Zero);

    public DiagnosticsFixture()
    {
        Container = new TestContainer();
        Stamp = new BuildStamp
        {
            Commit = "1a2b3c4",
            BuiltAtUtc = BuiltAt,
            Channel = "ci",
            DataVersion = "SYS4438/v2.00/APPEND01-03",
        };
        Options = new DiagnosticsOptions
        {
            MaxFrames = 3,
            MaxLogBytes = 256 * 1024,
            LogGenerations = 4,
            MaxBundleBytes = 2 * 1024 * 1024,
            SceneLines = 5,
            SceneSamplesEvery = 5,
        };
    }

    public TestContainer Container { get; }
    public IosSandboxLayout Layout => Container.Layout;
    public BuildStamp Stamp { get; }
    public DiagnosticsOptions Options { get; }

    public DiagnosticsSession Session()
    {
        DiagnosticsSession session = DiagnosticsSession.Create(Layout, Options, Stamp);
        session.Start();
        return session;
    }

    public void Dispose() => Container.Dispose();
}

public sealed class BuildStampTests
{
    [Fact]
    public void StampValueMatchesTheContractsShape()
    {
        var stamp = new BuildStamp
        {
            Commit = "1a2b3c4",
            BuiltAtUtc = new DateTimeOffset(2026, 12, 5, 4, 10, 22, TimeSpan.Zero),
            Channel = "ci",
        };

        Assert.Equal("20261205-1a2b3c4+ci@2026-12-05T04:10:22Z", stamp.StampValue);
        Assert.Matches(new Regex(@"^build=\d{8}-[0-9a-f]{7,12}\+[a-z]+\@\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}Z$"),
                       stamp.BuildLine);
    }

    [Fact]
    public void FileTextIsTheContractsTwoLines()
    {
        var stamp = new BuildStamp
        {
            Commit = "1a2b3c4",
            BuiltAtUtc = new DateTimeOffset(2026, 12, 5, 4, 10, 22, TimeSpan.Zero),
            Channel = "ci",
            DataVersion = "SYS4438/v2.00/APPEND01-03",
        };

        Assert.Equal("build=20261205-1a2b3c4+ci@2026-12-05T04:10:22Z\ndata=SYS4438/v2.00/APPEND01-03\n",
                     stamp.ToFileText());
    }

    [Fact]
    public void TheBuildEmbedsAStampTheAppCanQuoteWithoutReflection()
    {
        // The project's target writes build-stamp.txt and embeds it; a missing resource would make every report say
        // "unknown", which is exactly what this test exists to prevent.
        Assert.Contains(BuildStamp.ResourceName, typeof(BuildStamp).Assembly.GetManifestResourceNames());

        BuildStamp stamp = BuildStamp.FromBuild();
        Assert.False(string.IsNullOrWhiteSpace(stamp.Commit));
        Assert.False(string.IsNullOrWhiteSpace(stamp.Channel));
        Assert.True(stamp.BuiltAtUtc > new DateTimeOffset(2020, 1, 1, 0, 0, 0, TimeSpan.Zero));
    }
}

public sealed class SceneJournalTests
{
    [Fact]
    public void LineIsTheContractsShape()
    {
        var scene = new SceneSnapshot("SC3050", "adv", "3", "$3$SC3050.BIN");
        var at = new DateTimeOffset(2026, 12, 5, 4, 12, 1, TimeSpan.Zero);

        Assert.Equal("2026-12-05T04:12:01Z scene=SC3050 mode=adv chapter=3 script=$3$SC3050.BIN",
                     scene.ToLine(at));
    }

    [Fact]
    public void TheScriptKeepsItsOverlayPrefix()
    {
        // The whole point of the field: the user's report must name the file that was really loaded.
        SceneSnapshot scene = SceneSnapshot.FromScript("$4$SC3050.BIN", "battle", "4");

        Assert.Equal("$4$SC3050.BIN", scene.Script);
        Assert.Equal("SC3050", scene.Id);
        Assert.Equal("battle", scene.Mode);
        Assert.Equal("4", scene.Chapter);
    }

    [Fact]
    public void ChapterIsOmittedWhenUnknown()
    {
        var at = new DateTimeOffset(2026, 12, 5, 4, 12, 1, TimeSpan.Zero);
        var scene = new SceneSnapshot("BTL-0042", "battle", null, "BTL-0042.BIN");

        Assert.Equal("2026-12-05T04:12:01Z scene=BTL-0042 mode=battle script=BTL-0042.BIN",
                     scene.ToLine(at));
    }

    [Fact]
    public void JournalKeepsTheNewestLinesOnly()
    {
        using var fixture = new DiagnosticsFixture();
        var journal = new SceneJournal(Path.Combine(fixture.Container.Home, "journal"), capacity: 3);

        for (int index = 1; index <= 5; index++)
            journal.Record(new SceneSnapshot($"SC{index:0000}", "adv", null, $"SC{index:0000}.BIN"),
                           new DateTimeOffset(2026, 12, 5, 4, 0, index, TimeSpan.Zero));

        IReadOnlyList<string> lines = journal.ReadLines();
        Assert.Equal(3, lines.Count);
        Assert.Contains("scene=SC0003", lines[0], StringComparison.Ordinal);
        Assert.Contains("scene=SC0005", lines[2], StringComparison.Ordinal);
        // What is on disk is what a user will send us.
        Assert.Equal(3, File.ReadAllLines(journal.FilePath).Length);
        Assert.Equal("SC0005", journal.Current?.Id);
    }

    [Fact]
    public void AnEmptyScriptIsRefused()
        => Assert.ThrowsAny<ArgumentException>(() => new SceneSnapshot("SC3050", "adv", "3", " ").Validate());
}
