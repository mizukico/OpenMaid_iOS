using System.Globalization;

namespace Ome.Platform.Ios.Diagnostics;

/// <summary>
/// One scene transition as <c>scene.txt</c> records it (`DIAGNOSTICS-SCHEMA.md` §3).
/// </summary>
/// <param name="Id">The readable scene id, e.g. <c>SC3050</c>, derived from the loaded script.</param>
/// <param name="Mode">What the game was doing: <c>adv</c>, <c>battle</c>, <c>menu</c>; the frontend supplies it.</param>
/// <param name="Chapter">The chapter, when it is known (<c>3</c>); omitted from the line when it is not.</param>
/// <param name="Script">The file actually loaded, <b>after</b> <c>$N$</c> overlay resolution, e.g. <c>$3$SC3050.BIN</c>.
/// This is the field that makes a user's report findable in our copy of the data.</param>
public sealed record SceneSnapshot(string Id, string Mode, string? Chapter, string Script)
{
    /// <summary>Throws when a field a support report needs is empty.</summary>
    public SceneSnapshot Validate()
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(Id);
        ArgumentException.ThrowIfNullOrWhiteSpace(Mode);
        ArgumentException.ThrowIfNullOrWhiteSpace(Script);
        if (Id.Contains('\n', StringComparison.Ordinal) || Script.Contains('\n', StringComparison.Ordinal))
            throw new ArgumentException("a scene field is one line", nameof(Id));
        return this;
    }

    /// <summary>
    /// A scene from the name of the script the engine loaded (<c>Script.Name</c>): the <c>$n$</c> prefix becomes part
    /// of the reported script name, and the readable id drops it and the <c>.BIN</c> suffix.
    /// </summary>
    /// <param name="script">The loaded script's name, <c>$3$SC3050.BIN</c> as the engine reports it.</param>
    /// <param name="mode">The mode the frontend knows it is in.</param>
    /// <param name="chapter">The chapter, when known.</param>
    public static SceneSnapshot FromScript(string script, string mode, string? chapter = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(script);
        string id = script;
        int lastDollar = id.LastIndexOf('$');
        if (lastDollar >= 0) id = id[(lastDollar + 1)..];
        if (id.EndsWith(".BIN", StringComparison.OrdinalIgnoreCase)) id = id[..^4];
        if (id.Length == 0) id = script;
        return new SceneSnapshot(id, mode, string.IsNullOrWhiteSpace(chapter) ? null : chapter, script);
    }

    /// <summary>The <c>scene.txt</c> line for <paramref name="atUtc"/>.</summary>
    public string ToLine(DateTimeOffset atUtc)
        => $"{atUtc.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture)} "
           + $"scene={Id} mode={Mode}"
           + (Chapter is { Length: > 0 } chapter ? $" chapter={chapter}" : "")
           + $" script={Script}";
}

/// <summary>
/// <c>scene.txt</c>: the last few scene transitions, one line each, newest last.
/// </summary>
/// <remarks>
/// A bug report quotes the last line, so the file is small and self-describing rather than exhaustive: it keeps
/// <see cref="Capacity"/> lines and rewrites itself when that overflows. The write is atomic, because scene changes
/// happen while the app is running and iOS may kill it at any moment.
/// </remarks>
public sealed class SceneJournal
{
    /// <summary>The file the contract names.</summary>
    public const string FileName = "scene.txt";

    private readonly object _gate = new();
    private readonly List<string> _lines = [];

    /// <param name="directory">The <c>Diagnostics</c> folder.</param>
    /// <param name="capacity">Lines kept; the oldest is dropped beyond it.</param>
    public SceneJournal(string directory, int capacity = 200)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        ArgumentOutOfRangeException.ThrowIfLessThan(capacity, 1);
        Folder = SandboxPathPolicy.Normalize(directory);
        Capacity = capacity;
        FilePath = Path.Combine(Folder, FileName);
        Load();
    }

    /// <summary>The <c>Diagnostics</c> folder.</summary>
    public string Folder { get; }

    /// <summary>The file that holds the lines.</summary>
    public string FilePath { get; }

    /// <summary>Lines kept.</summary>
    public int Capacity { get; }

    /// <summary>The most recent scene, or null before the first one.</summary>
    public SceneSnapshot? Current { get; private set; }

    /// <summary>Appends one transition and returns the line written.</summary>
    public string Record(SceneSnapshot snapshot, DateTimeOffset? atUtc = null)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        snapshot.Validate();
        string line = snapshot.ToLine(atUtc ?? DateTimeOffset.UtcNow);
        lock (_gate)
        {
            _lines.Add(line);
            while (_lines.Count > Capacity) _lines.RemoveAt(0);
            Current = snapshot;
            Write();
        }
        return line;
    }

    /// <summary>The lines currently in the file, oldest first.</summary>
    public IReadOnlyList<string> ReadLines()
    {
        lock (_gate) return _lines.ToArray();
    }

    private void Load()
    {
        if (!File.Exists(FilePath)) return;
        try
        {
            foreach (string line in File.ReadAllLines(FilePath))
                if (!string.IsNullOrWhiteSpace(line)) _lines.Add(line);
            while (_lines.Count > Capacity) _lines.RemoveAt(0);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // A scene history that cannot be read starts empty; the next transition writes a fresh file.
        }
    }

    private void Write()
    {
        try
        {
            System.IO.Directory.CreateDirectory(Folder);
            AtomicFileWriter.WriteAllText(FilePath, string.Join("\n", _lines) + "\n");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // Diagnostics must never break the game it is describing.
        }
    }
}
