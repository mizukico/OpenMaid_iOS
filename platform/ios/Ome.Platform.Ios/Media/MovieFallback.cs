namespace Ome.Platform.Ios.Media;

/// <summary>What a movie open attempt produced: whether playback can go on, and the one warning line when it cannot.</summary>
/// <param name="Opened">Whether the movie player is running.</param>
/// <param name="Warning">The sentence to log when it is not; null when it opened.</param>
public readonly record struct MovieOpenAttempt(bool Opened, string? Warning);

/// <summary>
/// Opening a movie must never take the game down: a build without the FFmpeg shim linked (its symbols stubbed), a corrupt
/// file, or an ABI mismatch all end the same way — one warning line and the story continues without the video (W219).
/// </summary>
/// <remarks>
/// <para>
/// <b>Why a wrapper and not a try/catch at every call site.</b> The engine calls the movie backend from several places (the
/// prologue's movie, an op 0x24d surface, a modal transition). A missing <c>ome_movie_*</c> symbol fails as a
/// <see cref="System.DllNotFoundException"/> on the first P/Invoke, which is an exception no caller expects; the rule "log once,
/// carry on" belongs in one place, and this is it.
/// </para>
/// <para>
/// <b>What it does not cover.</b> Text and pictures never go through here: they are decoded by the managed AGF/script paths,
/// so a build without FFmpeg still shows the prologue's first line and its standing picture — which is exactly the state
/// this wrapper has to make survivable.
/// </para>
/// </remarks>
public static class MovieFallback
{
    /// <summary>The warning prefix every failed open carries, so a report can grep one token.</summary>
    public const string WarningPrefix = "movie unavailable:";

    /// <summary>Opens a movie, turning every failure into a warning instead of an exception.</summary>
    /// <param name="player">The player to open on.</param>
    /// <param name="payload">The movie file's bytes.</param>
    /// <param name="initialPositionMs">Start position, when resuming.</param>
    /// <returns>Whether playback can continue, and the warning line when it cannot.</returns>
    public static MovieOpenAttempt TryOpen(MoviePlayer player, byte[] payload, long initialPositionMs = 0)
    {
        ArgumentNullException.ThrowIfNull(player);
        ArgumentNullException.ThrowIfNull(payload);
        try
        {
            if (player.Open(payload, initialPositionMs)) return new MovieOpenAttempt(true, null);
            return new MovieOpenAttempt(false,
                $"{WarningPrefix} {player.FailureReason ?? "unknown reason"} (the game continues without the movie)");
        }
        catch (Exception error)
        {
            // A stubbed symbol, a refused file, anything: one line, no propagation.
            return new MovieOpenAttempt(false,
                $"{WarningPrefix} {error.GetType().Name}: {error.Message} (the game continues without the movie)");
        }
    }
}
