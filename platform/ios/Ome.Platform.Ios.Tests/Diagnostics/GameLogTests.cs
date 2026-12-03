using Ome.Platform.Ios.Diagnostics;

namespace Ome.Platform.Ios.Tests.Diagnostics;

/// <summary>
/// The engine's own running log: one file per launch, appended, at info by default, with the milestones a device report needs
/// (scan decision, script load, instruction, first text, resource failures, media fallback, flush) and a ceiling that keeps a
/// runaway loop from filling the container.
/// </summary>
public sealed class GameLogTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "gamelog-" + Guid.NewGuid().ToString("N"));

    public GameLogTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private DateTimeOffset _clock = new(2026, 12, 3, 18, 21, 7, TimeSpan.Zero);

    private GameLog Open(GameLogLevel level = GameLogLevel.Info, string? fallback = null) =>
        GameLog.Create(_root, level, fallbackDirectory: fallback, now: () => _clock);

    /// <summary>Reads the log while the writer still holds it open (the reader must allow sharing, as the Files app would).</summary>
    private static string ReadLog(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    private static string[] Lines(string path) => ReadLog(path).Split(Environment.NewLine);

    [Fact]
    public void TheFileNameIsTheLaunchStamp()
    {
        Assert.Equal("game-20261203-182107.log",
                     GameLog.FileNameFor(new DateTimeOffset(2026, 12, 3, 18, 21, 7, TimeSpan.Zero)));
    }

    [Fact]
    public void ASameSecondRestartAppendsInsteadOfTruncating()
    {
        string path;
        using (GameLog first = Open())
        {
            first.Info(GameLogComponent.Boot, "first launch");
            path = first.FilePath;
        }

        using (GameLog second = Open())
        {
            second.Info(GameLogComponent.Boot, "second launch");
            path = second.FilePath;
        }

        string[] lines = Lines(path);
        Assert.Contains(lines, line => line.Contains("first launch"));
        Assert.Contains(lines, line => line.Contains("second launch"));
    }

    [Fact]
    public void EveryMilestoneIsWrittenWithItsComponentTag()
    {
        using GameLog log = Open();

        log.Scan("/d/Documents/Games", 1, "/d/Documents/Games/arterial", "arterial", "shell-arg");
        log.ScriptLoaded("SC0000.BIN", 13_581);
        log.Opcode(0xFF7, 0x37410);
        log.FirstText(14, "……令人压抑的风在呼啸着。");
        log.ResourceFailed("EV001AA.AGF", "agf", "no record opens");
        log.MediaUnavailable("movie unavailable: DllNotFoundException (the game continues without the movie)");
        log.Flush(["godot.focusOut", "activation.suspending", "godot.paused"], 2);

        string text = ReadLog(log.FilePath);
        Assert.Contains("[scan] root=/d/Documents/Games games=1 chosen=/d/Documents/Games/arterial "
                        + "work=arterial source=shell-arg", text);
        Assert.Contains("[vm] script=SC0000.BIN loaded bytes=13581", text);
        Assert.Contains("[vm] exec opcode=0xff7 at=0x37410", text);
        Assert.Contains("[text] first-text chars=14 sentence=\"……令人压抑的风在呼啸着。\"", text);
        Assert.Contains("[res] open name=EV001AA.AGF fail kind=agf reason=no record opens", text);
        Assert.Contains("[media] movie unavailable:", text);
        Assert.Contains("[flush] sources=godot.focusOut,activation.suspending,godot.paused steps=2", text);
    }

    [Fact]
    public void TheNoGameLineSaysWhereItLookedAndWhereDocumentsCameFrom()
    {
        using GameLog log = Open();

        log.NoGame("games-missing", "/d/Documents/Games", "HOME");

        string text = ReadLog(log.FilePath);
        Assert.Contains("[scan] no-game reason=games-missing root=/d/Documents/Games games=0 source=scan "
                        + "documents=HOME", text);
    }

    [Fact]
    public void SuccessfulResourceReadsAreCountedRatherThanWritten()
    {
        using GameLog log = Open();
        for (int index = 0; index < 100; index++) log.ResourceOpened($"EV{index:000}AA.AGF", "agf");
        log.ResourceSummary();

        string text = ReadLog(log.FilePath);
        Assert.Equal(100, log.ResourcesOpened);
        Assert.DoesNotContain("open name=EV000AA", text);
        Assert.Contains("[res] opened=100 failed=0", text);
    }

    [Fact]
    public void DebugLinesAreDroppedAtInfoAndKeptAtDebug()
    {
        string infoPath;
        using (GameLog info = Open())
        {
            info.Debug(GameLogComponent.Vm, "step pc=0x10");
            info.Info(GameLogComponent.Vm, "script=SC0000.BIN loaded bytes=1");
            infoPath = info.FilePath;
        }

        // Both launches share this file name (one clock); read the info file's text before the debug run appends to it.
        string infoText = ReadLog(infoPath);
        string debugPath;
        using (GameLog debug = Open(GameLogLevel.Debug))
        {
            debug.Debug(GameLogComponent.Vm, "step pc=0x10");
            debugPath = debug.FilePath;
        }

        Assert.DoesNotContain("step pc=0x10", infoText);
        Assert.Contains("[vm] step pc=0x10", ReadLog(debugPath));
    }

    [Fact]
    public void TheRateCeilingDropsInsteadOfFlooding()
    {
        using GameLog log = Open();
        for (int index = 0; index < GameLog.MaxLinesPerSecond + 30; index++)
            log.Info(GameLogComponent.Vm, $"line {index}");

        Assert.True(log.Suppressed >= 30, $"suppressed {log.Suppressed}");
        Assert.True(Lines(log.FilePath).Length <= GameLog.MaxLinesPerSecond + 1);
    }

    [Fact]
    public void AnUnwritableFolderFallsBackToTheUserFolderOnce()
    {
        // A file where the folder should be: creating the directory fails on every platform, deterministically.
        string blocked = Path.Combine(_root, "blocked");
        File.WriteAllText(blocked, "not a directory");
        string fallback = Path.Combine(_root, "user-fallback");

        using GameLog log = GameLog.Create(blocked, fallbackDirectory: fallback, now: () => _clock);
        log.Info(GameLogComponent.Boot, "after fallback");

        Assert.True(log.FellBack);
        Assert.StartsWith(fallback, log.FilePath, StringComparison.Ordinal);
        string text = ReadLog(log.FilePath);
        Assert.Contains("fallback to user://OpenMaidLogs", text);
        Assert.Contains("after fallback", text);
    }

    [Theory]
    [InlineData("--trace-vm", GameLogLevel.Debug)]
    [InlineData("--log-level=debug", GameLogLevel.Debug)]
    [InlineData("--log-level", GameLogLevel.Debug)]
    [InlineData("--log-level=info", GameLogLevel.Info)]
    [InlineData("--game-root=/x", GameLogLevel.Info)]
    public void TheLevelSwitchIsReadFromTheCommandLine(string argument, GameLogLevel expected)
    {
        string[] args = argument == "--log-level" ? ["--log-level", "debug"] : [argument];
        Assert.Equal(expected, GameLog.LevelFrom(args));
    }

    [Fact]
    public void NoArgumentsMeansInfo()
    {
        Assert.Equal(GameLogLevel.Info, GameLog.LevelFrom(null));
        Assert.Equal(GameLogLevel.Info, GameLog.LevelFrom([]));
    }
}
