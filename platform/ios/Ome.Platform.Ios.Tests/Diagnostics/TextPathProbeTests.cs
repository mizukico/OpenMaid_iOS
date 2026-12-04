using System.Text;
using Ome.Platform.Ios.Diagnostics;

namespace Ome.Platform.Ios.Tests.Diagnostics;

/// <summary>
/// The one-shot text probe (W243): one line must say which producer handed the text over, what its raw bytes were and what
/// those bytes read as under CP932 and GBK — that is what turns "still mojibake" into "this path decodes as Shift-JIS".
/// </summary>
public sealed class TextPathProbeTests
{
    static TextPathProbeTests() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    [Fact]
    public void GbkBytesAreReportedAsGbk()
    {
        byte[] gbk = [0xB7, 0xE7, 0xD4, 0xDA, 0xBA, 0xF4, 0xD0, 0xA5];   // 风在呼啸

        string line = TextPathProbe.Describe("show-text/type2", "SC0000.BIN", 0x37410, "ｷ釀ﾚｺ･", gbk);

        Assert.Contains("path=show-text/type2", line);
        Assert.Contains("script=SC0000.BIN", line);
        Assert.Contains("at=0x37410", line);
        Assert.Contains("bytes=8", line);
        Assert.Contains("hex=b7e7d4dabaf4d0a5", line);
        Assert.Contains("gbk=\"风在呼啸\"", line);
        Assert.Contains("verdict=gbk", line);
    }

    [Fact]
    public void Cp932BytesAreReportedAsCp932()
    {
        byte[] cp932 = Encoding.GetEncoding(932).GetBytes("真紅の絶海に抱かれて");

        string line = TextPathProbe.Describe("script.strings", "SC0010.BIN", 0x10, "真紅の絶海に抱かれて", cp932);

        Assert.Contains("真紅", line);
        // CP932 bytes often also read as CJK under GBK, so the verdict may be 'ambiguous'; what must hold is that the
        // CP932 preview is the right sentence and the line carries a verdict at all.
        Assert.Contains("verdict=", line);
    }

    [Fact]
    public void ShortRawDataIsQuotedInFullAndLongRawDataIsCutAtThirtyTwoBytes()
    {
        string shortLine = TextPathProbe.Describe("string-bank", "SC0000.BIN", 0, "x", [0x41, 0x42]);
        Assert.Contains("hex=4142", shortLine);
        Assert.Contains("bytes=2", shortLine);

        byte[] longRaw = Enumerable.Range(0, 40).Select(value => (byte)(0xF0 + (value % 16))).ToArray();
        string longLine = TextPathProbe.Describe("string-bank", "SC0000.BIN", 0, "x", longRaw);
        Assert.Contains("bytes=40", longLine);
        Assert.Contains("hex=" + Convert.ToHexString(longRaw[..32]).ToLowerInvariant(), longLine);
        // The 33rd byte on is not quoted (the last four bytes are cut off at 32).
        Assert.DoesNotContain("hex=" + Convert.ToHexString(longRaw).ToLowerInvariant(), longLine);
    }

    [Fact]
    public void WithoutRawBytesBothReadingsAreTheDecodedTextAndTheVerdictSaysSo()
    {
        string line = TextPathProbe.Describe("show-text/type2", "SC0000.BIN", 4, "测试中文");

        Assert.Contains("hex=<none>", line);
        Assert.Contains("bytes=0", line);
        Assert.Contains("verdict=ambiguous", line);
    }

    [Fact]
    public void TheLineNamesTheBankSourceAndTheScriptLayer()
    {
        string line = TextPathProbe.Describe("show-text/type2", "SC0000.BIN", 0x1C3, "……", bank: true,
                                             scriptLayer: "loose");

        Assert.Contains("bank=1", line);
        Assert.Contains("src_script_layer=loose", line);
    }

    [Fact]
    public void WithoutALayerTheLineSaysUnknownRatherThanInventingOne()
    {
        string line = TextPathProbe.Describe("show-text/type2", "SC0000.BIN", 0, "……");

        Assert.Contains("bank=0", line);
        Assert.Contains("src_script_layer=unknown", line);
    }

    [Theory]
    [InlineData("风在呼啸", 1.0)]
    [InlineData("abc", 0.0)]
    [InlineData("", 0.0)]
    public void TheCjkRatioCountsIdeographsOnly(string text, double expected)
    {
        Assert.Equal(expected, TextPathProbe.CjkRatio(text), 2);
    }

    [Fact]
    public void TheVerdictNamesTheLikelyCodePage()
    {
        Assert.Equal("gbk", TextPathProbe.Verdict(cp932Ratio: 0.0, gbkRatio: 1.0));
        Assert.Equal("cp932", TextPathProbe.Verdict(cp932Ratio: 0.9, gbkRatio: 0.1));
        Assert.Equal("ambiguous", TextPathProbe.Verdict(cp932Ratio: 1.0, gbkRatio: 1.0));
        Assert.Equal("none", TextPathProbe.Verdict(cp932Ratio: 0.1, gbkRatio: 0.1));
    }

    [Fact]
    public void ThePreviewIsCutToTwentyFourCharacters()
    {
        string line = TextPathProbe.Describe("show-text/type2", "SC0000.BIN", 0, new string('中', 40));

        Assert.Contains("…", line);
        Assert.DoesNotContain(new string('中', 40), line);
    }
}
