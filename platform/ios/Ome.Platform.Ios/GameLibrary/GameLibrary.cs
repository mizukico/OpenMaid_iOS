namespace Ome.Platform.Ios;

/// <summary>One game directory in the library: whether it can be played, what it looked like, and why not.</summary>
/// <param name="Id">The recognised work's key (<c>arterial</c>, <c>madou</c>), or the directory name when the work is
/// unknown.</param>
/// <param name="Directory">Absolute path of the game directory.</param>
/// <param name="Ok">Whether every required import check passed; only then may the entry be launched.</param>
/// <param name="Fingerprint">What the import saw, kept so versions can be told apart.</param>
/// <param name="FailedChecks">Ids of the required checks that failed, in check order.</param>
/// <param name="UserMessage">The message to show for this entry; empty when it is usable.</param>
/// <param name="TitleKey">The recognised work's key, empty when the identity bytes matched no registered work.</param>
public sealed record GameLibraryEntry(
    string Id,
    string Directory,
    bool Ok,
    GameDataFingerprint Fingerprint,
    IReadOnlyList<string> FailedChecks,
    string UserMessage,
    string TitleKey = "");

/// <summary>
/// The minimal game library: it scans <c>&lt;Documents&gt;/Games/&lt;id&gt;/</c>, runs the import check on every
/// directory, and keeps unknown or incomplete ones as unusable entries rather than dropping them — a directory
/// the user copied in by hand must still be visible (and explained) instead of silently disappearing.
/// </summary>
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

    /// <summary>Scans every directory under the games root.</summary>
    /// <param name="gamesRoot">The <c>Games</c> directory itself.</param>
    /// <param name="deep">Passed to <see cref="GameDataValidator.Validate"/>; structural by default.</param>
    /// <returns>One entry per directory, ordered by id; empty when the root does not exist.</returns>
    public static IReadOnlyList<GameLibraryEntry> Scan(string gamesRoot, bool deep = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gamesRoot);
        string root = Path.GetFullPath(gamesRoot);
        if (!Directory.Exists(root))
        {
            return Array.Empty<GameLibraryEntry>();
        }

        var entries = new List<GameLibraryEntry>();
        foreach (string directory in Directory.EnumerateDirectories(root).OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
        {
            GameDataValidationResult result = GameDataValidator.Validate(directory, deep);
            string title = result.TitleKey;
            string id = string.IsNullOrEmpty(title) ? Path.GetFileName(directory) : title;
            entries.Add(new GameLibraryEntry(
                id,
                result.Directory,
                result.Ok,
                result.Fingerprint,
                result.Failed.Select(c => c.Id).ToList(),
                result.UserMessage,
                title));
        }
        return entries;
    }

    /// <summary>Scans <c>&lt;documents&gt;/Games</c>.</summary>
    /// <param name="documentsDirectory">The app's Documents directory.</param>
    /// <param name="deep">Passed to <see cref="GameDataValidator.Validate"/>.</param>
    /// <returns>One entry per game directory.</returns>
    public static IReadOnlyList<GameLibraryEntry> ScanDocuments(string documentsDirectory, bool deep = false) =>
        Scan(GamesRoot(documentsDirectory), deep);
}

