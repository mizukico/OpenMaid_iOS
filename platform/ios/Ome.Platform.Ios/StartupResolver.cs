namespace Ome.Platform.Ios;

/// <summary>How a launch's startup resolution ended: start the engine, stay on a "no game data" screen, or fail loudly.</summary>
public enum StartupOutcome
{
    /// <summary>The engine may start on <see cref="StartupDecision.Arguments"/>.</summary>
    Start,

    /// <summary>No game data is installed. This is a first-run state, not a failure: the app must stay on screen and say what to
    /// import.</summary>
    NoGame,

    /// <summary>A genuine failure (several games and no choice, an unexpected exception). The engine must not start, and the
    /// reason must be shown.</summary>
    Failed,
}

/// <summary>
/// What the host's startup resolution decided, with the sentence to show and the line to log.
/// </summary>
/// <param name="Outcome">Start / NoGame / Failed.</param>
/// <param name="Arguments"><c>--game-root</c> and <c>--data-root</c> when the outcome is <see cref="StartupOutcome.Start"/>.</param>
/// <param name="Message">One sentence for the screen (the guidance text for <see cref="StartupOutcome.NoGame"/>).</param>
/// <param name="Detail">The machine-readable reason: <c>games-missing</c>, <c>game-incomplete</c>, or an exception type.</param>
/// <param name="LogLine">The line the app log gets, without the log's own prefix.</param>
public readonly record struct StartupDecision(
    StartupOutcome Outcome,
    IReadOnlyList<string> Arguments,
    string Message,
    string Detail,
    string LogLine)
{
    /// <summary>Whether the engine may start.</summary>
    public bool CanStart => Outcome == StartupOutcome.Start;
}

/// <summary>
/// The facts a startup decision is made from: the sandbox's games folder and what is in it. Pure data, so the decision is
/// testable without a device or a filesystem.
/// </summary>
/// <param name="GamesFolder">The folder game data is imported into (<c>&lt;Documents&gt;/Games</c>).</param>
/// <param name="GamesFolderExists">Whether that folder is there at all (a fresh install has none).</param>
/// <param name="InstalledGames">The subdirectories found in it, by name.</param>
/// <param name="RequestedGame">The game id the caller named (<c>--game</c> or the game library), or null.</param>
/// <param name="CatalogPresent">Whether the chosen game's folder holds its catalog (<c>SYS4INI.BIN</c>).</param>
/// <param name="GameId">The game id that was resolved, when one was.</param>
/// <param name="GameRoot">That game's install folder.</param>
/// <param name="DataRoot">That game's profile root (the layout's <c>Saves/&lt;id&gt;</c> path).</param>
/// <param name="Work">The work read off <c>SYSTEM4.BIN</c>'s magic (<c>arterial</c>/<c>madou</c>), when one was detected.</param>
/// <param name="Failure">An unexpected exception's message, when the host hit one while gathering the facts.</param>
/// <param name="FailureType">That exception's type name.</param>
public readonly record struct StartupFacts(
    string GamesFolder,
    bool GamesFolderExists,
    IReadOnlyList<string> InstalledGames,
    string? RequestedGame,
    bool CatalogPresent,
    string? GameId,
    string GameRoot,
    string DataRoot,
    string? Work = null,
    string? Failure = null,
    string? FailureType = null);

/// <summary>
/// Turns the startup facts into one of the three outcomes, with the wording the port already fixed and a log line whose
/// tokens a report can grep. Never throws: "no data" is a normal first run, and an abort before the UI is the bug this
/// exists to prevent (audit #W152 H1).
/// </summary>
/// <remarks>
/// <para>
/// <b>The three paths.</b> <see cref="StartupOutcome.NoGame"/> means the games folder is missing, or the chosen game's folder
/// has no catalog — both are "the user has not imported the data yet", and the screen shows where to put it (923 files,
/// ≈5.08 GiB, flat, into <c>&lt;Documents&gt;/Games/arterial/</c>). <see cref="StartupOutcome.Failed"/> is for anything else:
/// several games with no choice, or an exception the host could not classify. Nothing is swallowed: both non-start outcomes
/// carry a sentence and a detail.
/// </para>
/// <para>
/// <b>Log tokens.</b> <c>no-game reason=games-missing expected=…</c>, <c>no-game reason=game-incomplete expected=… missing=…</c>,
/// <c>failed reason=… detail=…</c>. A device report greps <c>no-game</c> to tell "the data is not there" from "the engine is
/// broken".
/// </para>
/// </remarks>
public static class StartupResolver
{
    /// <summary>The catalog file that marks a complete install.</summary>
    public const string CatalogName = IosLaunchPlan.CatalogName;

    /// <summary>The guidance sentence, the same one the game library shows when it finds no data.</summary>
    /// <param name="gamesFolder">The folder the data must be put into.</param>
    public static string NoGameMessage(string gamesFolder) =>
        "还没有导入游戏数据。\n"
        + $"把数据平铺放到：{Path.Combine(gamesFolder, "arterial")}/\n"
        + "（不要建子目录，文件直接平铺；共 923 个文件、约 5.08 GiB）\n"
        + "至少要有：SYSTEM4.BIN、SYS4INI.BIN、DATA1~6.ALF，以及 APPEND0N.AAI 与同名 .ALF。\n"
        + "放好后重新打开应用即可。";

    /// <summary>Decides what startup should do.</summary>
    /// <param name="facts">What the host observed.</param>
    /// <returns>The decision; never throws for a missing game.</returns>
    public static StartupDecision Decide(in StartupFacts facts)
    {
        if (facts.Failure is { Length: > 0 } failure)
        {
            return new StartupDecision(
                StartupOutcome.Failed, [],
                $"启动失败：{failure}",
                facts.FailureType ?? "Exception",
                $"failed reason={failure.ReplaceLineEndings(" ")} detail={facts.FailureType ?? "<none>"}");
        }

        if (!facts.GamesFolderExists || facts.InstalledGames.Count == 0)
        {
            return new StartupDecision(
                StartupOutcome.NoGame, [],
                NoGameMessage(facts.GamesFolder),
                "games-missing",
                $"no-game reason=games-missing expected={Path.Combine(facts.GamesFolder, "arterial")}");
        }

        if (facts.RequestedGame is null && facts.InstalledGames.Count > 1)
        {
            return new StartupDecision(
                StartupOutcome.Failed, [],
                $"启动失败：「{facts.GamesFolder}」里有 {facts.InstalledGames.Count} 个游戏，请指定一个："
                + string.Join("、", facts.InstalledGames),
                "ambiguous-game",
                $"failed reason=ambiguous-game games={string.Join(",", facts.InstalledGames)}");
        }

        if (!facts.CatalogPresent || facts.GameId is null)
        {
            return new StartupDecision(
                StartupOutcome.NoGame, [],
                NoGameMessage(facts.GamesFolder),
                "game-incomplete",
                $"no-game reason=game-incomplete expected={facts.GameRoot} missing={CatalogName}");
        }

        IReadOnlyList<string> arguments =
        [
            IosLaunchPlan.GameRootOption, facts.GameRoot,
            IosLaunchPlan.DataRootOption, facts.DataRoot,
        ];
        return new StartupDecision(
            StartupOutcome.Start, arguments,
            $"引擎已启动：{facts.GameId}",
            "start",
            $"start game={facts.GameId} work={facts.Work ?? "unknown"} root={facts.GameRoot}");
    }
}
