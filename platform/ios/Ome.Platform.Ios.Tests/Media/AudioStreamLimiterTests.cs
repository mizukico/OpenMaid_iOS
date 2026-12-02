using Ome.Platform.Ios.Media;

namespace Ome.Platform.Ios.Tests.Media;

/// <summary>
/// The audio stream cap: eight at once, the ninth refused with a reason that names the holders, and a released slot is
/// immediately reusable. Nothing is dropped silently.
/// </summary>
public sealed class AudioStreamLimiterTests
{
    [Fact]
    public void EightStreamsPlayAtOnce()
    {
        var limiter = new AudioStreamLimiter();
        var leases = new List<AudioStreamLease>();

        for (int index = 0; index < AudioStreamLimiter.DefaultMaxConcurrent; index++)
        {
            Assert.True(limiter.TryOpen($"stream{index}", out AudioStreamLease? lease, out string? reason), reason);
            leases.Add(lease!);
        }

        Assert.Equal(8, limiter.Active);
        Assert.Equal(0, limiter.Rejected);
        foreach (AudioStreamLease lease in leases) lease.Dispose();
        Assert.Equal(0, limiter.Active);
    }

    [Fact]
    public void TheNinthStreamIsRefusedWithAVisibleReason()
    {
        var limiter = new AudioStreamLimiter();
        var leases = new List<AudioStreamLease>();
        for (int index = 0; index < 8; index++)
        {
            limiter.TryOpen($"bgm{index}", out AudioStreamLease? lease, out _);
            leases.Add(lease!);
        }

        bool opened = limiter.TryOpen("voice-1", out AudioStreamLease? refused, out string? reason);

        Assert.False(opened);
        Assert.Null(refused);
        Assert.Contains("cap 8", reason);
        Assert.Contains("voice-1", reason);
        Assert.Contains("bgm0", reason);            // names who is holding the slots
        Assert.Equal(1, limiter.Rejected);
        Assert.Equal(8, limiter.Active);
        foreach (AudioStreamLease lease in leases) lease.Dispose();
    }

    [Fact]
    public void AReleasedSlotIsReusable()
    {
        var limiter = new AudioStreamLimiter(1);
        Assert.True(limiter.TryOpen("first", out AudioStreamLease? first, out _));
        Assert.False(limiter.TryOpen("second", out _, out _));

        first!.Dispose();
        Assert.True(limiter.TryOpen("second", out AudioStreamLease? second, out string? reason), reason);
        Assert.Equal(1, limiter.Active);
        Assert.Equal(1, limiter.Rejected);
        second!.Dispose();
    }

    [Fact]
    public void ALeaseReleasesOnlyOnce()
    {
        var limiter = new AudioStreamLimiter(2);
        limiter.TryOpen("a", out AudioStreamLease? a, out _);

        a!.Dispose();
        a.Dispose();

        Assert.Equal(0, limiter.Active);
        Assert.Equal(1, limiter.Opened);
    }

    [Fact]
    public void RefusalsAndReleasesAreLogged()
    {
        var lines = new List<string>();
        var limiter = new AudioStreamLimiter(1, lines.Add);

        limiter.TryOpen("a", out AudioStreamLease? a, out _);
        limiter.TryOpen("b", out _, out _);
        a!.Dispose();

        Assert.Contains(lines, line => line.Contains("refused") && line.Contains("b"));
        Assert.Contains(lines, line => line.Contains("released") && line.Contains("a"));
    }

    [Fact]
    public void TheSummaryIsMachineReadable()
    {
        var limiter = new AudioStreamLimiter(2);
        limiter.TryOpen("a", out _, out _);

        Assert.Equal("audio_streams=1/2 opened=1 refused=0", limiter.Summary());
    }

    [Fact]
    public void AnEmptyIdIsRefused()
        => Assert.ThrowsAny<ArgumentException>(() => new AudioStreamLimiter(2).TryOpen("", out _, out _));
}
