namespace Ome.Platform.Ios.Media;

/// <summary>
/// The nine <c>ome_movie_ffmpeg</c> entry points (ABI 4) as the port calls them, behind an interface so the player's
/// logic can be tested with a scripted decoder instead of a device.
/// </summary>
/// <remarks>
/// <para>
/// The real implementation is <see cref="NativeMovieShim"/>; the tests pass a fake that can produce frames, chunks, a
/// <c>-3</c> "buffer too small", end of file, or a failure with a message. Buffers are passed as arrays rather than
/// spans so the real binding hands them straight to the C ABI without a copy.
/// </para>
/// <para>
/// Call order is the contract's (§1): <see cref="AbiVersion"/> → <see cref="Open"/> (→ <see cref="Seek"/> when the
/// start position is not zero) → <see cref="DecodeVideo"/>/<see cref="DecodeAudio"/> in a loop → <see cref="LastError"/>
/// only after a status that is neither frame nor end of file nor <c>-3</c> → <see cref="Close"/> once.
/// </para>
/// </remarks>
public interface IMovieNative
{
    /// <summary><c>ome_movie_abi_version</c>: the shim's ABI; must be 4 before anything else is attempted.</summary>
    uint AbiVersion();

    /// <summary>
    /// <c>ome_movie_open</c>: opens a movie from bytes. Returns a non-zero handle on success; on failure returns zero and
    /// <paramref name="error"/> carries the shim's UTF-8 message (already copied to a string).
    /// </summary>
    IntPtr Open(byte[] payload, out MovieInfo info, out string? error);

    /// <summary><c>ome_movie_seek</c>: moves to <paramref name="positionMs"/>; the shim prerolls to the exact place.</summary>
    int Seek(IntPtr handle, long positionMs);

    /// <summary>
    /// <c>ome_movie_decode_video</c>: writes one compact RGBA8 frame into <paramref name="rgba"/> (which is
    /// <c>width*height*4</c> bytes) when the result is <see cref="MovieShimStatus.Frame"/>. The shim has no "required
    /// size" answer here: a <see cref="MovieShimStatus.BufferTooSmall"/> means the caller's frame size was wrong.
    /// </summary>
    int DecodeVideo(IntPtr handle, byte[] rgba, out long presentationTimeMs);

    /// <summary>
    /// <c>ome_movie_decode_audio</c>: writes one block of float32 interleaved stereo into <paramref name="stereo"/> when
    /// the result is <see cref="MovieShimStatus.Frame"/>; <paramref name="frames"/> is the block's frame count, and on
    /// <see cref="MovieShimStatus.BufferTooSmall"/> it is the capacity the shim needs.
    /// </summary>
    int DecodeAudio(IntPtr handle, float[] stereo, int frameCapacity, out int frames, out long presentationTimeMs);

    /// <summary><c>ome_movie_last_error</c>: the shim's message for the last failed call; copied immediately.</summary>
    string? LastError(IntPtr handle);

    /// <summary><c>ome_movie_close</c>: releases the movie; nothing else may be called afterwards.</summary>
    void Close(IntPtr handle);
}
