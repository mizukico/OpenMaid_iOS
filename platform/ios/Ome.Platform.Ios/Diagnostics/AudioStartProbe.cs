namespace Ome.Platform.Ios.Diagnostics;

/// <summary>
/// Decides whether the prologue's <c>audio-start</c> beat really happened, from the two signals the platform can observe:
/// the movie sink's heard time and the mixer's bus peak. Pure, so "not observed" is a tested answer rather than a guess.
/// </summary>
/// <remarks>
/// <para>
/// <b>Why two signals.</b> The prologue's audio can come from two places: the movie player's audio sink
/// (whose heard time only advances when the device has actually consumed pushed frames) or the engine's own BGM through
/// Godot's mixer (whose master bus reports a peak level). Either one being non-silent is proof that the app is producing
/// sound; neither being present is reported as <c>not observed</c>, never as a pass.
/// </para>
/// <para>
/// <b>What is not proof.</b> "The stream was started" and "Play() was called" are statements about intent, not about
/// sound: a silent mix, a muted device or a bus at −inf all look identical from there. The thresholds below are the whole
/// difference between a real check and a rubber stamp.
/// </para>
/// </remarks>
public static class AudioStartProbe
{
    /// <summary>A bus peak at or below this is silence: −60 dB is the floor Godot reports for a quiet bus.</summary>
    public const double SilenceDb = -60.0;

    /// <summary>What was observed: whether any signal proves sound, and the sentence to log.</summary>
    /// <param name="Observed">True when at least one signal was above its threshold.</param>
    /// <param name="Detail">What proved it, or why nothing did.</param>
    public readonly record struct Evidence(bool Observed, string Detail);

    /// <summary>Decides from the movie sink's heard time and the mixer's peak level.</summary>
    /// <param name="movieHeardSeconds">Seconds the movie sink's device has played; 0 when nothing was pushed or nothing played.</param>
    /// <param name="busPeakDb">The loudest bus peak seen, in dB; <see cref="SilenceDb"/> or lower means silence.</param>
    /// <returns>The evidence; <see cref="Evidence.Observed"/> false means the beat is unproven.</returns>
    public static Evidence Decide(double movieHeardSeconds, double busPeakDb)
    {
        if (movieHeardSeconds > 0)
            return new Evidence(true, $"movie sink heard {movieHeardSeconds:0.###}s");

        if (busPeakDb > SilenceDb)
            return new Evidence(true, $"bus peak {busPeakDb:0.#} dB");

        return new Evidence(false,
            $"no audible signal: movie sink silent, bus peak {busPeakDb:0.#} dB (silence is {SilenceDb:0.#} dB)");
    }
}
