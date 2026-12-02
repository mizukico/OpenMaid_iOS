namespace Ome.Platform.Ios.Media;

/// <summary>Where a movie's playback is in its life: the host may only ask a player in one of these states to do the
/// thing that state allows, and a failed player stays failed with the reason a report can quote.</summary>
public enum MovieState
{
    /// <summary>No movie has been opened.</summary>
    Idle,

    /// <summary>A movie is open and its first frame has not been shown yet.</summary>
    Opening,

    /// <summary>Playing: the host services the player once per rendered frame and takes the latest frame.</summary>
    Playing,

    /// <summary>Paused: the picture stays, the clock does not advance, no more frames are decoded.</summary>
    Paused,

    /// <summary>The whole movie has been delivered (video end of file, audio end of file and all submitted).</summary>
    Ended,

    /// <summary>Something was refused or failed; <see cref="MoviePlayer.FailureReason"/> says what.</summary>
    Failed,
}

/// <summary>
/// What the shim's <c>ome_movie_open</c> reports: the nine fields of <c>ome_movie_info</c> (ABI 4), plus the
/// validation the contract demands before a single frame is decoded.
/// </summary>
/// <param name="Width">Picture width in pixels; must be positive.</param>
/// <param name="Height">Picture height in pixels; must be positive.</param>
/// <param name="StopTimeMs">Duration in milliseconds; must be positive.</param>
/// <param name="FrameRateNumerator">Frame rate numerator (60 for 60/1 in the target data).</param>
/// <param name="FrameRateDenominator">Frame rate denominator (1).</param>
/// <param name="HasAudio">Whether the file carries an audio track.</param>
/// <param name="AudioSampleRate">Audio sample rate in Hz; positive when <paramref name="HasAudio"/>.</param>
/// <param name="AudioChannels">Channels; the shim guarantees stereo, so this must be 2 when there is audio.</param>
/// <param name="AudioFrameSamples">Frames per decoded audio block; positive when there is audio.</param>
public readonly record struct MovieInfo(
    int Width,
    int Height,
    long StopTimeMs,
    int FrameRateNumerator,
    int FrameRateDenominator,
    bool HasAudio,
    int AudioSampleRate,
    int AudioChannels,
    int AudioFrameSamples)
{
    /// <summary>The problem with this metadata, or null when it is usable (contract §1's constraints).</summary>
    public string? Validate()
    {
        if (Width <= 0 || Height <= 0) return $"picture size {Width}x{Height} is not usable";
        if (StopTimeMs <= 0) return $"duration {StopTimeMs} ms is not usable";
        if (!HasAudio) return null;
        if (AudioChannels != 2) return $"shim promised stereo, got {AudioChannels} channels";
        if (AudioSampleRate <= 0) return $"audio sample rate {AudioSampleRate} Hz is not usable";
        if (AudioFrameSamples <= 0) return $"audio block {AudioFrameSamples} frames is not usable";
        return null;
    }

    /// <summary>Bytes one RGBA frame occupies: the shim writes compact, top-down RGBA8 (contract §2).</summary>
    public int FrameBytes => Width * Height * 4;
}

/// <summary>One decoded picture: compact top-down RGBA8, exactly what the shim produced — no conversion here.</summary>
/// <param name="Width">Width in pixels.</param>
/// <param name="Height">Height in pixels.</param>
/// <param name="Rgba">The pixels, <c>width * height * 4</c> bytes, row stride <c>width * 4</c>.</param>
/// <param name="PresentationTimeMs">The shim's timestamp for this frame, in milliseconds.</param>
public readonly record struct MovieFrame(int Width, int Height, byte[] Rgba, long PresentationTimeMs)
{
    /// <summary>The frame the contract's <c>MVE001A</c>/<c>MVB004</c> vectors hash, for a device-side comparison.</summary>
    public string RgbaSha256() => Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(Rgba));
}

/// <summary>The shim's return codes (ABI 4, <c>ome_movie.h</c>).</summary>
public static class MovieShimStatus
{
    /// <summary>End of the stream; nothing more will be decoded.</summary>
    public const int EndOfFile = 0;

    /// <summary>A frame/chunk was produced.</summary>
    public const int Frame = 1;

    /// <summary>The caller's buffer was too small; the shim reports what it needs and the call is retried.</summary>
    public const int BufferTooSmall = -3;

    /// <summary>Anything else is a failure; the message comes from <c>ome_movie_last_error</c>.</summary>
    public const int Error = -1;
}
