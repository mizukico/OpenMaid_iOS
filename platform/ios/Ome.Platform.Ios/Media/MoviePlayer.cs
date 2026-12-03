namespace Ome.Platform.Ios.Media;

/// <summary>
/// The port's managed movie player: it drives the nine shim entry points in the contract's order and turns what the shim
/// returns into pictures and queued audio, with the contract's timing rules (audio is the master clock, no frame is
/// dropped, the first frame is exempt from the clock, the first PCM block waits for the first picture).
/// </summary>
/// <remarks>
/// <para>
/// <b>Who calls what.</b> The host calls <see cref="Play"/>, then once per rendered frame
/// <see cref="ServiceFrame(IPlaybackClock)"/>, taking the picture with <see cref="TryTakeFrame(out MovieFrame)"/> (or
/// receiving it through <see cref="IImageSink"/> when one was supplied) — exactly the rhythm the engine already uses
/// (<c>Movies.Playback.cs</c>). Nothing here reads a wall clock: the caller passes the clock, so with an audio track it
/// is <see cref="AudioSinkClock"/> and without one it is the host's own stopwatch.
/// </para>
/// <para>
/// <b>Why it is a separate type.</b> The engine's session is not unit-testable off a device: it owns threads and P/Invoke.
/// The contract's rules are testable, so they live here against <see cref="IMovieNative"/> — a fake decoder can produce
/// frames, chunks, a <c>-3</c>, an error string or end of file on demand.
/// </para>
/// <para>
/// <b>No drops.</b> At most one decoded frame waits for its timestamp (<c>_pendingFrame</c>); a frame that is due replaces
/// the slot the host has not taken yet (<c>_latestFrame</c>) — that is the engine's "replace the latest frame" rule, not a
/// decision to skip decode work.
/// </para>
/// </remarks>
public sealed class MoviePlayer : IDisposable
{
    /// <summary>How many audio blocks one <see cref="ServiceFrame(IPlaybackClock)"/> may decode, so a frame call cannot
    /// stall on a long audio catch-up.</summary>
    private const int MaxAudioBlocksPerService = 8;

    /// <summary>How many times a <c>-3</c> answer may grow the buffer and be retried before it is treated as a failure.</summary>
    private const int MaxBufferGrowthRetries = 4;

    private readonly IMovieNative _native;
    private readonly IAudioSink _audio;
    private readonly IImageSink? _images;

    private IntPtr _handle;
    private MovieInfo _info;
    private byte[] _videoBuffer = [];
    private float[] _audioBuffer = [];
    private int _audioCapacityFrames;

    private MovieFrame? _pendingFrame;
    private MovieFrame? _latestFrame;
    private float[]? _heldAudio;
    private int _heldAudioFrames;

    private long? _originMs;
    private bool _videoEnded;
    private bool _audioEnded;
    private bool _firstFrameShown;
    private bool _firstFrameReleased;
    private int _videoDecodeCalls;
    private int _audioDecodeCalls;
    private bool _disposed;

    /// <summary>Creates a player over a shim, an audio sink and (optionally) a picture sink.</summary>
    /// <param name="native">The shim, real on a device and scripted in tests.</param>
    /// <param name="audio">The device queue the shim's float32 stereo blocks go into.</param>
    /// <param name="images">When given, due frames are pushed to it; otherwise the host pulls with
    /// <see cref="TryTakeFrame(out MovieFrame)"/>.</param>
    public MoviePlayer(IMovieNative native, IAudioSink audio, IImageSink? images = null)
    {
        _native = native ?? throw new ArgumentNullException(nameof(native));
        _audio = audio ?? throw new ArgumentNullException(nameof(audio));
        _images = images;
    }

    /// <summary>Where playback is; one of the <see cref="MovieState"/> values.</summary>
    public MovieState State { get; private set; } = MovieState.Idle;

    /// <summary>The opened movie's metadata; only meaningful once <see cref="Open"/> succeeded.</summary>
    public MovieInfo Info => _info;

    /// <summary>Why the player is in <see cref="MovieState.Failed"/>, in words a support report can quote.</summary>
    public string? FailureReason { get; private set; }

    /// <summary>How many times <c>ome_movie_decode_video</c> has been called: the "decode only when needed" evidence.</summary>
    public int VideoDecodeCalls => _videoDecodeCalls;

    /// <summary>How many times <c>ome_movie_decode_audio</c> has been called.</summary>
    public int AudioDecodeCalls => _audioDecodeCalls;

    /// <summary>The queue cap the contract sets: half a second of audio, or twice the shim's block, whichever is larger.</summary>
    public int AudioQueueCapFrames => _audioCapacityFrames;

    /// <summary>Whether a decoded frame is waiting for its timestamp.</summary>
    public bool HasPendingFrame => _pendingFrame is not null;

    /// <summary>Whether a due frame is waiting for the host to take it.</summary>
    public bool HasLatestFrame => _latestFrame is not null;

    /// <summary>
    /// Opens a movie: one ABI check (<c>== 4</c>), one <c>ome_movie_open</c>, an optional seek, then metadata validation.
    /// </summary>
    /// <param name="payload">The whole movie file, as read from the game data.</param>
    /// <param name="initialPositionMs">Start position; when positive the player seeks before decoding (contract §1 #3).</param>
    /// <returns>Whether the movie is open; a refusal leaves the player <see cref="MovieState.Failed"/> with the reason.</returns>
    public bool Open(byte[] payload, long initialPositionMs = 0)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(payload);
        if (State is not (MovieState.Idle or MovieState.Failed))
            throw new InvalidOperationException($"a movie is already open (state {State})");

        State = MovieState.Opening;
        FailureReason = null;
        ResetStreamState();

        // The shim's first two calls are the ones a stubbed or missing library hits: a missing symbol surfaces here as a
        // DllNotFoundException. It becomes a failure state with a reason rather than an exception out of Open, so the host's
        // one degradation point (MovieFallback) has a state to look at (W219).
        uint abi;
        try
        {
            abi = _native.AbiVersion();
        }
        catch (Exception error)
        {
            return Fail($"the movie shim's ABI call failed: {error.GetType().Name}: {error.Message}");
        }

        if (abi != 4) return Fail($"shim ABI is {abi}, the port speaks ABI 4");

        IntPtr handle;
        MovieInfo info;
        string? openError;
        try
        {
            handle = _native.Open(payload, out info, out openError);
        }
        catch (Exception error)
        {
            return Fail($"ome_movie_open threw {error.GetType().Name}: {error.Message}");
        }

        if (handle == IntPtr.Zero) return Fail(openError is { Length: > 0 } ? openError : "ome_movie_open failed");

        _handle = handle;
        _info = info;
        if (info.Validate() is { } problem) return Fail(problem);

        _videoBuffer = new byte[info.FrameBytes];
        // No track means the audio side is already finished; the end rule then depends on the video alone.
        _audioEnded = !info.HasAudio;
        if (info.HasAudio)
        {
            _audioCapacityFrames = Math.Max(info.AudioSampleRate / 2, info.AudioFrameSamples * 2);
            _audioBuffer = new float[info.AudioFrameSamples * 2];
        }

        // Contract §1 #3: no seek when the start is zero, one seek otherwise, before any decode.
        if (initialPositionMs > 0 && _native.Seek(handle, initialPositionMs) != 0)
            return Fail(_native.LastError(handle) ?? $"ome_movie_seek({initialPositionMs} ms) failed");

        // The movie is open but its first picture has not been shown: that is the Opening state, and the host moves on
        // with Play(). Nothing is decoded before that, so a paused-open movie costs nothing.
        State = MovieState.Opening;
        return true;
    }

    /// <summary>Starts or resumes playback. From <see cref="MovieState.Ended"/> use <see cref="Replay"/>.</summary>
    /// <returns>Whether playback is now running.</returns>
    public bool Play()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        switch (State)
        {
            case MovieState.Opening:
            case MovieState.Paused:
                State = MovieState.Playing;
                // The device is started by the first queued block, not here: contract §3 waits for the first picture.
                return true;
            case MovieState.Playing:
                return true;
            default:
                return false;
        }
    }

    /// <summary>Pauses: the picture stays, the clock and the audio device stop, no more frames are decoded.</summary>
    public void Pause()
    {
        if (State != MovieState.Playing) return;
        State = MovieState.Paused;
        _audio.Stop();
    }

    /// <summary>
    /// One host frame: releases a due frame, decodes the next one when nothing is waiting, and keeps the audio queue up to
    /// its cap. Called once per rendered frame, before the picture is taken.
    /// </summary>
    /// <param name="clock">Playback time; <see cref="AudioSinkClock"/> when there is a track, the host's stopwatch
    /// otherwise.</param>
    public void ServiceFrame(IPlaybackClock clock)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(clock);
        if (State != MovieState.Playing) return;

        long clockMs = (long)Math.Round(clock.PositionSeconds * 1000.0);

        // 1. Decode the next frame only when no frame is waiting: "decode on demand", one frame ahead at most.
        if (_pendingFrame is null && !_videoEnded) DecodeVideoFrame();

        // 2. A due frame becomes the one the host will show; nothing decides to skip it.
        if (_pendingFrame is { } pending && IsDue(pending, clockMs))
        {
            _latestFrame = pending;
            _pendingFrame = null;
            _firstFrameReleased = true;
            if (_images is not null) Present(pending);
        }

        // 3. Keep the audio queue full up to the cap; the decoder is the backpressure, not the caller.
        PumpAudio();

        // 4. The end is three facts, not one (contract §4): video EOF, audio EOF, and everything submitted.
        if (State == MovieState.Playing && _videoEnded && _audioEnded && _audio.QueuedFrames == 0)
        {
            State = MovieState.Ended;
            _audio.Stop();
            _images?.Clear();
        }
    }

    /// <summary>
    /// Takes the frame the host should show now, if a new one is due; the host keeps showing the previous one when this
    /// returns false (contract §4's <c>TryTakeFrame</c>).
    /// </summary>
    /// <param name="frame">The frame to show, compact top-down RGBA8.</param>
    /// <returns>Whether a new frame was handed over.</returns>
    public bool TryTakeFrame(out MovieFrame frame)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_images is not null)
            throw new InvalidOperationException("this player pushes frames to its IImageSink; do not pull as well");

        if (_latestFrame is not { } latest)
        {
            frame = default;
            return false;
        }

        frame = latest;
        _latestFrame = null;
        MarkFirstFrameShown();
        return true;
    }

    /// <summary>
    /// Restarts from the beginning: one <c>ome_movie_seek(0)</c>, the stream state cleared, playback running again.
    /// </summary>
    /// <returns>Whether the replay started.</returns>
    public bool Replay()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_handle == IntPtr.Zero) return false;
        if (_native.Seek(_handle, 0) != 0)
            return Fail(_native.LastError(_handle) ?? "ome_movie_seek(0) failed");

        ResetStreamState();
        _audio.Clear();
        State = MovieState.Playing;
        return true;
    }

    /// <summary>Closes the shim's movie (once) and stops the device. Frames already decoded are dropped.</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _audio.Stop();
        _audio.Clear();
        if (_handle != IntPtr.Zero)
        {
            _native.Close(_handle);
            _handle = IntPtr.Zero;
        }

        _pendingFrame = null;
        _latestFrame = null;
        _heldAudio = null;
        State = MovieState.Idle;
    }

    private void ResetStreamState()
    {
        _videoEnded = false;
        _audioEnded = false;
        _firstFrameShown = false;
        _firstFrameReleased = false;
        _originMs = null;
        _pendingFrame = null;
        _latestFrame = null;
        _heldAudio = null;
        _heldAudioFrames = 0;
        _videoDecodeCalls = 0;
        _audioDecodeCalls = 0;
    }

    /// <summary>
    /// Whether a frame may be shown now: the first frame always (contract §4's exemption), every later frame once the
    /// clock has reached its timestamp measured from the first frame (the engine normalises the origin that way).
    /// </summary>
    private bool IsDue(MovieFrame frame, long clockMs)
    {
        _originMs ??= frame.PresentationTimeMs;
        // Only the first frame of the stream is exempt; once it has been released, the clock decides.
        if (!_firstFrameReleased) return true;
        return frame.PresentationTimeMs - _originMs.Value <= clockMs;
    }

    private void DecodeVideoFrame()
    {
        _videoDecodeCalls++;
        int status = _native.DecodeVideo(_handle, _videoBuffer, out long ptsMs);
        switch (status)
        {
            case MovieShimStatus.Frame:
                // The shim writes into the caller's buffer, so the frame handed out is a copy: the next decode must not
                // overwrite a picture the host is still showing. (The engine's session copies for the same reason.)
                byte[] pixels = new byte[_videoBuffer.Length];
                Array.Copy(_videoBuffer, pixels, pixels.Length);
                _pendingFrame = new MovieFrame(_info.Width, _info.Height, pixels, ptsMs);
                return;
            case MovieShimStatus.EndOfFile:
                _videoEnded = true;
                return;
            case MovieShimStatus.BufferTooSmall:
                // No "required size" answer exists for video: the buffer is exactly width*height*4 by definition.
                Fail($"ome_movie_decode_video wants a larger buffer than {_videoBuffer.Length} bytes "
                     + $"(frame {_info.Width}x{_info.Height})");
                return;
            default:
                Fail(_native.LastError(_handle) ?? $"ome_movie_decode_video returned {status}");
                return;
        }
    }

    private void PumpAudio()
    {
        if (!_info.HasAudio || _audioEnded || State != MovieState.Playing) return;
        // One held block is the whole budget until it is pushed: decoding on would overwrite it.
        if (_heldAudio is not null) return;

        int blocks = 0;
        while (_audio.QueuedFrames < _audioCapacityFrames && blocks < MaxAudioBlocksPerService)
        {
            if (!DecodeAudioBlock()) return;
            blocks++;
            // The block just decoded is now held (first picture not up yet): stop instead of overwriting it.
            if (_heldAudio is not null) return;
        }
    }

    /// <summary>Decodes and (once the first picture is up) queues one block. Returns false when decoding ended or failed.</summary>
    private bool DecodeAudioBlock()
    {
        int capacity = _info.AudioFrameSamples;

        for (int attempt = 0; attempt <= MaxBufferGrowthRetries; attempt++)
        {
            if (_audioBuffer.Length < capacity * 2) _audioBuffer = new float[capacity * 2];
            _audioDecodeCalls++;
            int status = _native.DecodeAudio(_handle, _audioBuffer, capacity, out int frames, out long ptsMs);
            switch (status)
            {
                case MovieShimStatus.Frame when frames > 0 && frames <= capacity:
                    SubmitAudio(_audioBuffer, frames);
                    return true;
                case MovieShimStatus.EndOfFile:
                    _audioEnded = true;
                    return false;
                case MovieShimStatus.BufferTooSmall when frames > capacity:
                    capacity = frames;   // the shim reports the capacity it needs, in frames
                    continue;
                default:
                    Fail(_native.LastError(_handle) ?? $"ome_movie_decode_audio returned {status}");
                    return false;
            }
        }

        Fail("the shim kept asking for a larger audio buffer");
        return false;
    }

    private void SubmitAudio(float[] buffer, int frames)
    {
        // Contract §3: the first block waits until the first picture is on screen, so decode start-up does not eat the
        // opening sound. Holding one block is enough: the device queue is not started before then either.
        if (!_firstFrameShown)
        {
            _heldAudio ??= new float[frames * 2];
            if (_heldAudio.Length < frames * 2) _heldAudio = new float[frames * 2];
            Array.Copy(buffer, _heldAudio, frames * 2);
            _heldAudioFrames = frames;
            return;
        }

        _audio.Start();
        _audio.Push(buffer.AsSpan(0, frames * 2), frames);
    }

    private void MarkFirstFrameShown()
    {
        if (_firstFrameShown) return;
        _firstFrameShown = true;
        if (!_info.HasAudio || _heldAudio is null) return;
        _audio.Start();
        _audio.Push(_heldAudio.AsSpan(0, _heldAudioFrames * 2), _heldAudioFrames);
        _heldAudio = null;
        _heldAudioFrames = 0;
    }

    private void Present(MovieFrame frame)
    {
        _images!.Show(frame);
        MarkFirstFrameShown();
    }

    private bool Fail(string reason)
    {
        FailureReason = reason;
        State = MovieState.Failed;
        _videoEnded = true;
        _audioEnded = true;
        _pendingFrame = null;
        _latestFrame = null;
        return false;
    }
}
