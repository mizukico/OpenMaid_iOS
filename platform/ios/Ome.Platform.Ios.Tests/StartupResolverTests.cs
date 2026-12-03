using Ome.Platform.Ios;

namespace Ome.Platform.Ios.Tests;

/// <summary>
/// The startup decision: a fresh install with no data must land on a guidance screen, not abort (#W152 H1); a folder that is
/// there but incomplete says what is missing; a complete install starts the engine; anything else fails with a reason and is
/// never swallowed.
/// </summary>
public sealed class StartupResolverTests
{
    private const string Games = "/data/Documents/Games";

    private static StartupFacts Facts(
        bool gamesFolderExists = true,
        string[]? installed = null,
        string? requested = null,
        bool catalogPresent = true,
        string? gameId = "arterial",
        string? failure = null,
        string? failureType = null) =>
        new(Games, gamesFolderExists, installed ?? (gameId is null ? [] : [gameId]), requested, catalogPresent,
            gameId, $"{Games}/{gameId}", $"/data/Documents/Saves/{gameId}",
            Work: gameId is null ? null : "arterial", Failure: failure, FailureType: failureType);

    [Fact]
    public void NoGamesFolderIsANoGameScreenRatherThanAThrow()
    {
        StartupDecision decision = StartupResolver.Decide(Facts(gamesFolderExists: false, gameId: null));

        Assert.Equal(StartupOutcome.NoGame, decision.Outcome);
        Assert.False(decision.CanStart);
        Assert.Empty(decision.Arguments);
        Assert.Equal("games-missing", decision.Detail);
        Assert.Equal($"no-game reason=games-missing expected={Games}", decision.LogLine);
        Assert.Contains("还没有导入游戏数据", decision.Message);
        Assert.Contains(Games, decision.Message);
        // The guidance no longer names one folder: any folder name is accepted, and a nested one is found too.
        Assert.DoesNotContain(Path.Combine(Games, "arterial"), decision.Message);
        Assert.Contains("文件夹名随意", decision.Message);
        Assert.Contains("最多两层", decision.Message);
    }

    [Fact]
    public void AnIncompleteGameFolderSaysWhatIsMissing()
    {
        StartupDecision decision = StartupResolver.Decide(Facts(installed: ["arterial"], catalogPresent: false));

        Assert.Equal(StartupOutcome.NoGame, decision.Outcome);
        Assert.Equal("game-incomplete", decision.Detail);
        Assert.Equal($"no-game reason=game-incomplete expected={Games}/arterial missing=SYS4INI.BIN", decision.LogLine);
        Assert.Contains("还没有导入游戏数据", decision.Message);
    }

    [Fact]
    public void ACompleteInstallStartsTheEngineOnBothRoots()
    {
        StartupDecision decision = StartupResolver.Decide(Facts(installed: ["arterial"], catalogPresent: true));

        Assert.Equal(StartupOutcome.Start, decision.Outcome);
        Assert.True(decision.CanStart);
        Assert.Equal(["--game-root", "/data/Documents/Games/arterial",
                      "--data-root", "/data/Documents/Saves/arterial"], decision.Arguments);
        Assert.Equal("start game=arterial work=arterial root=/data/Documents/Games/arterial", decision.LogLine);
    }

    [Fact]
    public void AnUnexpectedFailureIsReportedAndTheEngineDoesNotStart()
    {
        StartupDecision decision = StartupResolver.Decide(
            Facts(failure: "the container could not be read", failureType: "UnauthorizedAccessException"));

        Assert.Equal(StartupOutcome.Failed, decision.Outcome);
        Assert.False(decision.CanStart);
        Assert.Equal("UnauthorizedAccessException", decision.Detail);
        Assert.Contains("启动失败：the container could not be read", decision.Message);
        Assert.Equal("failed reason=the container could not be read detail=UnauthorizedAccessException", decision.LogLine);
    }

    [Fact]
    public void SeveralGamesWithoutAChoiceIsAFailureNamingThem()
    {
        StartupDecision decision = StartupResolver.Decide(Facts(installed: ["arterial", "mdqk"], gameId: null));

        Assert.Equal(StartupOutcome.Failed, decision.Outcome);
        Assert.Equal("ambiguous-game", decision.Detail);
        Assert.Contains("arterial", decision.Message);
        Assert.Contains("mdqk", decision.Message);
        Assert.Equal("failed reason=ambiguous-game games=arterial,mdqk", decision.LogLine);
    }

    [Fact]
    public void NamingOneOfSeveralGamesStartsIt()
    {
        StartupDecision decision = StartupResolver.Decide(
            Facts(installed: ["arterial", "mdqk"], requested: "mdqk", gameId: "mdqk"));

        Assert.Equal(StartupOutcome.Start, decision.Outcome);
        Assert.Contains("--game-root", decision.Arguments);
        Assert.Contains("/data/Documents/Games/mdqk", decision.Arguments);
    }

    [Fact]
    public void TheThreeOutcomesAreDistinctSoTheCallerCanBranch()
    {
        Assert.NotEqual(StartupOutcome.NoGame, StartupOutcome.Failed);
        Assert.True(StartupResolver.Decide(Facts()).CanStart);
        Assert.False(StartupResolver.Decide(Facts(catalogPresent: false)).CanStart);
        Assert.False(StartupResolver.Decide(Facts(gamesFolderExists: false, gameId: null)).CanStart);
    }
}
