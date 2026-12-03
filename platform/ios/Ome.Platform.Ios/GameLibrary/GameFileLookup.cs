using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Ome.Platform.Ios;

/// <summary>The file access a case-insensitive lookup performs; a test substitutes an iOS-like (case-sensitive) one.</summary>
public interface IGameFileSystem
{
    /// <summary>Whether a path exists, matched exactly (iOS file systems are case-sensitive).</summary>
    bool FileExists(string path);

    /// <summary>The file names in a directory, as they are on disk.</summary>
    IReadOnlyList<string> EnumerateFiles(string directory);
}

/// <summary>The real file system: <see cref="File.Exists"/> and <see cref="Directory.EnumerateFiles(string)"/>.</summary>
public sealed class PhysicalGameFileSystem : IGameFileSystem
{
    /// <inheritdoc />
    public bool FileExists(string path) => File.Exists(path);

    /// <inheritdoc />
    public IReadOnlyList<string> EnumerateFiles(string directory)
    {
        try
        {
            return Directory.EnumerateFiles(directory).Select(Path.GetFileName).OfType<string>().ToList();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }
}

/// <summary>The outcome of resolving one file name: the real path, whether the exact name missed, and any ambiguity.</summary>
/// <param name="Path">The real path to open, or null when nothing (or more than one thing) matched.</param>
/// <param name="Name">The file's real name on disk (the case the disk uses).</param>
/// <param name="Exact">Whether the name matched exactly, with no fallback.</param>
/// <param name="UsedFallback">Whether the case-insensitive index was needed.</param>
/// <param name="Ambiguous">Every real name that matches case-insensitively (two or more means ambiguous).</param>
/// <param name="Note">One line for the library/status page: the fallback used, or the ambiguity.</param>
public sealed record GameFileMatch(
    string? Path,
    string? Name,
    bool Exact,
    bool UsedFallback,
    IReadOnlyList<string> Ambiguous,
    string? Note)
{
    /// <summary>Whether one file was found (false for a miss and for an ambiguity).</summary>
    public bool Found => Path is not null;

    /// <summary>Whether two or more files match the name case-insensitively, so none may be chosen.</summary>
    public bool IsAmbiguous => Ambiguous.Count > 1;
}

/// <summary>
/// Finds a game file by name without ever guessing about case: the exact name first (so a correct iOS install is
/// untouched), and only on a miss a <c>lowercase → real name</c> index of the directory listing — opened under the
/// **real** name, never the name we were asked for.
/// </summary>
/// <remarks>
/// <para>
/// A player copying the data on Windows can end up with <c>data1.alf</c> instead of <c>DATA1.ALF</c>; iOS's file system is
/// case-sensitive, so a name typed by the port would simply fail there. The order matters: the exact probe comes first, so
/// nothing about a working install changes, and the fallback only ever opens a name that the directory listing reported.
/// </para>
/// <para>
/// Two files that differ only by case (<c>DATA1.ALF</c> and <c>data1.alf</c>) are an ambiguity, not a choice: the lookup
/// returns both names and no path, and the caller reports it. Nothing is renamed, copied or modified — this is a read-side
/// mapping only.
/// </para>
/// </remarks>
public sealed class GameFileLookup
{
    private readonly string _directory;
    private readonly IGameFileSystem _files;
    private Dictionary<string, List<string>>? _index;

    /// <summary>Creates a lookup over one directory (the index is built lazily, on the first miss).</summary>
    /// <param name="directory">The directory to read from.</param>
    /// <param name="files">The file access; null uses the real file system.</param>
    public GameFileLookup(string directory, IGameFileSystem? files = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        _directory = Path.GetFullPath(directory);
        _files = files ?? new PhysicalGameFileSystem();
    }

    /// <summary>The directory this lookup reads.</summary>
    public string Directory => _directory;

    /// <summary>Resolves one file name: exact first, then a unique case-insensitive match.</summary>
    /// <param name="name">The name as the format writes it, e.g. <c>DATA1.ALF</c> or <c>$1$SC0000.BIN</c>.</param>
    /// <returns>Where to open it (the real path), or why it could not be chosen.</returns>
    public GameFileMatch Find(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        string exact = System.IO.Path.Combine(_directory, name);
        if (_files.FileExists(exact))
        {
            return new GameFileMatch(exact, name, Exact: true, UsedFallback: false, [], null);
        }

        Dictionary<string, List<string>> index = _index ??= BuildIndex();
        if (!index.TryGetValue(name.ToLowerInvariant(), out List<string>? names) || names.Count == 0)
        {
            return new GameFileMatch(null, null, Exact: false, UsedFallback: false, [], null);
        }

        if (names.Count > 1)
        {
            IReadOnlyList<string> ordered = names.OrderBy(n => n, StringComparer.Ordinal).ToList();
            return new GameFileMatch(null, null, Exact: false, UsedFallback: false, ordered,
                $"ambiguous: {string.Join(" | ", ordered)}");
        }

        string real = names[0];
        return new GameFileMatch(System.IO.Path.Combine(_directory, real), real, Exact: false, UsedFallback: true, [real],
            $"case-insensitive match used: {real}");
    }

    /// <summary>Resolves one file name in a directory (a one-shot convenience for callers without a cached lookup).</summary>
    /// <param name="directory">The directory to read.</param>
    /// <param name="name">The name as the format writes it.</param>
    /// <param name="files">The file access; null uses the real file system.</param>
    /// <returns>The match.</returns>
    public static GameFileMatch FindIn(string directory, string name, IGameFileSystem? files = null) =>
        new GameFileLookup(directory, files).Find(name);

    private Dictionary<string, List<string>> BuildIndex()
    {
        var index = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (string file in _files.EnumerateFiles(_directory))
        {
            if (string.IsNullOrEmpty(file))
            {
                continue;
            }

            string key = file.ToLowerInvariant();
            if (!index.TryGetValue(key, out List<string>? names))
            {
                names = [];
                index[key] = names;
            }

            names.Add(file);
        }

        return index;
    }
}
