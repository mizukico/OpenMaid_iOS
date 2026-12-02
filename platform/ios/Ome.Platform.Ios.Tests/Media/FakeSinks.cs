using Ome.Platform.Ios.Media;

namespace Ome.Platform.Ios.Tests.Media;

/// <summary>
/// The device's audio queue, faked: blocks go in, <see cref="Drain"/> stands for the sound card consuming them, and
/// <see cref="HeardSeconds"/> is what the master clock reads.
/// </summary>
internal sealed class FakeAudioSink : IAudioSink
{
    private readonly List<float[]> _blocks = [];

    /// <summary>The sample rate the queue is timed with.</summary>
    public int SampleRate { get; set; } = 44_100;

    /// <summary>Frames queued and not yet played.</summary>
    public int QueuedFrames { get; private set; }

    /// <summary>Frames the device has played since the sink was created.</summary>
    public int PlayedFrames { get; private set; }

    /// <summary>Seconds the device has played: the master clock's reading.</summary>
    public double HeardSeconds => PlayedFrames / (double)SampleRate;

    /// <summary>How many blocks were pushed.</summary>
    public int Pushes { get; private set; }

    /// <summary>The frame count of each pushed block, in order.</summary>
    public List<int> PushedFrames { get; } = [];

    /// <summary>The first sample of each pushed block, in order: proves the held block is not reordered.</summary>
    public List<float> FirstSamples { get; } = [];

    /// <summary>Whether the device was started.</summary>
    public bool Started { get; private set; }

    /// <summary>Whether the device was stopped.</summary>
    public bool Stopped { get; private set; }

    /// <summary>Whether the queue was cleared.</summary>
    public bool Cleared { get; private set; }

    /// <inheritdoc />
    public void Push(ReadOnlySpan<float> interleaved, int frames)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(frames);
        _blocks.Add(interleaved[..(frames * 2)].ToArray());
        Pushes++;
        PushedFrames.Add(frames);
        FirstSamples.Add(interleaved[0]);
        QueuedFrames += frames;
    }

    /// <inheritdoc />
    public void Clear()
    {
        _blocks.Clear();
        QueuedFrames = 0;
        Cleared = true;
    }

    /// <inheritdoc />
    public void Start() => Started = true;

    /// <inheritdoc />
    public void Stop() => Stopped = true;

    /// <summary>Stands for the sound card: <paramref name="frames"/> leave the queue and become heard.</summary>
    public void Drain(int frames)
    {
        int taking = Math.Min(frames, QueuedFrames);
        QueuedFrames -= taking;
        PlayedFrames += taking;
    }
}

/// <summary>The host's wall clock, faked: the test decides what time it is.</summary>
internal sealed class FakeClock : IPlaybackClock
{
    /// <summary>Playback seconds; set it and the next <c>ServiceFrame</c> sees it.</summary>
    public double PositionSeconds { get; set; }

    /// <summary>Advance by <paramref name="seconds"/>.</summary>
    public void Advance(double seconds) => PositionSeconds += seconds;
}

/// <summary>The picture sink, faked: records what was shown and whether it was cleared.</summary>
internal sealed class FakeImageSink : IImageSink
{
    /// <summary>Every frame shown, in order.</summary>
    public List<MovieFrame> Shown { get; } = [];

    /// <summary>Whether the picture was cleared.</summary>
    public bool Cleared { get; private set; }

    /// <inheritdoc />
    public void Show(MovieFrame frame) => Shown.Add(frame);

    /// <inheritdoc />
    public void Clear() => Cleared = true;
}
