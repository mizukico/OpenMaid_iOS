using Ome.Platform.Ios.Diagnostics;

namespace Ome.Platform.Ios.Tests.Diagnostics;

/// <summary>
/// The prologue's <c>audio-start</c> beat must be earned: the movie sink's heard time or the mixer's bus peak has to show
/// sound, and "the player was started" is not one of the signals. W135's three cases plus the false-ok guard.
/// </summary>
public sealed class AudioStartProbeTests
{
    [Fact]
    public void HeardMovieAudioProvesTheBeat()
    {
        AudioStartProbe.Evidence evidence = AudioStartProbe.Decide(movieHeardSeconds: 0.42, busPeakDb: -80);

        Assert.True(evidence.Observed);
        Assert.Contains("movie sink heard 0.42s", evidence.Detail);
    }

    [Fact]
    public void ANonSilentBusProvesTheBeat()
    {
        AudioStartProbe.Evidence evidence = AudioStartProbe.Decide(movieHeardSeconds: 0, busPeakDb: -12.5);

        Assert.True(evidence.Observed);
        Assert.Contains("bus peak -12.5 dB", evidence.Detail);
    }

    [Fact]
    public void NeitherSignalMeansTheBeatIsNotObserved()
    {
        AudioStartProbe.Evidence evidence = AudioStartProbe.Decide(movieHeardSeconds: 0, busPeakDb: AudioStartProbe.SilenceDb);

        Assert.False(evidence.Observed);
        Assert.Contains("no audible signal", evidence.Detail);
        Assert.Contains("silent", evidence.Detail);
    }

    [Fact]
    public void SilenceAtTheFloorIsNotAPass()
    {
        // −60 dB is Godot's floor for a quiet bus; treating it as sound would make the probe a rubber stamp.
        Assert.False(AudioStartProbe.Decide(0, -60).Observed);
        Assert.True(AudioStartProbe.Decide(0, -59.9).Observed);
    }

    [Fact]
    public void TheMovieSignalWinsWhenBothArePresent()
    {
        AudioStartProbe.Evidence evidence = AudioStartProbe.Decide(0.5, -5);

        Assert.True(evidence.Observed);
        Assert.Contains("movie sink", evidence.Detail);
    }

    [Fact]
    public void TheSilenceFloorIsTheDocumentedOne()
        => Assert.Equal(-60.0, AudioStartProbe.SilenceDb);

    [Fact]
    public void TheEvidenceIsReportedAsACheckpointNotAsAPassByDefault()
    {
        // The wiring contract: the shell reports exactly what the probe returned. A silent prologue must read "fail".
        var lines = new List<(LogLevel Level, string Text)>();
        var trace = new PrologueTrace((level, line) => lines.Add((level, line)), session: "S1");
        AudioStartProbe.Evidence silent = AudioStartProbe.Decide(0, AudioStartProbe.SilenceDb);

        trace.Checkpoint(PrologueCheckpoint.AudioStart, silent.Observed, silent.Detail);

        Assert.Equal(LogLevel.Warning, lines[0].Level);
        Assert.Contains("checkpoint=audio-start fail detail=no audible signal", lines[0].Text);
    }
}
