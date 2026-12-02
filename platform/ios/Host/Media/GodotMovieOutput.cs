#if OME_IOS_PLATFORM
using System;
using Godot;
using Ome.Platform.Ios.Media;

namespace Ome.Platform.Ios.Host.Media;

/// <summary>
/// Shows the player's frames through Godot: the shim's bytes are already compact, top-down RGBA8, so they go straight into
/// an <see cref="Image"/> and a texture — no conversion and no flip (contract §2; AGF's BGR bottom-up path is a different
/// one and must not be reused).
/// </summary>
/// <remarks>
/// <b>Wiring position.</b> The host creates one of these with the node that displays the movie (a
/// <c>TextureRect</c> above the game canvas), passes it to <see cref="MoviePlayer"/> and calls
/// <c>player.ServiceFrame(clock)</c> once per rendered frame — the engine's own rhythm
/// (<c>upstream/godot/Movies.Playback.cs</c>). The engine plays movies itself today; this sink is what the iOS host uses
/// once the engine's playback is routed through <see cref="MoviePlayer"/> (see internal docs MOVIE-CONTRACT §7).
/// </remarks>
public sealed class GodotImageSink : IImageSink
{
    private readonly TextureRect _target;
    private ImageTexture? _texture;

    /// <summary>Shows frames on <paramref name="target"/>'s texture.</summary>
    public GodotImageSink(TextureRect target) => _target = target ?? throw new ArgumentNullException(nameof(target));

    /// <summary>How many frames reached the screen; the host logs it when a movie ends.</summary>
    public int FramesShown { get; private set; }

    /// <inheritdoc />
    public void Show(MovieFrame frame)
    {
        Image image = Image.CreateFromData(frame.Width, frame.Height, false, Image.Format.Rgba8, frame.Rgba);
        _texture = ImageTexture.CreateFromImage(image);
        _target.Texture = _texture;
        FramesShown++;
    }

    /// <inheritdoc />
    public void Clear()
    {
        _target.Texture = null;
        _texture = null;
    }
}

/// <summary>
/// Plays the player's audio through an <see cref="AudioStreamGenerator"/> at the movie's own sample rate: the shim hands
/// over float32 interleaved stereo, which becomes the generator's <see cref="Vector2"/> frames — not an
/// <c>AudioStreamWAV</c>, which is for a whole file (contract §3).
/// </summary>
/// <remarks>
/// <b>Wiring position.</b> One player node owned by the host, with <see cref="AudioSinkClock"/> as the clock the player is
/// serviced with. <see cref="HeardSeconds"/> is what the contract calls the master clock: playback position plus the
/// time since the last mix, minus the output latency.
/// </remarks>
public sealed class GodotAudioSink : IAudioSink
{
    /// <summary>The buffer the generator keeps ahead of the device, in seconds (the engine uses the same 0.25).</summary>
    private const float GeneratorBufferSeconds = 0.25f;

    private readonly AudioStreamPlayer _player;
    private readonly int _sampleRate;
    private AudioStreamGeneratorPlayback? _playback;
    private Vector2[] _scratch = [];

    /// <summary>Prepares <paramref name="player"/> with a generator at the movie's own sample rate.</summary>
    /// <param name="player">The host's audio player node; its stream is replaced.</param>
    /// <param name="sampleRate">
    /// The rate <c>ome_movie_open</c> reported: 44,100 for 《创刻的脉动》, 48,000 for 《魔导巧壳》's tracks. It is used as the
    /// generator's mix rate — a constant here would resample 48 kHz content and drift against the audio master clock.
    /// </param>
    public GodotAudioSink(AudioStreamPlayer player, int sampleRate)
    {
        ArgumentNullException.ThrowIfNull(player);
        MovieAudioFormat format = MovieAudioFormat.ForMovie(sampleRate);
        _player = player;
        _sampleRate = format.SampleRate;
        _player.Stream = new AudioStreamGenerator
        {
            MixRate = format.MixRate,
            BufferLength = GeneratorBufferSeconds,
        };
    }

    /// <inheritdoc />
    public int QueuedFrames => _playback?.GetFramesAvailable() ?? 0;

    /// <inheritdoc />
    public double HeardSeconds
    {
        get
        {
            if (_playback is null) return 0;
            double position = _playback.GetPlaybackPosition() + AudioServer.GetTimeSinceLastMix()
                              - AudioServer.GetOutputLatency();
            return Math.Max(0, position);
        }
    }

    /// <summary>How many blocks were pushed; the host logs it with the frame count when a movie ends.</summary>
    public int PushedBlocks { get; private set; }

    /// <inheritdoc />
    public void Push(ReadOnlySpan<float> interleaved, int frames)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(frames);
        if (_playback is null) return;                        // not started yet: the player starts on the first block
        if (_scratch.Length < frames) _scratch = new Vector2[frames];
        for (int frame = 0; frame < frames; frame++)
            _scratch[frame] = new Vector2(interleaved[frame * 2], interleaved[frame * 2 + 1]);
        _playback.PushBuffer(_scratch.AsSpan(0, frames).ToArray());
        PushedBlocks++;
    }

    /// <inheritdoc />
    public void Start()
    {
        if (_playback is not null) return;
        _player.Play();
        _playback = _player.GetStreamPlayback() as AudioStreamGeneratorPlayback;
        _ = _sampleRate;
    }

    /// <inheritdoc />
    public void Stop()
    {
        _player.Stop();
        _playback = null;
    }

    /// <inheritdoc />
    public void Clear()
    {
        _playback?.ClearBuffer();
    }
}
#endif
