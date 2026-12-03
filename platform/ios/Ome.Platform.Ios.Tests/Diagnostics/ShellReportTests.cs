using System.Text.RegularExpressions;

namespace Ome.Platform.Ios.Tests.Diagnostics;

/// <summary>
/// The status report (#W188): the one-line summary keeps its fixed shape (the smoke asserts the same regex), the page
/// lines name every field, and a missing CJK font is visible in the summary rather than hidden.
/// </summary>
public sealed class ShellReportTests
{
    private static readonly Regex SummaryShape = new(
        @"^v\d+\.\d+\.\d+ shell \| [^|]+ \| \d+x\d+ \| Games: \d+ \| font=[^/|]+/(ok|missing-cjk) \| pages: \d+/\d+ ok$",
        RegexOptions.CultureInvariant);

    private static ShellFacts Facts(bool hasCjk = true, int games = 0) => new(
        Version: "v0.3.0",
        OsVersion: "iOS 27.2.1",
        LogicalSize: "1280x720",
        PixelSize: "2622x1206",
        SafeArea: "left=0 top=59 right=0 bottom=34",
        BundleId: "org.openmaid.ome",
        DocumentsPath: "/var/mobile/Documents",
        GamesPath: "/var/mobile/Documents/Games",
        GamesCount: games,
        Library: games == 0 ? [] : ["arterial · 可用"],
        FontFamily: "Noto Sans SC",
        FontSource: "res://Assets/fonts/NotoSansSC-Regular.otf",
        FontGlyphs: "6/6",
        FontHasCjk: hasCjk,
        PagesState: "4/4 ok",
        LogPath: "/var/mobile/Documents/OpenMaidLogs/shell-20261203-091500.log",
        LogBytes: 128);

    [Fact]
    public void TheSummaryHasTheFixedShape()
    {
        string summary = ShellReport.Summary(Facts());

        Assert.Equal("v0.3.0 shell | iOS 27.2.1 | 1280x720 | Games: 0 | font=Noto Sans SC/ok | pages: 4/4 ok", summary);
        Assert.Matches(SummaryShape, summary);
    }

    [Fact]
    public void AMissingCjkFontIsVisibleInTheSummary()
    {
        string summary = ShellReport.Summary(Facts(hasCjk: false));

        Assert.Contains("font=Noto Sans SC/missing-cjk", summary);
        Assert.Matches(SummaryShape, summary);
        Assert.Equal("missing-cjk", ShellReport.FontState(false));
        Assert.Equal("ok", ShellReport.FontState(true));
    }

    [Fact]
    public void ThePageLinesNameEveryField()
    {
        IReadOnlyList<string> lines = ShellReport.PageLines(Facts());

        foreach (string label in new[] { "version", "os", "screen", "safe-area", "bundle", "documents", "games", "font", "pages", "log" })
        {
            Assert.Contains(lines, line => line.StartsWith(label + " ", StringComparison.Ordinal));
        }

        Assert.Contains(lines, line => line.Contains("org.openmaid.ome", StringComparison.Ordinal));
        Assert.Contains(lines, line => line.Contains("268 bytes", StringComparison.Ordinal) || line.Contains("128 bytes", StringComparison.Ordinal));
        Assert.Contains(lines, line => line.Contains("glyphs 6/6", StringComparison.Ordinal));
    }

    [Fact]
    public void LibraryEntriesAreListedOnePerLine()
    {
        IReadOnlyList<string> lines = ShellReport.PageLines(Facts(games: 2) with
        {
            Library = ["arterial · 可用", "madou · 不可用：缺 SYS4INI.BIN"],
        });

        Assert.Contains(lines, line => line.Contains("2 entries", StringComparison.Ordinal));
        Assert.Contains("library    arterial · 可用", lines);
        Assert.Contains("library    madou · 不可用：缺 SYS4INI.BIN", lines);
    }

    [Fact]
    public void TheLogStartsWithTheSummary()
    {
        IReadOnlyList<string> lines = ShellReport.LogLines(Facts());

        Assert.Equal(ShellReport.Summary(Facts()), lines[0]);
        Assert.True(lines.Count >= 10);
        Assert.Contains(lines, line => line.StartsWith("log ", StringComparison.Ordinal));
    }
}
