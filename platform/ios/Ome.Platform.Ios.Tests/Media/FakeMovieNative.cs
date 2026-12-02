using Ome.Platform.Ios.Media;

namespace Ome.Platform.Ios.Tests.Media;

/// <summary>
/// A scripted <c>ome_movie_ffmpeg</c>: it hands out the frames and audio blocks a test lists, can answer <c>-3</c> once so
/// the growth path runs, can fail at a chosen call with a message, and records every call in order so the contract's
/// sequence can be asserted.
/// </summary>
internal sealed class FakeMovieNative : IMovieNative
{
    /// <summary>What <c>ome_movie_abi_version</c> answers; 4 is the contract's version.</summary>
    public uint Abi { get; set; } = 4;

    /// <summary>What <c>ome_movie_open</c> reports for a good movie.</summary>
    public MovieInfo Info { get; set; } = new(64, 32, 2_000, 60, 1, HasAudio: false,
                                              AudioSampleRate: 0, AudioChannels: 0, AudioFrameSamples: 0);

    /// <summary>Whether open succeeds; when false <see cref="OpenError"/> is reported.</summary>
    public bool OpenSucceeds { get; set; } = true;

    /// <summary>The message a refused open carries.</summary>
    public string? OpenError { get; set; } = "cannot open: not a movie";

    /// <summary>Timestamps of the frames to hand out, in order; an empty list means end of file.</summary>
    public List<long> VideoPtsMs { get; } = [];

    /// <summary>Audio blocks to hand out: (frames, pts).</summary>
    public List<(int Frames, long PtsMs)> AudioChunks { get; } = [];

    /// <summary>1-based <c>ome_movie_decode_video</c> call that answers <c>-3</c>, or -1.</summary>
    public int VideoTooSmallAtCall { get; set; } = -1;

    /// <summary>1-based video decode call that fails, or -1.</summary>
    public int VideoErrorAtCall { get; set; } = -1;

    /// <summary>1-based audio decode call that answers <c>-3</c> with <see cref="RequiredAudioCapacity"/>, or -1.</summary>
    public int AudioTooSmallAtCall { get; set; } = -1;

    /// <summary>1-based audio decode call that fails, or -1.</summary>
    public int AudioErrorAtCall { get; set; } = -1;

    /// <summary>The capacity a <c>-3</c> audio answer asks for, in frames.</summary>
    public int RequiredAudioCapacity { get; set; } = 4_096;

    /// <summary>What <c>ome_movie_last_error</c> answers.</summary>
    public string? ErrorMessage { get; set; } = "shim exploded: bad bitstream";

    /// <summary>Every symbol called, in order ("abi_version", "seek(0)", "decode_video", ...).</summary>
    public List<string> Calls { get; } = [];

    /// <summary>The positions passed to <c>ome_movie_seek</c>.</summary>
    public List<long> Seeks { get; } = [];

    /// <summary>How many times each decode was called.</summary>
    public int VideoCalls { get; private set; }

    /// <inheritdoc cref="VideoCalls" />
    public int AudioCalls { get; private set; }

    /// <summary>Whether <c>ome_movie_close</c> has been called.</summary>
    public bool Closed { get; private set; }

    /// <summary>The capacity the last audio decode was given, in frames: the growth evidence.</summary>
    public int LastAudioCapacity { get; private set; }

    /// <inheritdoc />
    public uint AbiVersion()
    {
        Calls.Add("abi_version");
        return Abi;
    }

    /// <inheritdoc />
    public IntPtr Open(byte[] payload, out MovieInfo info, out string? error)
    {
        Calls.Add($"open({payload.Length} bytes)");
        info = Info;
        error = OpenSucceeds ? null : OpenError;
        return OpenSucceeds ? (IntPtr)0x1234 : IntPtr.Zero;
    }

    /// <inheritdoc />
    public int Seek(IntPtr handle, long positionMs)
    {
        Calls.Add($"seek({positionMs})");
        Seeks.Add(positionMs);
        return 0;
    }

    /// <inheritdoc />
    public int DecodeVideo(IntPtr handle, byte[] rgba, out long presentationTimeMs)
    {
        Calls.Add("decode_video");
        VideoCalls++;
        presentationTimeMs = 0;
        if (VideoTooSmallAtCall == VideoCalls) return MovieShimStatus.BufferTooSmall;
        if (VideoErrorAtCall == VideoCalls) return MovieShimStatus.Error;
        if (VideoPtsMs.Count == 0) return MovieShimStatus.EndOfFile;

        presentationTimeMs = VideoPtsMs[0];
        VideoPtsMs.RemoveAt(0);
        // A recognisable fill per frame, so a test can tell which frame it got.
        byte marker = (byte)(presentationTimeMs % 251);
        Array.Fill(rgba, marker);
        return MovieShimStatus.Frame;
    }

    /// <inheritdoc />
    public int DecodeAudio(IntPtr handle, float[] stereo, int frameCapacity, out int frames,
                           out long presentationTimeMs)
    {
        Calls.Add("decode_audio");
        AudioCalls++;
        LastAudioCapacity = frameCapacity;
        frames = 0;
        presentationTimeMs = 0;
        if (AudioTooSmallAtCall == AudioCalls)
        {
            frames = RequiredAudioCapacity;
            return MovieShimStatus.BufferTooSmall;
        }

        if (AudioErrorAtCall == AudioCalls) return MovieShimStatus.Error;
        if (AudioChunks.Count == 0) return MovieShimStatus.EndOfFile;

        (int blockFrames, long pts) = AudioChunks[0];
        AudioChunks.RemoveAt(0);
        frames = blockFrames;
        presentationTimeMs = pts;
        int samples = Math.Min(blockFrames * 2, stereo.Length);
        for (int index = 0; index < samples; index++) stereo[index] = (float)index;
        return MovieShimStatus.Frame;
    }

    /// <inheritdoc />
    public string? LastError(IntPtr handle)
    {
        Calls.Add("last_error");
        return ErrorMessage;
    }

    /// <inheritdoc />
    public void Close(IntPtr handle)
    {
        Calls.Add("close");
        Closed = true;
    }
}
