namespace Ome.Platform.Ios.Tests.Text;

/// <summary>
/// The shell's font fallback rule (#W159): the decision always comes back with a usable source, a package without any
/// font file is an ordinary choice (system font, no CJK) rather than a missing value, and the order is fixed.
/// </summary>
public sealed class FontSourcePolicyTests
{
    [Fact]
    public void ABundledFontWinsOverEverythingElse()
    {
        FontChoice withBoth = FontSourcePolicy.Decide(bundledUsable: true, embeddedUsable: true, systemHasCjk: true);
        FontChoice onlyBundled = FontSourcePolicy.Decide(bundledUsable: true, embeddedUsable: false, systemHasCjk: false);

        Assert.Equal(FontSource.Bundled, withBoth.Source);
        Assert.Equal(FontSource.Bundled, onlyBundled.Source);
        Assert.Equal("bundled", withBoth.Detail);
        Assert.True(withBoth.HasCjk);
    }

    [Fact]
    public void TheEmbeddedEngineFontIsSecond()
    {
        FontChoice embedded = FontSourcePolicy.Decide(bundledUsable: false, embeddedUsable: true, systemHasCjk: true);

        Assert.Equal(FontSource.Embedded, embedded.Source);
        Assert.Equal("embedded", embedded.Detail);
        Assert.True(embedded.HasCjk);
    }

    [Fact]
    public void TheSystemFontIsTheLastAnswer()
    {
        FontChoice system = FontSourcePolicy.Decide(bundledUsable: false, embeddedUsable: false, systemHasCjk: true);

        Assert.Equal(FontSource.System, system.Source);
        Assert.Equal("system", system.Detail);
        Assert.True(system.HasCjk);
    }

    [Fact]
    public void NoFontAtAllIsAChoiceNotAMissingValue()
    {
        // The state the device hit: the package carries no font file and the system font cannot draw a hanzi.
        FontChoice none = FontSourcePolicy.Decide(bundledUsable: false, embeddedUsable: false, systemHasCjk: false);

        Assert.Equal(FontSource.System, none.Source);
        Assert.False(none.HasCjk);
        Assert.Contains("no CJK", none.Detail);
        Assert.NotEqual(FontSource.None, none.Source);
    }

    [Fact]
    public void TheOrderIsBundledThenEmbeddedThenSystem()
    {
        Assert.Equal(
            new[] { FontSource.Bundled, FontSource.Embedded, FontSource.System },
            FontSourcePolicy.Order);
    }
}
