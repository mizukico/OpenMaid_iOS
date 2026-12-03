using System.Text;
using Ome.Engine.Sys4;

namespace Ome.Engine.Ios.Tests;

/// <summary>
/// The loose layer (the files a Chinese patch rewrites) is GBK; the archive's scripts stay CP932. The loader has to be told
/// which, or the prologue's Chinese text is read as Shift-JIS and reaches the screen as half-width katakana (W235).
/// </summary>
public sealed class Sys4StringCodecTests
{
    static Sys4StringCodecTests() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    /// <summary>Packs bytes the way a script stores an inline string: each dword is the four bytes XOR 0xFFFFFFFF, NUL padded.</summary>
    private static uint[] Pack(byte[] text)
    {
        var padded = new List<byte>(text);
        padded.Add(0);
        while (padded.Count % 4 != 0) padded.Add(0);
        var dwords = new uint[padded.Count / 4];
        for (int index = 0; index < dwords.Length; index++)
        {
            uint value = 0;
            for (int byteIndex = 0; byteIndex < 4; byteIndex++)
                value |= (uint)padded[index * 4 + byteIndex] << (byteIndex * 8);
            dwords[index] = value ^ 0xFFFFFFFFu;
        }

        return dwords;
    }

    private static string Decode(byte[] bytes, Encoding? encoding)
    {
        var (text, _) = Sys4StringCodec.Decode(Pack(bytes), 0, encoding: encoding);
        Assert.NotNull(text);
        return text;
    }

    [Fact]
    public void GbkBytesFromTheLooseLayerDecodeToChinese()
    {
        // "风在呼啸" in GBK; read as CP932 these bytes are the half-width katakana garbage seen on the device.
        byte[] gbk = [0xB7, 0xE7, 0xD4, 0xDA, 0xBA, 0xF4, 0xD0, 0xA5];

        string text = Decode(gbk, Encoding.GetEncoding(936));

        Assert.Equal("风在呼啸", text);
        Assert.DoesNotContain("ｷ釀ﾚｺ･", text);
    }

    [Fact]
    public void ReadingThoseSameBytesAsShiftJisIsTheBugThisFixes()
    {
        byte[] gbk = [0xB7, 0xE7, 0xD4, 0xDA, 0xBA, 0xF4, 0xD0, 0xA5];

        string wrong = Decode(gbk, Sys4TextEncoding.Strict);

        Assert.NotEqual("风在呼啸", wrong);          // the path that must not be taken for loose scripts
    }

    [Fact]
    public void ArchiveLayerJapaneseStillDecodesAsItAlwaysDid()
    {
        const string japanese = "真紅の絶海に抱かれて";
        Encoding cp932 = Encoding.GetEncoding(932);

        string text = Decode(cp932.GetBytes(japanese), Sys4TextEncoding.Strict);

        Assert.Equal(japanese, text);
    }

    [Fact]
    public void TheDefaultIsStillTheEngineOwnByteExactCp932Form()
    {
        // A half-width katakana byte is one character under Sys4TextEncoding; nothing about the archive path changed.
        string text = Decode([0xB1], Sys4TextEncoding.Strict);

        Assert.Equal("ｱ", text);
        Assert.Equal("ｱ", Decode([0xB1], null));
    }

    [Fact]
    public void TheFirstSentenceDecodesFromItsGbkBytes()
    {
        const string firstSentence = "……令人压抑的风在呼啸着。";
        byte[] gbk = Encoding.GetEncoding(936).GetBytes(firstSentence);

        string text = Decode(gbk, Encoding.GetEncoding(936));

        Assert.Equal(firstSentence, text);
        // The documented "chars=14" counts the game\x27s own terminator; UTF-16 sees 13 (two ellipsis characters + 11).`r`n        Assert.Equal(13, text.Length);
    }
}
