namespace Ome.Platform.Ios;

/// <summary>
/// Finds a file by the name AGE records for it, on a file system that matches names exactly.
/// </summary>
/// <remarks>
/// <para>
/// AGE runs on Windows, so every name in a game's catalog and scripts is found whatever its case; the port relies on
/// that (an English patch ships <c>SC2600.bin</c> for the catalog's <c>SC2600.BIN</c>). On Windows and macOS the file
/// system does the matching itself, but an iOS app container is case-sensitive, so the lookup has to be spelled out
/// here: the name as written first, then one directory listing compared case-blind.
/// </para>
/// <para>
/// This is the same rule as <c>Ome.Engine.Sys4.InstallFileNames</c>, kept separate while the platform layer holds no
/// reference to the engine assembly, so that a host can resolve imported names before the engine is constructed. The
/// two are kept in step by the tests here and by the note in the internal PLATFORM doc (not in this repository).
/// </para>
/// </remarks>
/// <param name="namesMatchExactly">Whether the file system matches names exactly. iOS: always true. A development
/// host says otherwise, and the layer leaves the matching to the file system there.</param>
public sealed class AnyCaseNameResolver(bool namesMatchExactly = true)
{
    /// <summary>Whether the host file system matches names exactly, which is what iOS does.</summary>
    public bool NamesMatchExactly { get; } = namesMatchExactly;

    // The two file-system reads the lookup makes, as seams. A development host's file system matches names whatever
    // their case, so a test that wants the case-sensitive path a device takes (the one this class exists for) has to
    // supply an exact-case probe; nothing outside the tests sets them.
    internal Func<string, bool> ExistsProbe { get; set; } = path => File.Exists(path) || Directory.Exists(path);

    internal Func<string, bool> DirectoryProbe { get; set; } = Directory.Exists;

    // The listing is a seam for the same reason: a host whose file system matches names whatever their case cannot hold two
    // entries that differ only in case, so the ambiguity rule can only be exercised through an injected listing.
    internal Func<string, IEnumerable<string>> ListProbe { get; set; } = Directory.EnumerateFileSystemEntries;

    /// <summary>
    /// The path of <paramref name="name"/> in <paramref name="directory"/>: as written when that file exists, else the
    /// one file whose name differs from it only in case, else null. Two such files and none as written are refused,
    /// since AGE on Windows could not tell them apart either.
    /// </summary>
    public string? Find(string directory, string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (name.AsSpan().IndexOfAny('/', '\\') >= 0)
            throw new ArgumentException($"'{name}' is a bare name, not a path", nameof(name));

        string written = Path.Combine(directory, name);
        if (ExistsProbe(written)) return written;
        // The file system already matched the name whatever its case, so a miss is a real miss.
        if (!NamesMatchExactly || !DirectoryProbe(directory)) return null;

        string[] matches;
        try
        {
            matches = ListProbe(directory)
                .Select(entry => System.IO.Path.GetFileName(entry))
                .Where(other => string.Equals(other, name, StringComparison.OrdinalIgnoreCase))
                .Order(StringComparer.Ordinal)
                .ToArray();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // A folder that cannot be listed serves nothing, as a file that cannot be opened serves nothing.
            return null;
        }

        return matches.Length switch
        {
            0 => null,
            1 => Path.Combine(directory, matches[0]),
            _ => throw new InvalidDataException(
                $"{directory}: {string.Join(" and ", matches)} differ only in case, which AGE could not tell apart; "
                + "keep one of them"),
        };
    }

    /// <summary>Whether <paramref name="name"/> is present in <paramref name="directory"/>.</summary>
    public bool Exists(string directory, string name) => Find(directory, name) is not null;

    /// <summary>
    /// The entries of <paramref name="directory"/> whose names match <paramref name="searchPattern"/> whatever their
    /// case, in the order Windows lists them (by name, case ignored).
    /// </summary>
    public IEnumerable<string> Enumerate(string directory, string searchPattern)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        ArgumentException.ThrowIfNullOrWhiteSpace(searchPattern);
        if (!Directory.Exists(directory)) return [];
        var options = new EnumerationOptions
        {
            MatchCasing = MatchCasing.CaseInsensitive,
            RecurseSubdirectories = false,
            IgnoreInaccessible = true,
            ReturnSpecialDirectories = false,
        };
        return Directory
            .EnumerateFiles(directory, searchPattern, options)
            .Order(StringComparer.OrdinalIgnoreCase)
            .ThenBy(path => path, StringComparer.Ordinal);
    }
}
