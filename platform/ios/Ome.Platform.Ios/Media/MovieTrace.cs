namespace Ome.Platform.Ios.Media;

/// <summary>
/// The two movie lines a device report needs: when playback starts and when it ends, with the id, the duration and how many
/// frames were decoded. A build whose FFmpeg shim is a "pretend success" stub announces a movie that starts and ends
/// immediately (frames=0) — which is exactly what "skipped, not stuck" looks like in a log (W219 stub strategy).
/// </summary>
/// <remarks>
/// The distinction the lines exist for: <c>movie start … frames=0</c> with no matching <c>movie end</c> is "stuck in the
/// movie"; a start/end pair with <c>frames=0</c> is "the stub said the movie was over immediately"; and a start/end pair with
/// a frame count is a real playback.
/// </remarks>
public static class MovieTrace
{
    /// <summary>The start line: id, duration and the frame count the caller knows (0 for a stub).</summary>
    /// <param name="movieId">The movie's identity (a name or an id, whatever the caller logs elsewhere).</param>
    /// <param name="durationMs">The duration the shim reported; 0 or 1 for a "pretend success" stub.</param>
    /// <param name="frames">Frames the player expects; 0 when the shim already reported end of file.</param>
    public static string Start(string movieId, long durationMs, int frames)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(movieId);
        return $"start id={movieId} duration_ms={durationMs} frames={frames}";
    }

    /// <summary>The end line: how the playback ended and how many frames were actually shown.</summary>
    /// <param name="movieId">The movie's identity.</param>
    /// <param name="frames">Frames decoded/shown.</param>
    /// <param name="outcome">Why it ended: <c>end-of-stream</c>, <c>skipped</c>, <c>failed</c>.</param>
    public static string End(string movieId, int frames, string outcome)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(movieId);
        ArgumentException.ThrowIfNullOrWhiteSpace(outcome);
        return $"end id={movieId} frames={frames} outcome={outcome}";
    }
}
