namespace Ome.Platform.Ios;

/// <summary>One game directory in the library: whether it can be played, what it looked like, and why not.</summary>
/// <param name="Id">The recognised work's key (<c>arterial</c>, <c>madou</c>), or the directory name when the work is
/// unknown.</param>
/// <param name="Directory">Absolute path of the game root (the directory that holds <c>SYSTEM4.BIN</c>).</param>
/// <param name="Ok">Whether every required import check passed; only then may the entry be launched.</param>
/// <param name="Fingerprint">What the import saw, kept so versions can be told apart.</param>
/// <param name="FailedChecks">Ids of the required checks that failed, in check order.</param>
/// <param name="UserMessage">The message to show for this entry; empty when it is usable.</param>
/// <param name="TitleKey">The recognised work's key, empty when the identity bytes matched no registered work.</param>
/// <param name="SubPath">For a game one level below the scanned folder, the folder that holds it; empty otherwise.</param>
/// <param name="Notes">Warnings worth showing, e.g. a file found through the case-insensitive fallback.</param>
public sealed record GameLibraryEntry(
    string Id,
    string Directory,
    bool Ok,
    GameDataFingerprint Fingerprint,
    IReadOnlyList<string> FailedChecks,
    string UserMessage,
    string TitleKey = "",
    string SubPath = "",
    IReadOnlyList<string>? Notes = null);

/// <summary>
/// The minimal game library: it scans <c>&lt;Documents&gt;/Games/&lt;anything&gt;/</c>, resolves each entry to the folder that
/// holds <c>SYSTEM4.BIN</c> (the entry itself, or one level down), runs the import check there, and keeps unknown or
/// incomplete entries as unusable ones rather than dropping them.
/// </summary>
/// <remarks>
/// The folder name is never compared to a constant: a package copied in as <c>创刻的脉动</c>, <c>母爛漫</c> or
/// <c>My Game (2024)!</c> is recognised by the header of its <c>SYSTEM4.BIN</c>, and a folder that holds no header within
/// two levels is kept and explained instead of being skipped.
/// </remarks>
public static class GameLibrary
{
    /// <summary>The folder under Documents that holds the game directories.</summary>
    public const string GamesFolderName = "Games";

    /// <summary>The game id this port targets (《創刻のアテリアル》, SYS4438).</summary>
    public const string ArterialId = "arterial";

    /// <summary><c>&lt;documents&gt;/Games</c>, the root the import screen scans.</summary>
    /// <param name="documentsDirectory">The app's Documents directory.</param>
    /// <returns>The games root (not created; <see cref="Scan"/> tolerates a missing root).</returns>
    public static string GamesRoot(string documentsDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(documentsDirectory);
        return Path.Combine(Path.GetFullPath(documentsDirectory), GamesFolderName);
    }

    /// <summary>Creates <c>&lt;documents&gt;/Games</c> so the player has somewhere to copy into.</summary>
    /// <param name="documentsDirectory">The app's Documents directory.</param>
    /// <returns>Whether the folder exists afterwards; a failure is reported to the caller, never thrown onward.</returns>
    public static bool EnsureGamesRoot(string documentsDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(documentsDirectory);
        try
        {
            Directory.CreateDirectory(GamesRoot(documentsDirectory));
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException
                                          or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }

    /// <summary>Scans every directory under the games root.</summary>
    /// <param name="gamesRoot">The <c>Games</c> directory itself.</param>
    /// <param name="deep">Passed to <see cref="GameDataValidator.Validate"/>; structural by default.</param>
    /// <param name="validate">The validator; a test injects a fake. Defaults to the real 38 checks.</param>
    /// <returns>One entry per child directory, ordered by id; empty when the root does not exist.</returns>
    public static IReadOnlyList<GameLibraryEntry> Scan(
        string gamesRoot,
        bool deep = false,
        Func<string, GameDataValidationResult>? validate = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gamesRoot);
        string root = Path.GetFullPath(gamesRoot);
        Func<string, GameDataValidationResult> validator = validate ?? (path => GameDataValidator.Validate(path, deep));

        var entries = new List<GameLibraryEntry>();
        foreach (string directory in GameLibraryLayout.EnumerateEntries(root))
        {
            GameRootLocation? location = GameLibraryLayout.FindGameRoot(directory);
            if (location is null)
            {
                // Nothing that looks like a game here, but the player copied the folder in: keep it, say why.
                entries.Add(new GameLibraryEntry(
                    Path.GetFileName(directory),
                    Path.GetFullPath(directory),
                    false,
                    GameDataFingerprint.Empty,
                    [GameLibraryLayout.MissingHeaderCheck],
                    GameImportMessages.For(GameLibraryLayout.MissingHeaderCheck),
                    string.Empty,
                    string.Empty));
                continue;
            }

            GameDataValidationResult result;
            try
            {
                result = validator(location.Directory);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                result = new GameDataValidationResult(
                    location.Directory, false, [], [$"读取失败：{error.GetType().Name}"],
                    GameDataFingerprint.Empty);
            }

            string title = result.TitleKey;
            string id = string.IsNullOrEmpty(title) ? Path.GetFileName(directory) : title;
            entries.Add(new GameLibraryEntry(
                id,
                location.Directory,
                result.Ok,
                result.Fingerprint,
                result.Failed.Select(c => c.Id).ToList(),
                result.UserMessage,
                title,
                location.SubPath,
                result.Notes));
        }

        return entries;
    }

    /// <summary>Scans <c>&lt;documents&gt;/Games</c>.</summary>
    /// <param name="documentsDirectory">The app's Documents directory.</param>
    /// <param name="deep">Passed to <see cref="GameDataValidator.Validate"/>.</param>
    /// <param name="validate">The validator; a test injects a fake.</param>
    /// <returns>One entry per game directory.</returns>
    public static IReadOnlyList<GameLibraryEntry> ScanDocuments(
        string documentsDirectory,
        bool deep = false,
        Func<string, GameDataValidationResult>? validate = null) =>
        Scan(GamesRoot(documentsDirectory), deep, validate);
}


