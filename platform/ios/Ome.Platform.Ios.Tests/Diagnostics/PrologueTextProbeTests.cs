using Ome.Platform.Ios.Diagnostics;

namespace Ome.Platform.Ios.Tests.Diagnostics;

/// <summary>
/// The data-side prologue beats (#W131): the prologue script resolves loose-first, its strings decode by layer, and the
/// font beat only passes when a font was actually asked about every character.
/// </summary>
public sealed class PrologueTextProbeTests
{
    private static readonly string ArterialData = Environment.GetEnvironmentVariable("OME_GAME_DATA") ?? @"F:\download\CKDDM";

    private static bool HasArterial => Directory.Exists(ArterialData) && File.Exists(Path.Combine(ArterialData, "SYS4INI.BIN"));

    [Fact]
    public void ThePrologueScriptDecodesAsLooseGbkText()
    {
        if (!HasArterial)
        {
            return;
        }

        ResourceProvider provider = ResourceProvider.Open(ArterialData);
        PrologueTextReport report = PrologueTextProbe.Probe(provider);

        Assert.True(report.Ok, report.Detail);
        Assert.Equal(Sys4TextLayer.Loose, report.Layer);
        Assert.True(report.Strings > 0);
        Assert.True(report.CjkCharacters > 100);
        Assert.Contains("layer=Loose", report.Detail);
        Assert.False(report.FontApplied);

        (bool ok, string detail) = PrologueTextProbe.TextDecode(report);
        Assert.True(ok);
        Assert.Contains("SC0000.BIN", detail);
    }

    [Fact]
    public void ACompleteFontPassesTheFontBeat()
    {
        if (!HasArterial)
        {
            return;
        }

        ResourceProvider provider = ResourceProvider.Open(ArterialData);
        PrologueTextReport report = PrologueTextProbe.Probe(provider, hasGlyph: _ => true);

        Assert.True(report.Ok);
        Assert.True(report.FontApplied);
        Assert.Equal(0, report.MissingGlyphs);
        (bool ok, string detail) = PrologueTextProbe.FontResolve(report);
        Assert.True(ok);
        Assert.Contains("glyphs complete", detail);
    }

    [Fact]
    public void AMissingGlyphFailsTheFontBeatAndIsNamed()
    {
        if (!HasArterial)
        {
            return;
        }

        ResourceProvider provider = ResourceProvider.Open(ArterialData);
        // The known calibration line is 被鲜红的远海怀抱着; refusing 被 must show up by name.
        PrologueTextReport report = PrologueTextProbe.Probe(provider, hasGlyph: ch => ch != '被');

        Assert.False(report.Ok);
        Assert.True(report.MissingGlyphs > 0);
        Assert.Contains('被', report.MissingSamples);
        (bool ok, string detail) = PrologueTextProbe.FontResolve(report);
        Assert.False(ok);
        Assert.Contains("被", detail);
    }

    [Fact]
    public void AProbeWithoutAFontCannotClaimFontResolve()
    {
        if (!HasArterial)
        {
            return;
        }

        ResourceProvider provider = ResourceProvider.Open(ArterialData);
        PrologueTextReport report = PrologueTextProbe.Probe(provider);

        (bool ok, string detail) = PrologueTextProbe.FontResolve(report);
        Assert.False(ok);
        Assert.Contains("no font applied", detail);
    }

    [Fact]
    public void AnUnknownScriptFailsWithTheReasonInsteadOfThrowing()
    {
        if (!HasArterial)
        {
            return;
        }

        ResourceProvider provider = ResourceProvider.Open(ArterialData);
        PrologueTextReport report = PrologueTextProbe.Probe(provider, "NO_SUCH_SCRIPT.BIN");

        Assert.False(report.Ok);
        Assert.Contains("resolve failed", report.Detail);
        Assert.Equal("NO_SUCH_SCRIPT.BIN", report.Script);
    }
}
