using Ome.Platform.Ios.Diagnostics;
using Ome.Platform.Ios.Media;

namespace Ome.Platform.Ios.Tests.Media;

/// <summary>
/// A build without the FFmpeg shim (or with a broken movie file) must degrade: one warning, no exception, and the rest of the
/// game — the prologue's text and pictures — carries on (W219).
/// </summary>
public sealed class MovieFallbackTests
{
    private static MovieInfo Info() => new(1024, 576, 5_000, 60, 1, HasAudio: false, 0, 0, 0);

    [Fact]
    public void AMissingShimSymbolBecomesAWarningNotAnException()
    {
        var native = new ThrowingNative(new DllNotFoundException("ome_movie_open"));
        using var player = new MoviePlayer(native, new FakeAudioSink());

        MovieOpenAttempt attempt = MovieFallback.TryOpen(player, [1, 2, 3]);

        Assert.False(attempt.Opened);
        Assert.StartsWith(MovieFallback.WarningPrefix, attempt.Warning);
        Assert.Contains("DllNotFoundException", attempt.Warning);
        Assert.Contains("continues without the movie", attempt.Warning);
    }

    [Fact]
    public void AnAbiMismatchIsTheSameKindOfDegradation()
    {
        var native = new FakeMovieNative { Info = Info(), Abi = 2 };
        using var player = new MoviePlayer(native, new FakeAudioSink());

        MovieOpenAttempt attempt = MovieFallback.TryOpen(player, [1]);

        Assert.False(attempt.Opened);
        Assert.Contains("ABI", attempt.Warning);
        Assert.Equal(MovieState.Failed, player.State);
    }

    [Fact]
    public void ARefusedFileIsAWarningToo()
    {
        var native = new FakeMovieNative { Info = Info(), OpenSucceeds = false, OpenError = "cannot open: not a movie" };
        using var player = new MoviePlayer(native, new FakeAudioSink());

        MovieOpenAttempt attempt = MovieFallback.TryOpen(player, [1]);

        Assert.False(attempt.Opened);
        Assert.Contains("cannot open: not a movie", attempt.Warning);
    }

    [Fact]
    public void AWorkingMovieStillOpens()
    {
        var native = new FakeMovieNative { Info = Info() };
        native.VideoPtsMs.Add(0);
        using var player = new MoviePlayer(native, new FakeAudioSink());

        MovieOpenAttempt attempt = MovieFallback.TryOpen(player, [1]);

        Assert.True(attempt.Opened);
        Assert.Null(attempt.Warning);
    }

    [Fact]
    public void AfterAFailedOpenThePlayerIsInertRatherThanCrashing()
    {
        var native = new ThrowingNative(new DllNotFoundException("ome_movie_abi_version"));
        using var player = new MoviePlayer(native, new FakeAudioSink());
        MovieFallback.TryOpen(player, [1]);

        player.ServiceFrame(new FakeClock());
        Assert.False(player.TryTakeFrame(out _));
        Assert.Equal(MovieState.Failed, player.State);
    }

    [Fact]
    public void TheWarningPrefixIsStableForGrepping()
        => Assert.Equal("movie unavailable:", MovieFallback.WarningPrefix);

    [Fact]
    public void TextAndPicturePathsDoNotTouchTheMovieBackend()
    {
        // The degradation rule in one sentence, asserted where it can be: nothing on the text path references the shim, so a
        // failed movie cannot stop the prologue's first line. (The prologue's own trace is the device-side proof.)
        var native = new ThrowingNative(new DllNotFoundException("ome_movie_open"));
        using var player = new MoviePlayer(native, new FakeAudioSink());
        MovieFallback.TryOpen(player, [1]);

        var lines = new List<string>();
        var trace = new PrologueTrace((_, line) => lines.Add(line), session: "S1");
        trace.Checkpoint(PrologueCheckpoint.TextDecode, true, "135 strings");
        trace.Jump("SC0000.BIN");

        Assert.Equal(2, lines.Count);
        Assert.Contains("text-decode ok", lines[0]);
    }

    private sealed class ThrowingNative(Exception failure) : IMovieNative
    {
        public uint AbiVersion() => throw failure;
        public IntPtr Open(byte[] payload, out MovieInfo info, out string? error) => throw failure;
        public int Seek(IntPtr handle, long positionMs) => throw failure;
        public int DecodeVideo(IntPtr handle, byte[] rgba, out long presentationTimeMs) => throw failure;
        public int DecodeAudio(IntPtr handle, float[] stereo, int frameCapacity, out int frames,
                               out long presentationTimeMs) => throw failure;
        public string? LastError(IntPtr handle) => throw failure;
        public void Close(IntPtr handle) => throw failure;
    }
}
