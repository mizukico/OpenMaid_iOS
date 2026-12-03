using Ome.Platform.Ios.Diagnostics;

namespace Ome.Platform.Ios.Tests.Diagnostics;

/// <summary>
/// The prologue's three facts and six beats, as the lines a device report greps: the jump's real target, the value behind
/// global 12613 with the picture it resolves to, the <c>id=43 → SO020A.AGF</c> cross-check (error when it differs), and the
/// checkpoints in a fixed order with unreported beats marked as failures.
/// </summary>
public sealed class PrologueTraceTests
{
    private sealed record Line(LogLevel Level, string Text);

    private static PrologueTrace Trace(out List<Line> lines, string session = "S1")
    {
        var captured = new List<Line>();
        lines = captured;
        return new PrologueTrace((level, line) => captured.Add(new Line(level, line)), session);
    }

    [Fact]
    public void TheJumpLineNamesTheTargetAndItsGlobal()
    {
        PrologueTrace trace = Trace(out List<Line> lines);

        Assert.True(trace.Jump("SC0000.BIN", 0x5, from: "global:1481"));

        Assert.Equal("session=S1 jump target=SC0000.BIN from=global:1481 id=0x5", lines[0].Text);
        Assert.Equal(LogLevel.Info, lines[0].Level);
        Assert.True(trace.JumpLogged);
    }

    [Fact]
    public void AShellThatCannotAttributeTheJumpWritesTheTargetAlone()
    {
        // W135: Godot exposes the script entry (GodotTraceSink.LatestStep) but not the call-script id, so the line carries
        // the target and nothing invented.
        PrologueTrace trace = Trace(out List<Line> lines);

        Assert.True(trace.Jump("SC0000.BIN"));

        Assert.Equal("session=S1 jump target=SC0000.BIN", lines[0].Text);
        Assert.DoesNotContain("from=", lines[0].Text);
        Assert.DoesNotContain("id=", lines[0].Text);
    }

    [Fact]
    public void AVMDispatchedCallScriptSaysSoInsteadOfClaimingGlobal1481()
    {
        PrologueTrace trace = Trace(out List<Line> lines);

        trace.Jump("SC0000.BIN", 0x5, from: "call-script");

        Assert.Contains("from=call-script id=0x5", lines[0].Text);
        Assert.DoesNotContain("global:1481", lines[0].Text);
    }

    [Fact]
    public void AnUnresolvedJumpSaysSoInsteadOfGuessing()
    {
        PrologueTrace trace = Trace(out List<Line> lines);

        Assert.False(trace.Jump(null));

        Assert.Equal("session=S1 jump target=unresolved", lines[0].Text);
        Assert.Contains("target=unresolved", lines[0].Text);
    }

    [Fact]
    public void TheTextureGlobalLineCarriesBothTheValueAndItsResolution()
    {
        PrologueTrace trace = Trace(out List<Line> lines);

        trace.TextureGlobal(12613, "SO020A.AGF");
        trace.TextureGlobal(0, null);

        Assert.Equal("session=S1 texture-global value=12613 resolved=SO020A.AGF", lines[0].Text);
        Assert.Equal("session=S1 texture-global value=0 resolved=unresolved", lines[1].Text);
    }

    [Fact]
    public void TheIdFortyThreeCrossCheckPassesOnTheExpectedPicture()
    {
        PrologueTrace trace = Trace(out List<Line> lines);

        Assert.True(trace.VerifySetTexture(0, 43, "SO020A.AGF"));

        Assert.Equal("session=S1 set-texture id=43 -> SO020A.AGF", lines[0].Text);
        Assert.Equal(LogLevel.Info, lines[0].Level);
    }

    [Fact]
    public void AMismatchIsAnErrorLevelLineNamingTheExpectation()
    {
        PrologueTrace trace = Trace(out List<Line> lines);

        Assert.False(trace.VerifySetTexture(0, 43, "SC0000.AGF"));

        Assert.Equal(LogLevel.Error, lines[0].Level);
        Assert.Contains("set-texture id=43 -> SC0000.AGF (expected SO020A.AGF)", lines[0].Text);
    }

    [Fact]
    public void AnUnresolvedIdFortyThreeIsAlsoAnError()
    {
        PrologueTrace trace = Trace(out List<Line> lines);

        Assert.False(trace.VerifySetTexture(0, 43, null));

        Assert.Equal(LogLevel.Error, lines[0].Level);
        Assert.Contains("-> unresolved (expected SO020A.AGF)", lines[0].Text);
    }

    [Fact]
    public void OtherPicturesAreRecordedWithoutFailing()
    {
        PrologueTrace trace = Trace(out List<Line> lines);

        Assert.True(trace.VerifySetTexture(0, 44, "SC0001.AGF"));

        Assert.Equal(LogLevel.Info, lines[0].Level);
        Assert.Contains("set-texture pack=0 id=44 -> SC0001.AGF", lines[0].Text);
    }

    [Fact]
    public void TheSixCheckpointsComeOutInTheFixedOrder()
    {
        PrologueTrace trace = Trace(out List<Line> lines);

        IReadOnlyList<string> round = trace.Round(
        [
            (PrologueCheckpoint.AudioStart, true, "bgm 0"),
            (PrologueCheckpoint.ScriptLoad, true, "SC0000.BIN"),
            (PrologueCheckpoint.TextDecode, true, "135 strings"),
            (PrologueCheckpoint.TextureLoad, true, "SO020A.AGF"),
            (PrologueCheckpoint.FontResolve, false, "no glyph for 0x8140"),
        ]);

        Assert.Equal(6, round.Count);
        Assert.Equal(6, lines.Count);
        Assert.StartsWith("session=S1 checkpoint=script-load ok detail=SC0000.BIN", round[0]);
        Assert.StartsWith("session=S1 checkpoint=text-decode ok", round[1]);
        Assert.StartsWith("session=S1 checkpoint=texture-load ok", round[2]);
        Assert.StartsWith("session=S1 checkpoint=font-resolve fail detail=no glyph", round[3]);
        Assert.StartsWith("session=S1 checkpoint=draw fail detail=not reported", round[4]);
        Assert.StartsWith("session=S1 checkpoint=audio-start ok detail=bgm 0", round[5]);
        Assert.Equal(LogLevel.Warning, lines[4].Level);      // a beat that never reported is a failure
    }

    [Fact]
    public void TheFirstTextMarkerCarriesScriptOpcodeOffsetAndLength()
    {
        PrologueTrace trace = Trace(out List<Line> lines);

        Assert.True(trace.FirstText("SC0000.BIN", 0xFF7, 0x37410, 14));

        Assert.Contains("first-text script=SC0000.BIN opcode=0xff7 at=0x37410 chars=14", lines[0].Text);
        Assert.Contains("documented-first", lines[0].Text);
        Assert.Contains("……令人压抑的风在呼啸着。", lines[0].Text);
        Assert.Equal(LogLevel.Info, lines[0].Level);
    }

    [Fact]
    public void TextFromAnotherInstructionIsRecordedButNotCalledTheDocumentedFirst()
    {
        PrologueTrace trace = Trace(out List<Line> lines);

        Assert.False(trace.FirstText("SC0000.BIN", 0xFF7, 0x1234, 5));

        Assert.Contains("at=0x1234", lines[0].Text);
        Assert.Contains("other", lines[0].Text);
    }

    [Fact]
    public void NoCharactersShownIsAWarningNotAPass()
    {
        PrologueTrace trace = Trace(out List<Line> lines);

        Assert.False(trace.FirstText("SC0000.BIN", 0xFF7, 0x37410, 0));

        Assert.Contains("chars=0", lines[0].Text);
        Assert.Contains("empty", lines[0].Text);
        Assert.Equal(LogLevel.Warning, lines[0].Level);
    }

    [Fact]
    public void TheFirstSentenceConstantsAreTheOnesTheDataShows()
    {
        Assert.Equal("SC0000.BIN", PrologueTrace.FirstScript);
        Assert.Equal(0xFF7, PrologueTrace.FirstOpcode);
        Assert.Equal(0x37410, PrologueTrace.FirstInstructionOffset);
        Assert.Equal("……令人压抑的风在呼啸着。", PrologueTrace.FirstSentence);
    }

    [Theory]
    [InlineData(PrologueCheckpoint.ScriptLoad, "script-load")]
    [InlineData(PrologueCheckpoint.TextDecode, "text-decode")]
    [InlineData(PrologueCheckpoint.TextureLoad, "texture-load")]
    [InlineData(PrologueCheckpoint.FontResolve, "font-resolve")]
    [InlineData(PrologueCheckpoint.Draw, "draw")]
    [InlineData(PrologueCheckpoint.AudioStart, "audio-start")]
    public void TheCheckpointTokensAreStable(PrologueCheckpoint checkpoint, string token)
        => Assert.Equal(token, PrologueTrace.Name(checkpoint));

    [Fact]
    public void ASingleCheckpointCarriesItsLevelAndDetail()
    {
        PrologueTrace trace = Trace(out List<Line> lines);

        trace.Checkpoint(PrologueCheckpoint.Draw, false, "nothing drawn");
        trace.Checkpoint(PrologueCheckpoint.AudioStart, true, null);

        Assert.Equal("session=S1 checkpoint=draw fail detail=nothing drawn", lines[0].Text);
        Assert.Equal(LogLevel.Warning, lines[0].Level);
        Assert.Equal("session=S1 checkpoint=audio-start ok detail=<none>", lines[1].Text);
        Assert.Equal(2, trace.CheckpointsLogged);
    }

    [Fact]
    public void TheGlobalIdsAreTheOnesTheAuditFound()
    {
        Assert.Equal(1481, PrologueTrace.JumpGlobal);
        Assert.Equal(12613, PrologueTrace.TextureGlobalId);
        Assert.Equal(43, PrologueTrace.ExpectedTextureId);
        Assert.Equal("SO020A.AGF", PrologueTrace.ExpectedTextureName);
    }
}
