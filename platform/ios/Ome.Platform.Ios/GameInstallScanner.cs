namespace Ome.Platform.Ios;

/// <summary>Which work an install is, read from <c>SYSTEM4.BIN</c>'s magic rather than from the folder's name.</summary>
public enum GameWork
{
    /// <summary>The magic is not one of the two shipped works.</summary>
    Unknown,

    /// <summary>《创刻的脉动》 — the header starts <c>SYS4438 </c> (and carries 0x0b right after).</summary>
    Arterial,

    /// <summary>《魔导巧壳》 — the header starts <c>SYS4443 </c>.</summary>
    Madou,
}

/// <summary>One usable game install: where it is and which work it is.</summary>
/// <param name="Work">The work its magic named.</param>
/// <param name="GameId">The folder's name, which is what a save profile and a log line call the game.</param>
/// <param name="Root">The install folder (holds <c>SYSTEM4.BIN</c> and <c>SYS4INI.BIN</c>).</param>
/// <param name="System4Path">The <c>SYSTEM4.BIN</c> found, with its on-disk name.</param>
/// <param name="CatalogPath">The <c>SYS4INI.BIN</c> found, with its on-disk name.</param>
/// <param name="Depth">How deep under <c>Games/</c> it was found (1 = direct child, 2 = one level further).</param>
public sealed record GameInstall(
    GameWork Work, string GameId, string Root, string System4Path, string CatalogPath, int Depth)
{
    /// <summary>A line for the log: work, id, depth and root.</summary>
    public string Describe() => $"work={Work.ToString().ToLowerInvariant()} game={GameId} depth={Depth} root={Root}";
}

/// <summary>The result of looking under <c>Games/</c> for a game.</summary>
/// <param name="GamesFolder">The folder that was scanned.</param>
/// <param name="FolderExists">Whether it exists at all.</param>
/// <param name="Installs">The complete installs found, shallowest first.</param>
/// <param name="Problems">Folders that looked like an install but were not complete, with what was missing.</param>
public sealed record GameScanResult(
    string GamesFolder,
    bool FolderExists,
    IReadOnlyList<GameInstall> Installs,
    IReadOnlyList<string> Problems);

/// <summary>
/// Finds the game the user imported: any folder under <c>Games/</c> that holds a <c>SYSTEM4.BIN</c> whose magic names a
/// shipped work, plus its catalog. Read-only, and name-case tolerant the way AGE is.
/// </summary>
/// <remarks>
/// <para>
/// <b>Any folder name, identified by content.</b> The import instructions say <c>Games/arterial/</c>, but what a user actually
/// names the folder is theirs to choose; the port must not fail because it is <c>Games/創刻/</c> or <c>Games/OME/</c>. So a
/// candidate is decided by <c>SYSTEM4.BIN</c>'s magic (<c>SYS4438 </c> → arterial, <c>SYS4443 </c> → madou), and the
/// folder's name is only the game id used for the save profile and the log.
/// </para>
/// <para>
/// <b>Two levels, shallowest wins.</b> Users flatten the data ("923 files, flat") but sometimes drop the whole folder in
/// another one; scanning one level deeper costs one directory listing and saves a support round trip. When both a shallow and
/// a deep install exist, the shallow one is the answer and the deep one is not even looked at.
/// </para>
/// <para>
/// <b>Case.</b> Every lookup goes through <see cref="AnyCaseNameResolver"/>: the name as written first, then a case-blind
/// listing, and the path returned is the on-disk name (iOS refuses a name that differs only in case). Two entries that
/// differ only in case are an error there, which surfaces as a problem here — the scanner never renames or touches a file.
/// </para>
/// </remarks>
public static class GameInstallScanner
{
    /// <summary>The header file that says which work an install is.</summary>
    public const string System4Name = "SYSTEM4.BIN";

    /// <summary>The catalog that makes an install usable.</summary>
    public const string CatalogName = IosLaunchPlan.CatalogName;

    /// <summary>How deep under <c>Games/</c> an install may sit (1 = a direct child).</summary>
    public const int MaxDepth = 2;

    /// <summary>The nine bytes of the target works' headers, for <see cref="WorkFromMagic"/>.</summary>
    public const int MagicLength = 9;

    /// <summary>Reads the work off the header's magic; anything else is <see cref="GameWork.Unknown"/>.</summary>
    /// <param name="header">At least <see cref="MagicLength"/> bytes of <c>SYSTEM4.BIN</c>.</param>
    public static GameWork WorkFromMagic(ReadOnlySpan<byte> header)
    {
        if (header.Length < 8 || !header[..3].SequenceEqual("SYS"u8)) return GameWork.Unknown;
        ReadOnlySpan<byte> digits = header[3..8];
        // 《创刻的脉动》's header is "SYS4438 " followed by 0x0b; the four digits are what identify it, and the 0x0b is
        // recorded in the docs rather than treated as a condition (a re-dumped header must still be recognised).
        if (digits.SequenceEqual("4438 "u8)) return GameWork.Arterial;
        if (digits.SequenceEqual("4443 "u8)) return GameWork.Madou;
        return GameWork.Unknown;
    }

    /// <summary>
    /// Scans <paramref name="gamesFolder"/> for complete installs, up to <paramref name="maxDepth"/> levels, shallowest first.
    /// </summary>
    /// <param name="gamesFolder">The sandbox's <c>Games/</c> folder.</param>
    /// <param name="names">The case rule; defaults to the exact-match one iOS needs.</param>
    /// <param name="maxDepth">Levels to look (1 = direct children only).</param>
    public static GameScanResult Scan(string gamesFolder, AnyCaseNameResolver? names = null, int maxDepth = MaxDepth)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gamesFolder);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxDepth);
        var resolver = names ?? new AnyCaseNameResolver(namesMatchExactly: true);
        if (!Directory.Exists(gamesFolder))
            return new GameScanResult(gamesFolder, FolderExists: false, [], []);

        var problems = new List<string>();
        for (int depth = 1; depth <= maxDepth; depth++)
        {
            List<string> candidates = CandidatesAt(gamesFolder, depth);
            var installs = new List<GameInstall>();
            foreach (string candidate in candidates)
            {
                GameInstall? install = Inspect(candidate, depth, resolver, problems);
                if (install is not null) installs.Add(install);
            }

            if (installs.Count > 0)
            {
                installs.Sort((left, right) => string.CompareOrdinal(left.Root, right.Root));
                return new GameScanResult(gamesFolder, FolderExists: true, installs, problems);
            }
        }

        return new GameScanResult(gamesFolder, FolderExists: true, [], problems);
    }

    /// <summary>
    /// Checks one folder as an install (its <c>SYSTEM4.BIN</c> magic and its catalog), the same checks the scan applies. Used
    /// for a root the launching shell passed, so an explicit root still cannot be a half-imported folder.
    /// </summary>
    /// <param name="folder">The folder to check.</param>
    /// <param name="names">The case rule; defaults to the exact-match one iOS needs.</param>
    /// <param name="install">The install when the folder is complete.</param>
    /// <param name="problem">Why it is not complete, when it is not.</param>
    /// <returns>Whether the folder is a complete install.</returns>
    public static bool TryInspect(string folder, out GameInstall? install, out string? problem, AnyCaseNameResolver? names = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(folder);
        var resolver = names ?? new AnyCaseNameResolver(namesMatchExactly: true);
        var problems = new List<string>();
        install = Inspect(folder, depth: 1, resolver, problems);
        problem = problems.Count > 0 ? problems[0] : null;
        return install is not null;
    }

    /// <summary>The directories exactly <paramref name="depth"/> levels under <paramref name="root"/>, ordinal-sorted.</summary>
    private static List<string> CandidatesAt(string root, int depth)
    {
        var current = new List<string> { root };
        for (int level = 1; level <= depth; level++)
        {
            var next = new List<string>();
            foreach (string parent in current)
            {
                try
                {
                    next.AddRange(Directory.EnumerateDirectories(parent));
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    // A folder that cannot be listed contributes no candidates.
                }
            }

            if (next.Count == 0) return [];
            next.Sort(StringComparer.Ordinal);
            current = next;
        }

        return current;
    }

    private static GameInstall? Inspect(string folder, int depth, AnyCaseNameResolver resolver, List<string> problems)
    {
        string? system4;
        try
        {
            system4 = resolver.Find(folder, System4Name);
        }
        catch (InvalidDataException error)
        {
            problems.Add($"{folder}: {error.Message}");
            return null;
        }

        if (system4 is null) return null;

        byte[] header = new byte[MagicLength];
        int read;
        try
        {
            using FileStream stream = File.OpenRead(system4);
            read = stream.Read(header, 0, header.Length);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            problems.Add($"{folder}: {System4Name} could not be read ({error.GetType().Name})");
            return null;
        }

        GameWork work = WorkFromMagic(header.AsSpan(0, read));
        if (work == GameWork.Unknown)
        {
            problems.Add($"{folder}: {System4Name} magic is not a shipped work");
            return null;
        }

        string? catalog;
        try
        {
            catalog = resolver.Find(folder, CatalogName);
        }
        catch (InvalidDataException error)
        {
            problems.Add($"{folder}: {error.Message}");
            return null;
        }

        if (catalog is null)
        {
            problems.Add($"{folder}: {CatalogName} is missing");
            return null;
        }

        string gameId = Path.GetFileName(folder.TrimEnd(Path.DirectorySeparatorChar, '/'));
        return new GameInstall(work, gameId, folder, system4, catalog, depth);
    }
}
