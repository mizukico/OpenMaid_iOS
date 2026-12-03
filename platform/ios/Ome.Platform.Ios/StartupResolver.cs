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
/// What the host's startup resolution decided, with the sentence to show, the line to log, and where the answer came from.
/// </summary>
/// <param name="Outcome">Start / NoGame / Failed.</param>
/// <param name="Arguments"><c>--game-root</c> and <c>--data-root</c> when the outcome is <see cref="StartupOutcome.Start"/>.</param>
/// <param name="Message">One sentence for the screen (the guidance text for <see cref="StartupOutcome.NoGame"/>).</param>
/// <param name="Detail">The machine-readable reason: <c>games-missing</c>, <c>game-incomplete</c>, <c>ambiguous-game</c>, or an
/// exception type.</param>
/// <param name="LogLine">The line the app log gets, without the log's own prefix.</param>
/// <param name="Source">Where the chosen root came from: <c>shell-arg</c>, <c>scan</c> or <c>none</c>.</param>
/// <param name="Root">The install folder that was chosen, or null.</param>
/// <param name="GamesCount">How many installs the scan found.</param>
public readonly record struct StartupDecision(
    StartupOutcome Outcome,
    IReadOnlyList<string> Arguments,
    string Message,
    string Detail,
    string LogLine,
    string Source,
    string? Root,
    int GamesCount)
{
    /// <summary>Whether the engine may start.</summary>
    public bool CanStart => Outcome == StartupOutcome.Start;
}

/// <summary>
/// The facts a startup decision is made from. Pure data, so the decision is testable without a device or a filesystem.
/// </summary>
/// <param name="GamesFolder">The folder game data is imported into (<c>&lt;Documents&gt;/Games</c>).</param>
/// <param name="GamesFolderExists">Whether that folder is there at all (a fresh install has none).</param>
/// <param name="InstalledGames">The complete installs found, by game id.</param>
/// <param name="RequestedGame">The game id the caller named (<c>--game</c> or the game library), or null.</param>
/// <param name="CatalogPresent">Whether the chosen game's folder is a complete install.</param>
/// <param name="GameId">The game id that was resolved, when one was.</param>
/// <param name="GameRoot">That game's install folder.</param>
/// <param name="DataRoot">That game's profile root (the layout's profile path).</param>
/// <param name="Work">The work read off <c>SYSTEM4.BIN</c>'s magic (<c>arterial</c>/<c>madou</c>), when one was detected.</param>
/// <param name="Source">Where the chosen root came from: <c>shell-arg</c>, <c>scan</c> or <c>none</c>.</param>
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
    string Source = "none",
    string? Failure = null,
    string? FailureType = null);

/// <summary>
/// Turns the startup facts into one of the three outcomes, with the wording the port already fixed and a log line whose
/// tokens a report can grep. Never throws: "no data" is a normal first run, and an abort before the UI is the bug this
/// exists to prevent (audit #W152 H1).
/// </summary>
/// <remarks>
/// <para>
/// <b>One scanning implementation, one decision.</b> The installs come from <see cref="GameInstallScanner"/> — the same code
/// the shell uses to build its library, running on the same folder (<c>&lt;Documents&gt;/Games</c>) — so the engine and the shell
/// cannot disagree about where the data is (the v0.2.20 device log showed the engine looking under
/// <c>Library/Application Support/OpenMaid</c> while the shell looked under <c>Documents</c>).
/// </para>
/// <para>
/// <b>The shell's root wins.</b> When the launching shell passes <c>--game-root</c>, that folder is used as given (after the
/// same completeness check); scanning only happens when no root was passed — a hand-started build or the engine's own
/// menu. <c>source=</c> in the log says which happened.
/// </para>
/// <para>
/// <b>Log tokens.</b> <c>no-game reason=games-missing expected=…</c>, <c>no-game reason=game-incomplete expected=… missing=…</c>,
/// <c>failed reason=… detail=…</c>, <c>start game=… work=… root=…</c>; the host adds
/// <c>root=… games=… chosen=… source=…</c> beside it.
/// </para>
/// </remarks>
public static class StartupResolver
{
    /// <summary>The catalog file that marks a complete install.</summary>
    public const string CatalogName = IosLaunchPlan.CatalogName;

    /// <summary>The guidance sentence: what to import and where, without naming a folder the user may not have used.</summary>
    /// <param name="gamesFolder">The folder the data must be put into.</param>
    public static string NoGameMessage(string gamesFolder) =>
        "还没有导入游戏数据。\n"
        + $"把游戏目录放进：{gamesFolder}/\n"
        + "· 文件夹名随意（不用叫 arterial），程序按里面的 SYSTEM4.BIN 判断是哪一作；\n"
        + "· 也可以在外面再套一层文件夹（最多两层，取最浅的那个）；\n"
        + "· 目录里多余 exe/dll/说明文件会被忽略；\n"
        + "· 一份完整数据至少要有：SYSTEM4.BIN、SYS4INI.BIN、DATA1~6.ALF，以及 APPEND0N.AAI 与同名 .ALF。\n"
        + "放好后重新打开应用即可。";

    /// <summary>
    /// Resolves startup from a shell-provided root or, failing that, by scanning the games folder.
    /// </summary>
    /// <param name="gamesFolder">The sandbox's games folder (<c>&lt;Documents&gt;/Games</c>).</param>
    /// <param name="shellGameRoot">The root the launching shell passed (<c>--game-root</c>), or null.</param>
    /// <param name="requestedGame">A game id from <c>--game</c>/the library, or null.</param>
    /// <param name="dataRootFor">Maps a game id to its profile root.</param>
    /// <param name="names">The case rule; defaults to the exact-match one iOS needs.</param>
    /// <returns>The decision; never throws for missing data.</returns>
    public static StartupDecision Resolve(
        string gamesFolder,
        string? shellGameRoot,
        string? requestedGame,
        Func<string, string> dataRootFor,
        AnyCaseNameResolver? names = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gamesFolder);
        ArgumentNullException.ThrowIfNull(dataRootFor);
        var resolver = names ?? new AnyCaseNameResolver(namesMatchExactly: true);

        var problems = new List<string>();
        string? failure = null;
        string? failureType = null;
        GameScanResult scan;
        try
        {
            scan = GameInstallScanner.Scan(gamesFolder, resolver);
        }
        catch (Exception error)
        {
            scan = new GameScanResult(gamesFolder, Directory.Exists(gamesFolder), [], []);
            failure = error.Message;
            failureType = error.GetType().Name;
        }

        // 1. The shell's root, when it passed one: use it as given, after the same completeness check.
        if (shellGameRoot is { Length: > 0 } fromShell)
        {
            try
            {
                if (GameInstallScanner.TryInspect(fromShell, out GameInstall? install, out string? problem, resolver))
                {
                    return Start(install!, scan, dataRootFor, source: "shell-arg");
                }

                problems.Add(problem ?? $"{fromShell}: not a complete install");
                return new StartupDecision(
                    StartupOutcome.NoGame, [], NoGameMessage(gamesFolder),
                    "shell-arg-incomplete",
                    $"no-game reason=shell-arg-incomplete expected={fromShell} missing={CatalogName}",
                    "shell-arg", fromShell, scan.Installs.Count);
            }
            catch (Exception error)
            {
                failure = error.Message;
                failureType = error.GetType().Name;
            }
        }

        if (failure is not null)
        {
            return new StartupDecision(StartupOutcome.Failed, [], $"启动失败：{failure}", failureType ?? "Exception",
                $"failed reason={failure.ReplaceLineEndings(" ")} detail={failureType ?? "<none>"}",
                "none", null, scan.Installs.Count);
        }

        // 2. No root from the shell: the scan decides.
        GameInstall? chosen = requestedGame is { Length: > 0 } wanted
            ? scan.Installs.FirstOrDefault(install =>
                string.Equals(install.GameId, wanted, StringComparison.OrdinalIgnoreCase))
            : (scan.Installs.Count == 1 ? scan.Installs[0] : null);

        if (chosen is not null) return Start(chosen, scan, dataRootFor, source: "scan");

        if (!scan.FolderExists)
        {
            return new StartupDecision(
                StartupOutcome.NoGame, [], NoGameMessage(gamesFolder), "games-missing",
                $"no-game reason=games-missing expected={gamesFolder}",
                "none", null, 0);
        }

        if (requestedGame is { Length: > 0 })
        {
            return new StartupDecision(
                StartupOutcome.NoGame, [], NoGameMessage(gamesFolder), "game-incomplete",
                $"no-game reason=game-incomplete expected={Path.Combine(gamesFolder, requestedGame)} missing={CatalogName}",
                "none", Path.Combine(gamesFolder, requestedGame), scan.Installs.Count);
        }

        if (scan.Installs.Count > 1)
        {
            return new StartupDecision(
                StartupOutcome.Failed, [],
                $"启动失败：「{gamesFolder}」里有 {scan.Installs.Count} 个游戏，请指定一个："
                + string.Join("、", scan.Installs.Select(install => install.GameId)),
                "ambiguous-game",
                $"failed reason=ambiguous-game games={string.Join(",", scan.Installs.Select(install => install.GameId))}",
                "none", null, scan.Installs.Count);
        }

        bool nothingThere = scan.Problems.Count == 0;
        return new StartupDecision(
            StartupOutcome.NoGame, [], NoGameMessage(gamesFolder),
            nothingThere ? "games-missing" : "game-incomplete",
            nothingThere
                ? $"no-game reason=games-missing expected={gamesFolder}"
                : $"no-game reason=game-incomplete expected={gamesFolder} problems={scan.Problems.Count}"
                  + $" first=\"{scan.Problems[0]}\"",
            "none", null, scan.Installs.Count);
    }

    /// <summary>
    /// Decides the outcome from facts alone (the pure half, used by the tests and by hosts that already gathered them).
    /// </summary>
    /// <param name="facts">What the host observed.</param>
    public static StartupDecision Decide(in StartupFacts facts)
    {
        if (facts.Failure is { Length: > 0 } failure)
        {
            return new StartupDecision(
                StartupOutcome.Failed, [], $"启动失败：{failure}", facts.FailureType ?? "Exception",
                $"failed reason={failure.ReplaceLineEndings(" ")} detail={facts.FailureType ?? "<none>"}",
                facts.Source, null, facts.InstalledGames.Count);
        }

        if (!facts.GamesFolderExists || facts.InstalledGames.Count == 0)
        {
            return new StartupDecision(
                StartupOutcome.NoGame, [], NoGameMessage(facts.GamesFolder), "games-missing",
                $"no-game reason=games-missing expected={facts.GamesFolder}",
                "none", null, 0);
        }

        if (facts.RequestedGame is null && facts.InstalledGames.Count > 1)
        {
            return new StartupDecision(
                StartupOutcome.Failed, [],
                $"启动失败：「{facts.GamesFolder}」里有 {facts.InstalledGames.Count} 个游戏，请指定一个："
                + string.Join("、", facts.InstalledGames),
                "ambiguous-game",
                $"failed reason=ambiguous-game games={string.Join(",", facts.InstalledGames)}",
                "none", null, facts.InstalledGames.Count);
        }

        if (!facts.CatalogPresent || facts.GameId is null)
        {
            return new StartupDecision(
                StartupOutcome.NoGame, [], NoGameMessage(facts.GamesFolder), "game-incomplete",
                $"no-game reason=game-incomplete expected={facts.GameRoot} missing={CatalogName}",
                "none", facts.GameRoot, facts.InstalledGames.Count);
        }

        IReadOnlyList<string> arguments =
        [
            IosLaunchPlan.GameRootOption, facts.GameRoot,
            IosLaunchPlan.DataRootOption, facts.DataRoot,
        ];
        return new StartupDecision(
            StartupOutcome.Start, arguments, $"引擎已启动：{facts.GameId}", "start",
            $"start game={facts.GameId} work={facts.Work ?? "unknown"} root={facts.GameRoot}",
            facts.Source, facts.GameRoot, facts.InstalledGames.Count);
    }

    private static StartupDecision Start(GameInstall install, GameScanResult scan,
                                         Func<string, string> dataRootFor, string source)
    {
        IReadOnlyList<string> arguments =
        [
            IosLaunchPlan.GameRootOption, install.Root,
            IosLaunchPlan.DataRootOption, dataRootFor(install.GameId),
        ];
        return new StartupDecision(
            StartupOutcome.Start, arguments, $"引擎已启动：{install.GameId}", "start",
            $"start game={install.GameId} work={install.Work.ToString().ToLowerInvariant()} root={install.Root}",
            source, install.Root, scan.Installs.Count);
    }
}
