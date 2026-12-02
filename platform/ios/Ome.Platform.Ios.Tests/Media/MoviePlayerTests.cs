using Ome.Platform.Ios.Media;

namespace Ome.Platform.Ios.Tests.Media;

/// <summary>
/// The contract's timing rules, exercised against a scripted shim: frames are taken on demand and never skipped, the
/// first frame is exempt, the audio clock is the master when a track exists, the first PCM block waits for the first
/// picture, the queues are bounded, a <c>-3</c> grows and retries, failures carry the shim's message, and a replay seeks
/// to zero.
/// </summary>
/// <remarks>
/// Time is always driven by hand — a <see cref="FakeClock"/> for the video rules, <see cref="FakeAudioSink.Drain"/> for
/// the audio-master rule — and <see cref="MoviePlayer.ServiceFrame(IPlaybackClock)"/> is pumped explicitly, so nothing
/// here depends on a real clock, a thread or a device.
/// </remarks>
public sealed class MoviePlayerTests
{
    private static MovieInfo StereoInfo(int sampleRate = 44_100, int blockFrames = 1_152) =>
        new(64, 32, 5_000, 60, 1, HasAudio: true, sampleRate, 2, blockFrames);

    private static MovieInfo SilentInfo() => new(64, 32, 5_000, 60, 1, HasAudio: false, 0, 0, 0);

    /// <summary>A playing player over a fake shim whose script already holds the given frame timestamps.</summary>
    private static (MoviePlayer Player, FakeMovieNative Native, FakeAudioSink Audio, FakeClock Clock) Open(
        MovieInfo info, params long[] framePtsMs)
    {
        var native = new FakeMovieNative { Info = info };
        native.VideoPtsMs.AddRange(framePtsMs);
        var audio = new FakeAudioSink { SampleRate = info.HasAudio ? info.AudioSampleRate : 44_100 };
        var player = new MoviePlayer(native, audio);
        var clock = new FakeClock();
        Assert.True(player.Open([1, 2, 3]), player.FailureReason);
        Assert.True(player.Play());
        return (player, native, audio, clock);
    }

    // --- A. frames are decoded on demand, shown on time, and never skipped --------------------------------------

    [Fact]
    public void FramesAreReleasedOnlyWhenTheClockReachesTheirTimestamp()
    {
        var (player, _, _, clock) = Open(SilentInfo(), 100, 300, 500);

        player.ServiceFrame(clock);                      // the first frame is exempt, at clock 0
        Assert.True(player.TryTakeFrame(out MovieFrame first));
        Assert.Equal(100, first.PresentationTimeMs);

        player.ServiceFrame(clock);                      // nothing due yet
        Assert.False(player.TryTakeFrame(out _));

        clock.PositionSeconds = 0.199;                   // 199 ms after the first frame: 200 ms short
        player.ServiceFrame(clock);
        Assert.False(player.TryTakeFrame(out _));

        clock.PositionSeconds = 0.200;                   // exactly at its offset
        player.ServiceFrame(clock);
        Assert.True(player.TryTakeFrame(out MovieFrame second));
        Assert.Equal(300, second.PresentationTimeMs);
    }

    [Fact]
    public void EveryDecodedFrameIsDeliveredInOrder()
    {
        long[] pts = [0, 10, 20, 30, 40, 50];
        var (player, _, _, clock) = Open(SilentInfo(), pts);

        var delivered = new List<long>();
        for (int pump = 0; pump < 40 && delivered.Count < pts.Length; pump++)
        {
            player.ServiceFrame(clock);
            while (player.TryTakeFrame(out MovieFrame frame)) delivered.Add(frame.PresentationTimeMs);
            clock.Advance(0.010);
        }

        Assert.Equal(pts, delivered);
    }

    [Fact]
    public void OnlyOneFrameIsDecodedAhead()
    {
        var (player, native, _, clock) = Open(SilentInfo(), 0, 10, 20, 30);

        for (int pump = 0; pump < 20; pump++) player.ServiceFrame(clock);   // the clock never moves

        Assert.True(player.HasLatestFrame);
        Assert.True(player.HasPendingFrame);             // exactly one frame waits for its time
        Assert.True(native.VideoCalls <= 2, $"decoded {native.VideoCalls} frames while the host took none");
    }

    [Fact]
    public void ASlowDecoderNeverLosesAFrame()
    {
        long[] pts = [0, 10, 20];
        var (player, _, _, clock) = Open(SilentInfo(), pts);

        var delivered = new List<long>();
        for (int pump = 0; pump < 30 && delivered.Count < pts.Length; pump++)
        {
            player.ServiceFrame(clock);
            while (player.TryTakeFrame(out MovieFrame frame)) delivered.Add(frame.PresentationTimeMs);
            if (pump % 3 == 2) clock.Advance(0.010);     // the host is slow: time moves irregularly
        }

        Assert.Equal(pts, delivered);
    }

    [Fact]
    public void A200FrameMovieKeepsOneFrameAheadAtMost()
    {
        long[] pts = [.. Enumerable.Range(0, 200).Select(index => (long)(index * 16))];
        var (player, native, _, clock) = Open(SilentInfo(), pts);

        for (int pump = 0; pump < 50; pump++) player.ServiceFrame(clock);   // host takes nothing, clock frozen

        Assert.True(player.HasLatestFrame);
        Assert.True(native.VideoCalls <= 2, $"decoded {native.VideoCalls} frames without the host taking any");
    }

    // --- B. the audio clock is the master; the first frame is exempt; the first PCM waits -------------------------

    [Fact]
    public void TheAudioClockDrivesFrameRelease()
    {
        MovieInfo info = StereoInfo();
        var native = new FakeMovieNative { Info = info };
        native.VideoPtsMs.AddRange([0, 100]);
        for (int index = 0; index < 20; index++) native.AudioChunks.Add((1_152, index * 26));
        var audio = new FakeAudioSink();
        using var player = new MoviePlayer(native, audio);
        Assert.True(player.Open([1]));
        Assert.True(player.Play());
        var clock = new AudioSinkClock(audio);

        player.ServiceFrame(clock);
        Assert.True(player.TryTakeFrame(out _));         // first frame exempt, audio now flowing
        Assert.NotEmpty(audio.PushedFrames);

        player.ServiceFrame(clock);                      // the 100 ms frame waits for the device
        Assert.False(player.TryTakeFrame(out _));

        audio.Drain(1_152 * 4);                          // ~104 ms heard
        player.ServiceFrame(clock);
        Assert.True(player.TryTakeFrame(out MovieFrame second));
        Assert.Equal(100, second.PresentationTimeMs);
    }

    [Fact]
    public void TheFirstFrameIsShownWithoutWaitingForTheClock()
    {
        var (player, _, _, clock) = Open(SilentInfo(), 392_533);

        player.ServiceFrame(clock);                      // clock is still 0
        Assert.True(player.TryTakeFrame(out MovieFrame frame), "the first frame is exempt from the clock");
        Assert.Equal(392_533, frame.PresentationTimeMs);
    }

    [Fact]
    public void TheSecondFrameWaitsForTheClock()
    {
        var (player, _, _, clock) = Open(SilentInfo(), 0, 17);
        player.ServiceFrame(clock);
        Assert.True(player.TryTakeFrame(out _));

        player.ServiceFrame(clock);
        Assert.False(player.TryTakeFrame(out _), "17 ms have not passed, so the second frame is not due");
    }

    [Fact]
    public void TheFirstAudioChunkWaitsForTheFirstFrame()
    {
        MovieInfo info = StereoInfo();
        var native = new FakeMovieNative { Info = info };
        native.VideoPtsMs.Add(0);
        native.AudioChunks.Add((1_152, 26_122));
        var audio = new FakeAudioSink();
        using var player = new MoviePlayer(native, audio);
        Assert.True(player.Open([1]));
        Assert.True(player.Play());

        player.ServiceFrame(new AudioSinkClock(audio));
        Assert.Empty(audio.PushedFrames);                // decoded, but held until the picture is up
        Assert.False(audio.Started);

        Assert.True(player.TryTakeFrame(out _));
        Assert.Equal([1_152], audio.PushedFrames);       // the held block is pushed now
        Assert.True(audio.Started);
    }

    [Fact]
    public void TheHeldChunkKeepsItsOwnSamples()
    {
        MovieInfo info = StereoInfo();
        var native = new FakeMovieNative { Info = info };
        native.VideoPtsMs.Add(0);
        native.AudioChunks.Add((4, 0));
        var audio = new FakeAudioSink();
        using var player = new MoviePlayer(native, audio);
        Assert.True(player.Open([1]));
        Assert.True(player.Play());

        player.ServiceFrame(new AudioSinkClock(audio));
        Assert.True(player.TryTakeFrame(out _));

        Assert.Equal([0f], audio.FirstSamples);          // the fake writes L0,R0,L1,R1…: the first sample is 0
    }

    // --- C. queue caps and backpressure -------------------------------------------------------------------------

    [Fact]
    public void TheAudioQueueStopsAtTheContractCap()
    {
        MovieInfo info = StereoInfo();
        var native = new FakeMovieNative { Info = info };
        native.VideoPtsMs.Add(0);
        for (int index = 0; index < 200; index++) native.AudioChunks.Add((1_152, index * 26));
        var audio = new FakeAudioSink();
        using var player = new MoviePlayer(native, audio);
        Assert.True(player.Open([1]));
        Assert.True(player.Play());

        for (int pump = 0; pump < 20; pump++) player.ServiceFrame(new AudioSinkClock(audio));

        Assert.True(player.AudioQueueCapFrames > 0);
        Assert.True(audio.QueuedFrames <= player.AudioQueueCapFrames,
                    $"queued {audio.QueuedFrames} frames past the cap {player.AudioQueueCapFrames}");
        Assert.True(native.AudioCalls < 200, "decoding must stop once the queue is full (backpressure)");
    }

    [Fact]
    public void AudioDecodingResumesWhenTheQueueDrains()
    {
        MovieInfo info = StereoInfo();
        var native = new FakeMovieNative { Info = info };
        native.VideoPtsMs.Add(0);
        for (int index = 0; index < 40; index++) native.AudioChunks.Add((1_152, index * 26));
        var audio = new FakeAudioSink();
        using var player = new MoviePlayer(native, audio);
        Assert.True(player.Open([1]));
        Assert.True(player.Play());

        player.ServiceFrame(new AudioSinkClock(audio));
        Assert.True(player.TryTakeFrame(out _));          // the first picture is up, so audio flows
        for (int pump = 0; pump < 10; pump++) player.ServiceFrame(new AudioSinkClock(audio));
        int callsWhenFull = native.AudioCalls;

        audio.Drain(player.AudioQueueCapFrames);
        player.ServiceFrame(new AudioSinkClock(audio));

        Assert.True(native.AudioCalls > callsWhenFull, "a drained queue must allow more decoding");
    }

    // --- D. -3 growth, errors, replay, dispose -------------------------------------------------------------------

    [Fact]
    public void AnAudioBufferTooSmallGrowsAndRetries()
    {
        MovieInfo info = StereoInfo(blockFrames: 1_152);
        var native = new FakeMovieNative { Info = info };
        native.VideoPtsMs.Add(0);
        native.AudioChunks.Add((1_152, 26));
        native.AudioTooSmallAtCall = 1;
        native.RequiredAudioCapacity = 4_096;
        var audio = new FakeAudioSink();
        using var player = new MoviePlayer(native, audio);
        Assert.True(player.Open([1]));
        Assert.True(player.Play());

        player.ServiceFrame(new AudioSinkClock(audio));

        Assert.Equal(2, native.AudioCalls);              // one -3, one retry
        Assert.Equal(4_096, native.LastAudioCapacity);   // retried with the capacity the shim asked for
        Assert.Empty(audio.PushedFrames);                // still held until the first picture is up
    }

    [Fact]
    public void AVideoBufferTooSmallIsAFailureBecauseThereIsNoLargerFrame()
    {
        var native = new FakeMovieNative { Info = SilentInfo() };
        native.VideoPtsMs.Add(0);
        native.VideoTooSmallAtCall = 1;
        var audio = new FakeAudioSink();
        using var player = new MoviePlayer(native, audio);
        Assert.True(player.Open([1]));
        Assert.True(player.Play());

        player.ServiceFrame(new FakeClock());

        Assert.Equal(MovieState.Failed, player.State);
        Assert.Contains("larger buffer", player.FailureReason);
    }

    [Fact]
    public void ADecodeErrorCarriesTheShimMessage()
    {
        var native = new FakeMovieNative { Info = SilentInfo() };
        native.VideoPtsMs.Add(0);
        native.VideoErrorAtCall = 1;
        var audio = new FakeAudioSink();
        using var player = new MoviePlayer(native, audio);
        Assert.True(player.Open([1]));
        Assert.True(player.Play());

        player.ServiceFrame(new FakeClock());

        Assert.Equal(MovieState.Failed, player.State);
        Assert.Equal("shim exploded: bad bitstream", player.FailureReason);
        Assert.Contains("last_error", native.Calls);
    }

    [Fact]
    public void AnOpenFailureReportsTheShimMessage()
    {
        var native = new FakeMovieNative { Info = StereoInfo(), OpenSucceeds = false };
        var audio = new FakeAudioSink();
        using var player = new MoviePlayer(native, audio);

        Assert.False(player.Open([1]));
        Assert.Equal(MovieState.Failed, player.State);
        Assert.Equal("cannot open: not a movie", player.FailureReason);
    }

    [Fact]
    public void AnAbiVersionOtherThanFourIsRefusedBeforeOpening()
    {
        var native = new FakeMovieNative { Info = StereoInfo(), Abi = 3 };
        var audio = new FakeAudioSink();
        using var player = new MoviePlayer(native, audio);

        Assert.False(player.Open([1]));
        Assert.Equal(MovieState.Failed, player.State);
        Assert.Contains("ABI 4", player.FailureReason);
        Assert.DoesNotContain(native.Calls, call => call.StartsWith("open", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(0, 32, "picture size")]
    [InlineData(64, 0, "picture size")]
    public void BadPictureMetadataIsRefused(int width, int height, string expected)
    {
        var native = new FakeMovieNative
        {
            Info = new MovieInfo(width, height, 5_000, 60, 1, HasAudio: false, 0, 0, 0),
        };
        var audio = new FakeAudioSink();
        using var player = new MoviePlayer(native, audio);

        Assert.False(player.Open([1]));
        Assert.Contains(expected, player.FailureReason);
    }

    [Fact]
    public void AMonoTrackIsRefusedBecauseTheShimPromisesStereo()
    {
        var native = new FakeMovieNative
        {
            Info = new MovieInfo(64, 32, 5_000, 60, 1, HasAudio: true, 44_100, 1, 1_152),
        };
        var audio = new FakeAudioSink();
        using var player = new MoviePlayer(native, audio);

        Assert.False(player.Open([1]));
        Assert.Contains("stereo", player.FailureReason);
    }

    [Fact]
    public void AnInitialPositionSeeksBeforeAnyDecode()
    {
        var native = new FakeMovieNative { Info = SilentInfo() };
        native.VideoPtsMs.Add(0);
        var audio = new FakeAudioSink();
        using var player = new MoviePlayer(native, audio);

        Assert.True(player.Open([1], initialPositionMs: 5_000));
        Assert.Equal([5_000L], native.Seeks);
        Assert.DoesNotContain("decode_video", native.Calls);
    }

    [Fact]
    public void ReplaySeeksToZeroAndStartsOver()
    {
        var native = new FakeMovieNative { Info = SilentInfo() };
        native.VideoPtsMs.Add(0);
        var audio = new FakeAudioSink();
        using var player = new MoviePlayer(native, audio);
        Assert.True(player.Open([1]));
        Assert.True(player.Play());
        var clock = new FakeClock();

        player.ServiceFrame(clock);
        Assert.True(player.TryTakeFrame(out _));
        // The script is empty now, so video reports end of file; with no track that is the end.
        player.ServiceFrame(clock);
        Assert.Equal(MovieState.Ended, player.State);

        native.VideoPtsMs.Add(0);                        // the seek makes the movie start again
        Assert.True(player.Replay());
        Assert.Equal([0L], native.Seeks);
        Assert.Equal(MovieState.Playing, player.State);

        player.ServiceFrame(clock);
        Assert.True(player.TryTakeFrame(out MovieFrame again));
        Assert.Equal(0, again.PresentationTimeMs);
    }

    [Fact]
    public void EndedNeedsBothStreamsToFinish()
    {
        MovieInfo info = StereoInfo();
        var native = new FakeMovieNative { Info = info };
        native.VideoPtsMs.Add(0);
        native.AudioChunks.Add((1_152, 0));
        var audio = new FakeAudioSink();
        using var player = new MoviePlayer(native, audio);
        Assert.True(player.Open([1]));
        Assert.True(player.Play());
        var clock = new AudioSinkClock(audio);

        player.ServiceFrame(clock);
        Assert.True(player.TryTakeFrame(out _));
        Assert.NotEqual(MovieState.Ended, player.State);  // video may be done, audio is not

        player.ServiceFrame(clock);                       // audio decodes, then reports end of file
        Assert.NotEqual(MovieState.Ended, player.State);  // …but the queue still holds a block

        audio.Drain(player.AudioQueueCapFrames);
        player.ServiceFrame(clock);
        Assert.Equal(MovieState.Ended, player.State);
    }

    [Fact]
    public void CloseIsCalledOnceOnDispose()
    {
        var native = new FakeMovieNative { Info = SilentInfo() };
        var audio = new FakeAudioSink();
        var player = new MoviePlayer(native, audio);
        Assert.True(player.Open([1]));

        player.Dispose();
        player.Dispose();

        Assert.True(native.Closed);
        Assert.Single(native.Calls, call => call == "close");
        Assert.True(audio.Cleared);
    }

    [Fact]
    public void PauseStopsTheDeviceAndTheDecoding()
    {
        var (player, native, audio, clock) = Open(StereoInfo(), 0, 10);
        player.ServiceFrame(new AudioSinkClock(audio));
        Assert.True(player.TryTakeFrame(out _));

        player.Pause();
        int decodes = native.VideoCalls;
        for (int pump = 0; pump < 5; pump++) player.ServiceFrame(clock);

        Assert.Equal(MovieState.Paused, player.State);
        Assert.True(audio.Stopped);
        Assert.Equal(decodes, native.VideoCalls);

        Assert.True(player.Play());
        Assert.Equal(MovieState.Playing, player.State);
    }

    [Fact]
    public void AnImageSinkReceivesDueFramesInsteadOfTheHostPulling()
    {
        var native = new FakeMovieNative { Info = SilentInfo() };
        native.VideoPtsMs.AddRange([0, 17]);
        var audio = new FakeAudioSink();
        var images = new FakeImageSink();
        using var player = new MoviePlayer(native, audio, images);
        Assert.True(player.Open([1]));
        Assert.True(player.Play());
        var clock = new FakeClock();

        player.ServiceFrame(clock);
        Assert.Single(images.Shown);

        clock.Advance(0.017);
        player.ServiceFrame(clock);
        Assert.Equal(2, images.Shown.Count);
        Assert.Throws<InvalidOperationException>(() => player.TryTakeFrame(out _));
    }
}
