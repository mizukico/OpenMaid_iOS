namespace Ome.Platform.Ios.Tests;

/// <summary>
/// The layer rule from the audit (#W72): the loose file is the GBK translation, the archive copy is the CP932
/// original, and the choice must come from the layer — not from sniffing, because both encodings decode either
/// byte string without error.
/// </summary>
public sealed class Sys4TextDecodingTests
{
    // The same sentence in the two layers, read out of the real data (F:\download\CKDDM):
    //   loose  SC0000.BIN at 226,300  → GBK   被鲜红的远海怀抱着
    //   archive SC0000.BIN at 226,304 (DATA1.ALF) → CP932 真紅の絶海に抱かれて
    private static readonly byte[] LooseGbk = Convert.FromHexString("b1bbcfcabaecb5c4d4b6baa3bbb3b1a7d7c5");

    private static readonly byte[] ArchiveCp932 = Convert.FromHexString(
        "905e8d6782cc90e28a4382c995f882a982ea82c4");

    [Fact]
    public void TheSameSentenceDecodesPerLayer()
    {
        Assert.Equal("被鲜红的远海怀抱着", Sys4TextDecoding.Decode(LooseGbk, Sys4TextLayer.Loose));
        Assert.Equal("真紅の絶海に抱かれて", Sys4TextDecoding.Decode(ArchiveCp932, Sys4TextLayer.Archive));

        // Swapping the layers is exactly the bug: the bytes still "decode", they just stop being text.
        Assert.NotEqual("被鲜红的远海怀抱着", Sys4TextDecoding.Decode(LooseGbk, Sys4TextLayer.Archive));
        Assert.NotEqual("真紅の絶海に抱かれて", Sys4TextDecoding.Decode(ArchiveCp932, Sys4TextLayer.Loose));
    }

    [Fact]
    public void BothEncodingsAcceptBothByteStringsSoSniffingCannotDecide()
    {
        // This is why the rule is "layer decides": neither decoder rejects the other layer's bytes.
        Assert.NotEmpty(Sys4TextDecoding.Decode(ArchiveCp932, Sys4TextLayer.Loose));
        Assert.NotEmpty(Sys4TextDecoding.Decode(LooseGbk, Sys4TextLayer.Archive));
        Assert.DoesNotContain('\uFFFD', Sys4TextDecoding.Decode(ArchiveCp932, Sys4TextLayer.Loose));
        Assert.DoesNotContain('\uFFFD', Sys4TextDecoding.Decode(LooseGbk, Sys4TextLayer.Archive));
    }

    [Fact]
    public void MissingLooseFileSwitchesToTheArchiveAndStaysJapanese()
    {
        Assert.Equal(Sys4TextLayer.Loose, Sys4TextDecoding.LayerFor(loosePresent: true));
        Assert.Equal(Sys4TextLayer.Archive, Sys4TextDecoding.LayerFor(loosePresent: false));

        string withLoose = Sys4TextDecoding.DecodeResource(LooseGbk, ArchiveCp932, out Sys4TextLayer usedLoose);
        Assert.Equal(Sys4TextLayer.Loose, usedLoose);
        Assert.Equal("被鲜红的远海怀抱着", withLoose);

        // The boundary case: the loose file is gone, so the archive original is read as CP932 — not force-read
        // through GBK, which would paint mojibake over the whole line.
        string fallback = Sys4TextDecoding.DecodeResource(null, ArchiveCp932, out Sys4TextLayer usedArchive);
        Assert.Equal(Sys4TextLayer.Archive, usedArchive);
        Assert.Equal("真紅の絶海に抱かれて", fallback);

        string emptyLoose = Sys4TextDecoding.DecodeResource(Array.Empty<byte>(), ArchiveCp932, out Sys4TextLayer usedEmpty);
        Assert.Equal(Sys4TextLayer.Archive, usedEmpty);
        Assert.Equal("真紅の絶海に抱かれて", emptyLoose);
    }

    [Fact]
    public void ImportTellsTheUserThatArchiveFallbackShowsJapanese()
    {
        string message = GameImportMessages.ForArchiveFallback(87);
        Assert.Contains("87 个脚本没有散文件", message);
        Assert.Contains("汉化没有覆盖", message);
        Assert.Contains("日文", message);
        Assert.Contains("不是导入出错", message);
        Assert.Contains("汉化没有覆盖", GameImportMessages.ArchiveFallbackJapanese);
    }
}
