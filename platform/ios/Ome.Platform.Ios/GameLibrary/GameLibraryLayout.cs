using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Ome.Platform.Ios;

/// <summary>Where a game really starts: the directory that holds <c>SYSTEM4.BIN</c>, and how deep it sits under one entry.</summary>
/// <param name="Directory">The directory holding <c>SYSTEM4.BIN</c> (the game root the validator reads).</param>
/// <param name="SubPath">The path from the scanned directory down to the root, empty when they are the same.</param>
/// <param name="Depth">1 when the scanned directory itself holds the header, 2 when one level below does.</param>
public sealed record GameRootLocation(string Directory, string SubPath, int Depth);

/// <summary>
/// Finds a game's root inside an arbitrary folder the player copied in: the folder itself, or (up to two levels down) a
/// subfolder that holds <c>SYSTEM4.BIN</c>.
/// </summary>
/// <remarks>
/// <para>
/// The player copies a whole package — a folder named after the game, a wrapper folder around it, the original Japanese
/// name, a Chinese one, anything with spaces, brackets or symbols. The name is never compared to a constant: the identity
/// is the header of <c>SYSTEM4.BIN</c> (see <see cref="GameTitles"/>), and this type only decides which directory to read
/// it from.
/// </para>
/// <para>
/// The shallowest match wins: if a wrapper folder and a nested folder both hold the file, the wrapper is the root (its
/// own data is complete), so a stray nested copy cannot shadow the real install.
/// </para>
/// </remarks>
public static class GameLibraryLayout
{
    /// <summary>The file that marks a game root.</summary>
    public const string IdentityFile = "SYSTEM4.BIN";

    /// <summary>
    /// The check id for "no <c>SYSTEM4.BIN</c> within two levels": the folder is kept in the library with this reason
    /// instead of being skipped, and <see cref="GameImportMessages"/> owns its wording.
    /// </summary>
    public const string MissingHeaderCheck = "identity.system4.present";

    /// <summary>How many directory levels under <c>Games/&lt;entry&gt;</c> are searched: the entry itself, then one below.</summary>
    public const int MaxDepth = 2;

    /// <summary>Finds the directory that holds the header, starting at one child of <c>Games/</c>.</summary>
    /// <param name="gameDirectory">A direct child of <c>Games/</c> (any name).</param>
    /// <returns>The location, or <c>null</c> when neither level holds <c>SYSTEM4.BIN</c>.</returns>
    public static GameRootLocation? FindGameRoot(string gameDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gameDirectory);
        string root;
        try
        {
            root = Path.GetFullPath(gameDirectory);
        }
        catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }

        try
        {
            if (!Directory.Exists(root))
            {
                return null;
            }

            // Exact name first, then a unique case-insensitive one: a package whose header is `system4.bin` is still a game.
            GameFileMatch direct = GameFileLookup.FindIn(root, IdentityFile);
            if (direct.Found || direct.IsAmbiguous)
            {
                return new GameRootLocation(root, string.Empty, 1);
            }

            // The shallowest match first, and a stable order inside one level, so two runs agree on the entry.
            foreach (string child in Directory.EnumerateDirectories(root)
                         .OrderBy(path => path, StringComparer.OrdinalIgnoreCase))
            {
                GameFileMatch nested = GameFileLookup.FindIn(child, IdentityFile);
                if (nested.Found || nested.IsAmbiguous)
                {
                    return new GameRootLocation(child, Path.GetFileName(child), 2);
                }
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return null;
        }

        return null;
    }

    /// <summary>Every child of <c>Games/</c> the scanner would look at, in a stable order (hidden folders included).</summary>
    /// <param name="gamesRoot">The <c>Games</c> directory.</param>
    /// <returns>The directories; empty when the root does not exist.</returns>
    public static IReadOnlyList<string> EnumerateEntries(string gamesRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gamesRoot);
        if (!Directory.Exists(gamesRoot))
        {
            return [];
        }

        try
        {
            return Directory.EnumerateDirectories(gamesRoot)
                .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }
}
