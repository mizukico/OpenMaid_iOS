namespace Ome.Platform.Ios.Media;

/// <summary>
/// The picture side of playback: where a decoded frame goes once the clock releases it. Godot's implementation is
/// <c>Host/GodotMovieOutput.cs</c> (<c>Image.CreateFromData(…, Rgba8)</c> → <c>ImageTexture</c>); the tests use a
/// recording fake.
/// </summary>
public interface IImageSink
{
    /// <summary>Shows one frame. The bytes are compact top-down RGBA8 and must not be converted again.</summary>
    void Show(MovieFrame frame);

    /// <summary>Clears the picture when playback ends or is disposed (a stopped movie must not leave the last frame up).</summary>
    void Clear();
}

/// <summary>
/// The sound side of playback: the queue of decoded float32 interleaved stereo blocks that the platform's audio device
/// drains, and the position it has actually played — the contract's master clock when the movie has a track.
/// </summary>
public interface IAudioSink
{
    /// <summary>Frames currently queued and not yet played; the player keeps this below the contract's cap.</summary>
    int QueuedFrames { get; }

    /// <summary>Seconds the device has actually played, minus the output latency (contract §3).</summary>
    double HeardSeconds { get; }

    /// <summary>Queues one block of interleaved stereo; <paramref name="frames"/> is its frame count.</summary>
    void Push(ReadOnlySpan<float> interleaved, int frames);

    /// <summary>Drops whatever is queued, for a seek or a replay.</summary>
    void Clear();

    /// <summary>Starts the device (the first block is queued only after the first picture is shown).</summary>
    void Start();

    /// <summary>Stops the device when playback ends or pauses; the queue is kept unless cleared.</summary>
    void Stop();
}

/// <summary>
/// Where playback is in time. With an audio track it is the device's heard position (<see cref="AudioSinkClock"/>);
/// without one it is the host's wall clock. The player never reads either itself, so a test can drive time by hand.
/// </summary>
public interface IPlaybackClock
{
    /// <summary>Seconds of playback delivered so far, measured from the first frame.</summary>
    double PositionSeconds { get; }
}

/// <summary>The master clock a movie with a track uses: what the audio device has actually played.</summary>
public sealed class AudioSinkClock : IPlaybackClock
{
    private readonly IAudioSink _sink;

    /// <summary>Wraps the sink whose <see cref="IAudioSink.HeardSeconds"/> is the clock.</summary>
    public AudioSinkClock(IAudioSink sink) => _sink = sink ?? throw new ArgumentNullException(nameof(sink));

    /// <inheritdoc />
    public double PositionSeconds => _sink.HeardSeconds;
}
