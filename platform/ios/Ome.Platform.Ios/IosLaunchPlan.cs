namespace Ome.Platform.Ios;

/// <summary>
/// The command line the iOS host starts the engine with: a game's install folder and that game's profile root, and
/// nothing that an iOS app cannot do.
/// </summary>
/// <remarks>
/// <para>
/// The engine already takes both roots from its caller (<c>GameRootSelection</c>, <c>ResolvedGamePersistence</c>), so
/// the port needs no engine change: it supplies them from <see cref="IosSandboxLayout"/> instead of from a current
/// working directory, an executable's folder, or the player's desktop.
/// </para>
/// <para>
/// What an iOS build cannot do, and this type records, is start another program. The desktop build hands over to the
/// launcher when it finds no game (<c>LauncherHandOver.Decide</c> and <c>OS.CreateProcess</c>); an iOS app has no
/// launcher and no child processes, so the host always starts with both roots given and never runs that branch.
/// </para>
/// </remarks>
public static class IosLaunchPlan
{
    /// <summary>The engine's option for a game's install folder; the same value as
    /// <c>Ome.Engine.Sys4.GameRootSelection.OptionName</c>.</summary>
    public const string GameRootOption = "--game-root";

    /// <summary>The engine's option that replaces <c>&lt;user data&gt;/games/&lt;game&gt;</c> with an explicit profile
    /// root; the same value as <c>Ome.Mods.Launch.RunResolver.DataRootOption</c>.</summary>
    public const string DataRootOption = "--data-root";

    /// <summary>The catalog that marks an install's root; the same value as <c>InstallFileNames.CatalogName</c>.</summary>
    public const string CatalogName = "SYS4INI.BIN";

    /// <summary>iOS starts no child process: the host never hands over to a launcher.</summary>
    public static bool SupportsLauncherHandover => false;

    /// <summary>
    /// The arguments for <paramref name="gameId"/>: its install folder and its profile root, both absolute, in the
    /// order the engine reads them.
    /// </summary>
    public static IReadOnlyList<string> Arguments(IosSandboxLayout layout, string gameId)
    {
        ArgumentNullException.ThrowIfNull(layout);
        return
        [
            GameRootOption, layout.GamePath(gameId),
            DataRootOption, layout.ProfilePath(gameId),
        ];
    }

    /// <summary>
    /// The install folder of <paramref name="gameId"/>, checked to hold the game's catalog whatever the case of its
    /// name, or a <see cref="GameNotInstalledException"/> naming what is missing. A launch calls this before handing
    /// the engine a root it would refuse anyway, so the message names the folder the user must import.
    /// </summary>
    public static string RequireGameRoot(IosSandboxLayout layout, string gameId, AnyCaseNameResolver? names = null)
    {
        ArgumentNullException.ThrowIfNull(layout);
        string root = layout.GamePath(gameId);
        var resolver = names ?? new AnyCaseNameResolver(namesMatchExactly: true);
        if (resolver.Find(root, CatalogName) is null)
            throw new GameNotInstalledException(gameId, root, CatalogName);
        return root;
    }
}

/// <summary>A game id whose install folder holds no catalog, so the engine would refuse to start on it.</summary>
public sealed class GameNotInstalledException(string gameId, string root, string catalogName)
    : Exception($"game '{gameId}' is not installed: '{Path.Combine(root, catalogName)}' is missing")
{
    /// <summary>The game id that was asked for.</summary>
    public string GameId { get; } = gameId;

    /// <summary>The install folder that was looked in.</summary>
    public string Root { get; } = root;
}
