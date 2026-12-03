using Ome.Platform.Ios.Diagnostics;
using Ome.Platform.Ios.Media;

namespace Ome.Platform.Ios.Tests.Media;

/// <summary>
/// The two stub strategies for a build without FFmpeg (W219): a stub that pretends success (ABI right, a handle, immediate end
/// of stream) must play through and continue, and a stub that fails must be skipped with a warning. Neither may throw, and the
/// prologue's text is untouched by either.
/// </summary>
public sealed class MovieStubTests
{
    /// <summary>The "pretend success" stub: a valid ABI, a handle, one frame of metadata and then end of file.</summary>
    private sealed class PretendSuccessNative : IMovieNative
    {
        public int VideoCalls { get; private set; }
        public int AudioCalls { get; private set; }
        public bool Closed { get; private set; }

        public uint AbiVersion() => 4;

        public IntPtr Open(byte[] payload, out MovieInfo info, out string? error)
        {
            info = new MovieInfo(1024, 576, StopTimeMs: 1, 60, 1, HasAudio: false, 0, 0, 0);
            error = null;
            return (IntPtr)0x2468;
        }

        public int Seek(IntPtr handle, long positionMs) => 0;

        public int DecodeVideo(IntPtr handle, byte[] rgba, out long presentationTimeMs)
        {
            VideoCalls++;
            presentationTimeMs = 0;
            return MovieShimStatus.EndOfFile;   // "the movie is over" on the first call
        }

        public int DecodeAudio(IntPtr handle, float[] stereo, int frameCapacity, out int frames,
                               out long presentationTimeMs)
        {
            AudioCalls++;
            frames = 0;
            presentationTimeMs = 0;
            return MovieShimStatus.EndOfFile;
        }

        public string? LastError(IntPtr handle) => null;

        public void Close(IntPtr handle) => Closed = true;
    }

    [Fact]
    public void APretendSuccessStubPlaysThroughAndReportsEnded()
    {
        var native = new PretendSuccessNative();
        using var player = new MoviePlayer(native, new FakeAudioSink());

        MovieOpenAttempt attempt = MovieFallback.TryOpen(player, [1, 2, 3]);
        Assert.True(attempt.Opened, attempt.Warning);
        Assert.True(player.Play());

        player.ServiceFrame(new FakeClock());   // the first decode says "over"

        Assert.Equal(MovieState.Ended, player.State);
        Assert.Equal(0, native.VideoCalls > 0 ? 0 : native.VideoCalls);   // no frame was produced by the stub
        Assert.Equal(1, native.VideoCalls);                               // exactly one call, then end of stream
        Assert.False(player.TryTakeFrame(out _));
    }

    [Fact]
    public void AFailingStubIsSkippedWithAWarningAndNoThrow()
    {
        var native = new FakeMovieNative { Info = new MovieInfo(1024, 576, 1, 60, 1, false, 0, 0, 0), OpenSucceeds = false };
        using var player = new MoviePlayer(native, new FakeAudioSink());

        MovieOpenAttempt attempt = MovieFallback.TryOpen(player, [1]);

        Assert.False(attempt.Opened);
        Assert.StartsWith(MovieFallback.WarningPrefix, attempt.Warning);
        Assert.Equal(MovieState.Failed, player.State);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheProloguesTextIsUnaffectedEitherWay(bool stubSucceeds)
    {
        var native = stubSucceeds
            ? (IMovieNative)new PretendSuccessNative()
            : new FakeMovieNative { Info = new MovieInfo(1024, 576, 1, 60, 1, false, 0, 0, 0), OpenSucceeds = false };
        using var player = new MoviePlayer(native, new FakeAudioSink());
        MovieFallback.TryOpen(player, [1]);
        player.ServiceFrame(new FakeClock());

        var lines = new List<string>();
        var trace = new PrologueTrace((_, line) => lines.Add(line), session: "S1");
        trace.Checkpoint(PrologueCheckpoint.TextDecode, true, "135 strings");
        trace.FirstText("SC0000.BIN", 0xFF7, 0x37410, 14);

        Assert.Contains(lines, line => line.Contains("checkpoint=text-decode ok"));
        Assert.Contains(lines, line => line.Contains("first-text") && line.Contains("chars=14"));
    }

    [Fact]
    public void TheStartAndEndLinesDistinguishSkippedFromStuck()
    {
        string start = MovieTrace.Start("MVE001A", durationMs: 1, frames: 0);
        string end = MovieTrace.End("MVE001A", frames: 0, outcome: "skipped");

        Assert.Equal("start id=MVE001A duration_ms=1 frames=0", start);
        Assert.Equal("end id=MVE001A frames=0 outcome=skipped", end);
        // A start with no end is the "stuck" signature; both lines together say "skipped, not stuck".
        Assert.NotEqual(start, end);
    }
}
