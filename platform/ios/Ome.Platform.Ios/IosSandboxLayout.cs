namespace Ome.Platform.Ios;

/// <summary>The folders OpenMaid owns inside the app's sandbox, each with one writer and one lifetime.
/// <para>The imported games live under <c>&lt;HOME&gt;/Documents/Games</c> — the shell's folder, visible in the Files app — while
/// the engine's own state (profiles, logs) stays under <c>Library/Application Support/OpenMaid</c>.</para></summary>
public enum SandboxFolder
{
    /// <summary>Imported game installs, one folder per game id. Backed up; never written by the engine itself.</summary>
    Games,

    /// <summary>One profile root per game, which the engine is handed as <c>--data-root</c>.</summary>
    Profiles,

    /// <summary>Saves a user asks to keep or export outside the profile. The live store is the profile's own.</summary>
    Saves,

    /// <summary>Regenerable files: decoded caches, generated indexes. Purgeable by the system.</summary>
    Cache,

    /// <summary>Diagnostics for a support report.</summary>
    Logs,

    /// <summary>Scratch space for imports and conversions; cleared at launch.</summary>
    Temp,
}

/// <summary>
/// Where OpenMaid writes on iOS: one container, six folders, and the rules that keep them apart.
/// </summary>
/// <remarks>
/// <para>
/// The layout sits under <c>&lt;HOME&gt;/Library/Application Support/OpenMaid</c> (see the internal PLATFORM doc, not in
/// this repository, for why not Godot's <c>user://</c>, which is <c>Documents</c> on iOS and therefore
/// iCloud-backed and user-visible) and puts the two folders whose lifetime the system owns elsewhere:
/// <see cref="SandboxFolder.Cache"/> under <c>Library/Caches</c>, which iOS may purge, and
/// <see cref="SandboxFolder.Temp"/> under the system temporary directory, which iOS empties between launches.
/// </para>
/// <para>
/// Nothing in this class reads the current working directory: an iOS app has none worth speaking of, and every path
/// here is absolute and derived from the container alone.
/// </para>
/// </remarks>
public sealed class IosSandboxLayout
{
    /// <summary>The folder OpenMaid owns inside the app's container.</summary>
    public const string AppFolderName = "OpenMaid";

    private const string LibraryFolderName = "Library";
    private const string SupportFolderName = "Application Support";
    private const string CachesFolderName = "Caches";

    private readonly Dictionary<SandboxFolder, string> _folders;

    /// <summary>The layout of <paramref name="environment"/>'s container. Nothing is created: see <see cref="CreateAll"/>.</summary>
    public IosSandboxLayout(PlatformEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(environment);
        Environment = environment;

        string library = Path.Combine(environment.HomeDirectory, LibraryFolderName);
        DocumentsRoot = Path.Combine(environment.HomeDirectory, "Documents");
        Root = Path.Combine(library, SupportFolderName, AppFolderName);
        CacheRoot = Path.Combine(library, CachesFolderName, AppFolderName);
        TempRoot = Path.Combine(environment.TemporaryDirectory, AppFolderName);

        _folders = new Dictionary<SandboxFolder, string>
        {
            // The shell imports into <Documents>/Games (Files-app visible) and builds its library from there; the engine
            // must read the same folder or it reports "no data" while the library lists the game (v0.2.20 device log).
            [SandboxFolder.Games] = Path.Combine(DocumentsRoot, "Games"),
            [SandboxFolder.Profiles] = Path.Combine(Root, "Profiles"),
            [SandboxFolder.Saves] = Path.Combine(Root, "Saves"),
            [SandboxFolder.Cache] = Path.Combine(CacheRoot, "Cached"),
            [SandboxFolder.Logs] = Path.Combine(Root, "Logs"),
            [SandboxFolder.Temp] = Path.Combine(TempRoot, "Work"),
        };
    }

    /// <summary>The directories the host gave the app.</summary>
    public PlatformEnvironment Environment { get; }

    /// <summary><c>&lt;HOME&gt;/Library/Application Support/OpenMaid</c>: the backed-up, app-private root.</summary>
    public string Root { get; }

    /// <summary><c>&lt;HOME&gt;/Documents</c>: the only folder the Files app can show, which is why the diagnostics
    /// package lives here (a user in LiveContainer may have no working in-app button to export from).</summary>
    public string DocumentsRoot { get; }

    /// <summary><c>&lt;HOME&gt;/Library/Caches/OpenMaid</c>: what iOS may delete when the device needs room.</summary>
    public string CacheRoot { get; }

    /// <summary><c>&lt;TMPDIR&gt;/OpenMaid</c>: what iOS empties between launches.</summary>
    public string TempRoot { get; }

    /// <summary>The absolute directory of <paramref name="folder"/>.</summary>
    public string Folder(SandboxFolder folder) => _folders[folder];

    /// <summary>The install folder of <paramref name="gameId"/>, which the host passes as <c>--game-root</c>.</summary>
    public string GamePath(string gameId)
        => Path.Combine(Folder(SandboxFolder.Games), SandboxPathPolicy.RequireSegment(gameId, nameof(gameId)));

    /// <summary>The profile root of <paramref name="gameId"/>, which the host passes as <c>--data-root</c>.</summary>
    public string ProfilePath(string gameId)
        => Path.Combine(Folder(SandboxFolder.Profiles), SandboxPathPolicy.RequireSegment(gameId, nameof(gameId)));

    /// <summary>
    /// Creates every folder the layout owns, and returns the ones it created (empty when they were all there). A
    /// launch calls this once before anything else touches the disk; every folder is protected by iOS's own app
    /// container, so no permission prompt is involved.
    /// </summary>
    public IReadOnlyList<string> CreateAll()
    {
        var created = new List<string>();
        foreach (string directory in _folders.Values.Order(StringComparer.Ordinal))
        {
            if (Directory.Exists(directory)) continue;
            Directory.CreateDirectory(directory);
            created.Add(directory);
        }
        return created;
    }

    /// <summary>
    /// Empties <see cref="SandboxFolder.Temp"/>. iOS may already have removed it, so this runs at launch and tolerates
    /// a missing folder; a file that cannot be removed is left behind rather than failing the launch.
    /// </summary>
    public int ClearTemp()
    {
        string temp = Folder(SandboxFolder.Temp);
        if (!Directory.Exists(temp)) return 0;
        int removed = 0;
        foreach (string entry in Directory.EnumerateFileSystemEntries(temp))
        {
            try
            {
                if (Directory.Exists(entry)) Directory.Delete(entry, recursive: true);
                else File.Delete(entry);
                removed++;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                // A file another process holds open stays for the next launch; the import that owns it fails on its own.
            }
        }
        return removed;
    }

    /// <summary>
    /// Whether every folder this layout hands out really lies below a root this layout owns. A caller checks this once
    /// per launch: it catches a container read wrongly (an empty <c>HOME</c>, a relative path) before anything is
    /// written somewhere unexpected.
    /// </summary>
    public bool IsWellFormed(out string reason)
    {
        foreach ((SandboxFolder folder, string directory) in _folders)
        {
            string? owner = folder switch
            {
                SandboxFolder.Cache => CacheRoot,
                SandboxFolder.Temp => TempRoot,
                SandboxFolder.Games => DocumentsRoot,
                _ => Root,
            };
            if (!SandboxPathPolicy.IsWithin(directory, owner!))
            {
                reason = $"{folder} ('{directory}') is outside '{owner}'";
                return false;
            }
        }
        reason = "";
        return true;
    }

    /// <summary>One line per folder, for the launch banner and a support log.</summary>
    public string Describe()
        => string.Join(
            System.Environment.NewLine,
            new[]
            {
                $"sandbox root: {Root}",
                $"cache: {CacheRoot}",
                $"temp: {TempRoot}",
            }.Concat(_folders.OrderBy(pair => pair.Key).Select(pair => $"{pair.Key}: {pair.Value}")));
}
