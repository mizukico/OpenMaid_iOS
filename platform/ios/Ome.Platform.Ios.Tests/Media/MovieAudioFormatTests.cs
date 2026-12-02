using Ome.Platform.Ios;
using Ome.Platform.Ios.Media;

namespace Ome.Platform.Ios.Tests.Media;

/// <summary>
/// 48 kHz: 《魔导巧壳》's tracks (<c>MVB263A.MPG</c>) are not 44.1 kHz, so the mixer rate must follow the file and the clock has
/// to count a second of 48,000 frames as one second.
/// </summary>
public sealed class MovieAudioFormatTests
{
    [Theory]
    [InlineData(MovieAudioFormat.Rate44100)]
    [InlineData(MovieAudioFormat.Rate48000)]
    public void TheMixRateIsTheMoviesRateNotAConstant(int rate)
    {
        MovieAudioFormat format = MovieAudioFormat.ForMovie(rate);

        Assert.Equal(rate, format.MixRate);
        Assert.Equal(format.MixRate, format.SampleRate);
    }

    [Fact]
    public void A48kTrackIsRecognisedAndAStrayRateStillPassesThrough()
    {
        Assert.True(MovieAudioFormat.ForMovie(48_000).IsKnownRate);
        Assert.True(MovieAudioFormat.ForMovie(44_100).IsKnownRate);
        Assert.False(MovieAudioFormat.ForMovie(32_000).IsKnownRate);      // a mod's rate: accepted, just not one of ours
        Assert.Equal(32_000, MovieAudioFormat.ForMovie(32_000).MixRate);  // and still the mixer's rate
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void ANonPositiveRateIsRefusedInsteadOfBecomingFortyFourOne(int rate)
        => Assert.Throws<ArgumentOutOfRangeException>(() => MovieAudioFormat.ForMovie(rate));

    [Fact]
    public void TheGeneratorBufferIsAQuarterSecond()
        => Assert.Equal(0.25f, MovieAudioFormat.BufferSeconds);

    [Fact]
    public void HeardSecondsAreCountedInTheMoviesOwnFrames()
    {
        var audio = new FakeAudioSink { SampleRate = MovieAudioFormat.Rate48000 };
        var clock = new AudioSinkClock(audio);

        audio.Push(new float[48_000 * 2], 48_000);
        audio.Drain(24_000);

        Assert.Equal(0.5, clock.PositionSeconds, 6);          // 24,000 frames at 48 kHz
        Assert.Equal(1.0, ((double)48_000 / audio.SampleRate), 6);
    }

    [Fact]
    public void A48kClockReleasesMovieFramesOnTime()
    {
        // The end-to-end shape: the player is serviced with a 48 kHz audio clock, and a frame 500 ms out is released once half
        // a second of 48 kHz audio has been heard.
        MovieInfo info = new(1280, 720, 5_000, 60, 1, HasAudio: true,
                             AudioSampleRate: MovieAudioFormat.Rate48000, AudioChannels: 2, AudioFrameSamples: 1_024);
        var native = new FakeMovieNative { Info = info };
        native.VideoPtsMs.AddRange([0, 500]);
        // Enough blocks to fill the contract's queue cap (24,000 frames at 48 kHz = max(rate/2, 2×block)).
        for (int index = 0; index < 30; index++) native.AudioChunks.Add((1_024, index * 21));
        var audio = new FakeAudioSink { SampleRate = MovieAudioFormat.Rate48000 };
        using var player = new MoviePlayer(native, audio);
        Assert.True(player.Open([1]));
        Assert.True(player.Play());
        var clock = new AudioSinkClock(audio);

        player.ServiceFrame(clock);
        Assert.True(player.TryTakeFrame(out MovieFrame first));
        Assert.Equal(0, first.PresentationTimeMs);

        // The first picture is up, so the held block is queued and the rest of the queue can fill.
        for (int fill = 0; fill < 6; fill++) player.ServiceFrame(clock);   // 8 blocks per service, cap 24,000 frames
        Assert.True(audio.QueuedFrames >= 24_000, $"queued {audio.QueuedFrames} frames; the drain below needs 24,000");
        Assert.False(player.TryTakeFrame(out _));              // 500 ms not heard yet

        audio.Drain(24_000);                                   // half a second at 48 kHz
        player.ServiceFrame(clock);
        Assert.True(player.TryTakeFrame(out MovieFrame second));
        Assert.Equal(500, second.PresentationTimeMs);
        Assert.Equal(1280 * 720 * 4, second.Rgba.Length);      // 3,686,400 B: the 720p frame the budget note covers
    }
}
