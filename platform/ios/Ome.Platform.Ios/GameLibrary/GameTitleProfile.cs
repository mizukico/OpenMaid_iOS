using System;
using System.IO;
using Ome.Platform.Ios.Media;

namespace Ome.Platform.Ios;

/// <summary>
/// Ties one library entry to the work it is and to that work's picture limits, so the picture budget is chosen by
/// identity instead of by a constant that only fits the first work.
/// </summary>
/// <remarks>
/// <para>
/// The two works ship different largest pictures (《创刻的脉动》 2048×1152 = 2,359,296 px, 《魔导巧壳》 2000×2000 =
/// 4,000,000 px, per the media census), so a single threshold either downscales 11 of the second work's pictures or
/// lets a mod's oversized picture through. The identity is already known here — <see cref="GameTitles"/> matched the
/// <c>SYSTEM4.BIN</c> magic during the import check — so the profile is a lookup, not a second measurement.
/// </para>
/// <para>
/// <b>The entry's identity is the key, not the folder name.</b> A hand-copied directory called <c>Games/test1</c> whose
/// bytes are SYS4438 is still 《创刻的脉动》; the validator already reports that as <see cref="GameLibraryEntry.TitleKey"/>,
/// and an entry whose bytes matched nothing keeps its directory name and the stricter default profile.
/// </para>
/// </remarks>
public static class GameTitleProfile
{
    /// <summary>The picture limits of a recognised work; the stricter arterial profile for an unknown one.</summary>
    /// <param name="title">The work, or <c>null</c> when the identity matched nothing.</param>
    /// <returns>The work's profile; <see cref="ImageProfile.Default"/> for an unknown identity.</returns>
    public static ImageProfile ForTitle(GameTitle? title) => title?.Key switch
    {
        GameTitles.Arterial => ImageProfile.Arterial,
        GameTitles.Madou => ImageProfile.Madou,
        _ => ImageProfile.Default,
    };

    /// <summary>The picture limits of one library entry, by the work its bytes matched.</summary>
    /// <param name="entry">The scanned entry.</param>
    /// <returns>The work's profile; the default profile when the identity matched nothing.</returns>
    public static ImageProfile ForEntry(GameLibraryEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return ForTitle(GameTitles.ByKey(entry.TitleKey));
    }

    /// <summary>The work a game directory's own <c>SYSTEM4.BIN</c> names, without the full import check.</summary>
    /// <param name="gameRoot">The directory holding the flat game files.</param>
    /// <returns>The work, or <c>null</c> when the file is missing, unreadable, or its magic is not one we ship.</returns>
    public static GameTitle? DetectFromRoot(string gameRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gameRoot);
        string path = Path.Combine(Path.GetFullPath(gameRoot), "SYSTEM4.BIN");
        try
        {
            using FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            Span<byte> head = stackalloc byte[12];
            int read = stream.Read(head);
            return read == 0 ? null : GameTitles.Detect(head[..read]);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>The picture limits of the work whose data is at <paramref name="gameRoot"/>.</summary>
    /// <param name="gameRoot">The directory holding the flat game files.</param>
    /// <returns>The work's profile; the default profile when the identity matched nothing.</returns>
    public static ImageProfile ForRoot(string gameRoot) => ForTitle(DetectFromRoot(gameRoot));

    /// <summary>
    /// What the library row shows: the work's display name, or the directory id when the bytes matched no work — a row
    /// must still say which directory it is instead of showing an empty title.
    /// </summary>
    /// <param name="entry">The scanned entry.</param>
    /// <returns>e.g. <c>创刻的脉动（SYS4438）</c>, or the entry's id.</returns>
    public static string DisplayName(GameLibraryEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        GameTitle? title = GameTitles.ByKey(entry.TitleKey);
        return title is null || string.IsNullOrWhiteSpace(title.DisplayName) ? entry.Id : title.DisplayName;
    }

    /// <summary>
    /// Applies the entry's profile to the process-wide picture budget (<see cref="ImageBudget.DefaultProfile"/>) and
    /// returns it, so the caller can log the same value the decoder will use.
    /// </summary>
    /// <param name="entry">The entry the player picked.</param>
    /// <returns>The profile now in effect.</returns>
    public static ImageProfile Apply(GameLibraryEntry entry)
    {
        ImageProfile profile = ForEntry(entry);
        ImageBudget.DefaultProfile = profile;
        return profile;
    }

    /// <summary>Applies the profile of the work whose data is at <paramref name="gameRoot"/> (the engine-start path).</summary>
    /// <param name="gameRoot">The directory holding the flat game files.</param>
    /// <returns>The profile now in effect.</returns>
    public static ImageProfile ApplyRoot(string gameRoot)
    {
        ImageProfile profile = ForRoot(gameRoot);
        ImageBudget.DefaultProfile = profile;
        return profile;
    }
}
