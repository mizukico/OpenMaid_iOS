using Ome.Platform.Ios.Diagnostics;

namespace Ome.Platform.Ios.Tests.Diagnostics;

/// <summary>
/// The front end's collection of the prologue beats (#W131): what it recorded comes out in the fixed six-beat order, and
/// a beat it never recorded is written as a failure with <c>detail=not reported</c> — the same reading a device report
/// applies to a step that never ran.
/// </summary>
public sealed class PrologueBeatsTests
{
    private static PrologueTrace Trace(out List<(LogLevel Level, string Text)> lines, string session = "S1")
    {
        var captured = new List<(LogLevel, string)>();
        lines = captured;
        return new PrologueTrace((level, line) => captured.Add((level, line)), session);
    }

    [Fact]
    public void FourReportedBeatsComeOutInTheFixedOrder()
    {
        PrologueTrace trace = Trace(out List<(LogLevel Level, string Text)> lines);
        var beats = new PrologueBeats();
        beats.Report(PrologueCheckpoint.TextDecode, true, "SC0000.BIN 278 strings");
        beats.Report(PrologueCheckpoint.FontResolve, true, "PingFang SC covers all");
        beats.Report(PrologueCheckpoint.ScriptLoad, true, "SC0000.BIN (first step seen)");
        beats.Report(PrologueCheckpoint.Draw, true, "frame drawn");

        IReadOnlyList<string> round = beats.WriteRound(trace);

        Assert.Equal(6, round.Count);
        Assert.StartsWith("session=S1 checkpoint=script-load ok detail=SC0000.BIN (first step seen)", round[0]);
        Assert.StartsWith("session=S1 checkpoint=text-decode ok detail=SC0000.BIN 278 strings", round[1]);
        Assert.StartsWith("session=S1 checkpoint=texture-load fail detail=not reported", round[2]);
        Assert.StartsWith("session=S1 checkpoint=font-resolve ok", round[3]);
        Assert.StartsWith("session=S1 checkpoint=draw ok detail=frame drawn", round[4]);
        Assert.StartsWith("session=S1 checkpoint=audio-start fail detail=not reported", round[5]);
        Assert.Equal(6, lines.Count);
    }

    [Fact]
    public void ABeatNobodyReportedIsAFailure()
    {
        PrologueTrace trace = Trace(out List<(LogLevel Level, string Text)> lines);
        var beats = new PrologueBeats();
        beats.Report(PrologueCheckpoint.ScriptLoad, true, "SC0000.BIN");
        beats.Report(PrologueCheckpoint.TextDecode, true, "GBK");
        beats.Report(PrologueCheckpoint.FontResolve, false, "missing 3: 鲜 红 被");

        IReadOnlyList<string> round = beats.WriteRound(trace);

        Assert.Contains("checkpoint=font-resolve fail detail=missing 3", round[3]);
        Assert.Equal(LogLevel.Warning, lines[3].Level);
        // Audio never reported: the shell has no observation point for it, and the round says so instead of guessing.
        Assert.Equal("fail", round[5].Split(' ')[2]);
        Assert.Contains("detail=not reported", round[5]);
    }

    [Fact]
    public void RepeatedBeatsKeepTheLastObservation()
    {
        var beats = new PrologueBeats();
        beats.Report(PrologueCheckpoint.TextureLoad, true, "SO020A.AGF");
        beats.Report(PrologueCheckpoint.TextureLoad, false, "refused: SC0001.AGF");

        IReadOnlyList<(PrologueCheckpoint Checkpoint, bool Ok, string? Detail)> results = beats.Results;

        (PrologueCheckpoint Checkpoint, bool Ok, string? Detail) texture = Assert.Single(results);
        Assert.Equal(PrologueCheckpoint.TextureLoad, texture.Checkpoint);
        Assert.False(texture.Ok);
        Assert.Equal("refused: SC0001.AGF", texture.Detail);
    }

    [Fact]
    public void MissingListsExactlyTheUnreportedBeats()
    {
        var beats = new PrologueBeats();
        beats.Report(PrologueCheckpoint.ScriptLoad, true, "SC0000.BIN");
        beats.Report(PrologueCheckpoint.TextDecode, true, "GBK");

        Assert.Equal(2, beats.Count);
        Assert.True(beats.Reported(PrologueCheckpoint.ScriptLoad));
        Assert.False(beats.Reported(PrologueCheckpoint.AudioStart));
        Assert.Equal(
            new[] { PrologueCheckpoint.TextureLoad, PrologueCheckpoint.FontResolve, PrologueCheckpoint.Draw, PrologueCheckpoint.AudioStart },
            beats.Missing);
    }

    [Fact]
    public void NoTraceWritesNothing()
    {
        var beats = new PrologueBeats();
        beats.Report(PrologueCheckpoint.ScriptLoad, true, "SC0000.BIN");

        Assert.Empty(beats.WriteRound(trace: null));
        Assert.Equal(1, beats.Count);
    }
}
