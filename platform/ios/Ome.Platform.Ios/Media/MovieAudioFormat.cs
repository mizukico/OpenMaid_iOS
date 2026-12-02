namespace Ome.Platform.Ios.Media;

/// <summary>
/// The audio format a movie's track asks for: the rate the mixer must run at, and how far ahead the generator keeps it.
/// </summary>
/// <remarks>
/// <para>
/// The shim reports the file's own rate, and the two works differ: 《创刻的脉动》 is 44.1 kHz, 《魔导巧壳》 has 48 kHz tracks
/// (<c>MVB263A.MPG</c>). Godot's AudioStreamGenerator can run at either rate, but its <c>MixRate</c> has to
/// be the file's, not a constant — playing 48 kHz content through a 44.1 kHz generator resamples and drifts against the
/// master clock the player uses.
/// </para>
/// <para>
/// This type is the one place that decision is made, so it can be tested without a device: the Godot sink takes the format
/// from here, and the clocks derive their seconds from the frame counts that rate implies.
/// </para>
/// </remarks>
public readonly record struct MovieAudioFormat(int SampleRate)
{
    /// <summary>《创刻的脉动》's rate.</summary>
    public const int Rate44100 = 44_100;

    /// <summary>《魔导巧壳》's rate (<c>MVB263A.MPG</c>).</summary>
    public const int Rate48000 = 48_000;

    /// <summary>How far ahead of the device the generator keeps audio, in seconds (the engine uses the same 0.25).</summary>
    public const float BufferSeconds = 0.25f;

    /// <summary>Whether the rate is one of the two the shipped data uses.</summary>
    public bool IsKnownRate => SampleRate is Rate44100 or Rate48000;

    /// <summary>
    /// The format for a movie's rate. Any positive rate is accepted (the shim may report another one from a mod), a
    /// non-positive one is refused rather than silently turned into 44.1 kHz — a wrong rate is worse than a stop.
    /// </summary>
    /// <param name="sampleRate">The rate <c>ome_movie_open</c> reported.</param>
    /// <exception cref="ArgumentOutOfRangeException">A non-positive rate.</exception>
    public static MovieAudioFormat ForMovie(int sampleRate)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sampleRate);
        return new MovieAudioFormat(sampleRate);
    }

    /// <summary>The mixer rate to configure, i.e. the movie's own rate.</summary>
    public int MixRate => SampleRate;

    /// <summary>How many frames one second of this rate holds.</summary>
    public int FramesPerSecond => SampleRate;
}
