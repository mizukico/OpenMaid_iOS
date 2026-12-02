using System.Runtime.InteropServices;

namespace Ome.Platform.Ios.Media;

/// <summary>
/// The real <c>ome_movie_ffmpeg</c> binding: the nine ABI 4 entry points, called exactly as
/// <c>upstream/native/ome_movie_ffmpeg/ome_movie.h</c> declares them.
/// </summary>
/// <remarks>
/// <para>
/// <b>How the symbols are found on iOS.</b> The shim's archives are linked into the engine's NativeAOT image
/// (<c>platform/ios/Ome.Ios.Native.props</c>: <c>DirectPInvoke</c> + <c>NativeLibrary</c>), so the DllImport library name
/// <c>ome_movie_ffmpeg</c> is resolved by the linker, not by opening a file. That is why the name is not
/// <c>"__Internal"</c>: <c>__Internal</c> names the app's own executable, while the shim lives in <c>OME.dylib</c>, and the
/// <c>DirectPInvoke</c> entry has to match the name the DllImports declare (DECISIONS D-023; the same choice
/// <c>Ome.Engine.Frontend/FfmpegMovieNative.cs</c> makes).
/// </para>
/// <para>
/// <b>Structure and ownership.</b> The handle is a pointer the shim owns; <see cref="MoviePlayer"/> closes it once via
/// <see cref="Close"/>. Every decode is serialised by the player (one thread), matching the engine's lock.
/// </para>
/// </remarks>
public sealed class NativeMovieShim : IMovieNative
{
    /// <summary>The library name the DllImports declare and the props' <c>DirectPInvoke</c> resolves.</summary>
    public const string LibraryName = "ome_movie_ffmpeg";

    /// <summary>The ABI this binding speaks; <c>ome_movie_abi_version</c> must return it.</summary>
    public const uint SupportedAbiVersion = 4;

    /// <inheritdoc />
    public uint AbiVersion() => ome_movie_abi_version();

    /// <inheritdoc />
    public IntPtr Open(byte[] payload, out MovieInfo info, out string? error)
    {
        ArgumentNullException.ThrowIfNull(payload);
        byte[] errorBuffer = new byte[1024];
        int status = ome_movie_open(payload, (nuint)payload.Length, out IntPtr handle,
                                    out NativeMovieInfo native, errorBuffer, (nuint)errorBuffer.Length);
        info = new MovieInfo(native.Width, native.Height, native.StopTimeMs,
                             native.FrameRateNumerator, native.FrameRateDenominator,
                             native.HasAudio != 0, native.AudioSampleRate, native.AudioChannels,
                             native.AudioFrameSamples);
        error = status == 0 ? null : DecodeUtf8(errorBuffer);
        return status == 0 ? handle : IntPtr.Zero;
    }

    /// <inheritdoc />
    public int Seek(IntPtr handle, long positionMs) => ome_movie_seek(handle, positionMs);

    /// <inheritdoc />
    public int DecodeVideo(IntPtr handle, byte[] rgba, out long presentationTimeMs)
    {
        ArgumentNullException.ThrowIfNull(rgba);
        return ome_movie_decode_video(handle, rgba, (nuint)rgba.Length, out presentationTimeMs);
    }

    /// <inheritdoc />
    public int DecodeAudio(IntPtr handle, float[] stereo, int frameCapacity, out int frames,
                           out long presentationTimeMs)
    {
        ArgumentNullException.ThrowIfNull(stereo);
        return ome_movie_decode_audio(handle, stereo, (nuint)frameCapacity, out frames, out presentationTimeMs);
    }

    /// <inheritdoc />
    public string? LastError(IntPtr handle)
    {
        IntPtr text = ome_movie_last_error(handle);
        return text == IntPtr.Zero ? null : Marshal.PtrToStringUTF8(text);
    }

    /// <inheritdoc />
    public void Close(IntPtr handle)
    {
        if (handle != IntPtr.Zero) ome_movie_close(handle);
    }

    /// <summary>
    /// <c>ome_movie_info</c>, ABI 4: nine fields in the header's order. The four ints ahead of the 64-bit field sum to
    /// 16, so a sequential layout places it at offset 16 on 64-bit iOS without padding.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct NativeMovieInfo
    {
        public int Width;
        public int Height;
        public long StopTimeMs;
        public int FrameRateNumerator;
        public int FrameRateDenominator;
        public int HasAudio;
        public int AudioSampleRate;
        public int AudioChannels;
        public int AudioFrameSamples;
    }

    private static string DecodeUtf8(byte[] buffer)
    {
        int length = Array.IndexOf(buffer, (byte)0);
        if (length < 0) length = buffer.Length;
        return System.Text.Encoding.UTF8.GetString(buffer, 0, length);
    }

    [DllImport(LibraryName, EntryPoint = "ome_movie_abi_version", CallingConvention = CallingConvention.Cdecl)]
    private static extern uint ome_movie_abi_version();

    [DllImport(LibraryName, EntryPoint = "ome_movie_open", CallingConvention = CallingConvention.Cdecl)]
    private static extern int ome_movie_open(
        [In] byte[] bytes, nuint length, out IntPtr movie, out NativeMovieInfo info,
        [Out] byte[] errorBuffer, nuint errorBufferSize);

    [DllImport(LibraryName, EntryPoint = "ome_movie_seek", CallingConvention = CallingConvention.Cdecl)]
    private static extern int ome_movie_seek(IntPtr movie, long positionMs);

    [DllImport(LibraryName, EntryPoint = "ome_movie_decode_video", CallingConvention = CallingConvention.Cdecl)]
    private static extern int ome_movie_decode_video(
        IntPtr movie, [Out] byte[] rgba, nuint rgbaSize, out long presentationTimeMs);

    [DllImport(LibraryName, EntryPoint = "ome_movie_decode_audio", CallingConvention = CallingConvention.Cdecl)]
    private static extern int ome_movie_decode_audio(
        IntPtr movie, [Out] float[] stereo, nuint frameCapacity, out int frames, out long presentationTimeMs);

    [DllImport(LibraryName, EntryPoint = "ome_movie_last_error", CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr ome_movie_last_error(IntPtr movie);

    [DllImport(LibraryName, EntryPoint = "ome_movie_close", CallingConvention = CallingConvention.Cdecl)]
    private static extern void ome_movie_close(IntPtr movie);
}
