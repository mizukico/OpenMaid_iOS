namespace Ome.Platform.Ios.Tests;

/// <summary>
/// The body-text preview (#W97): decode by layer, show file offsets, and mark the calibration sample
/// (<c>SC0000.BIN 0x373FC</c> → 被鲜红的远海怀抱着) so a build can prove the prologue line is Chinese.
/// </summary>
public sealed class ScriptPreviewTests
{
    private static readonly string RealData = Environment.GetEnvironmentVariable("OME_GAME_DATA") ?? @"F:\download\CKDDM";

    /// <summary>GBK bytes of 被鲜红的远海怀抱着, read out of the real loose SC0000.BIN.</summary>
    private static readonly byte[] LooseGbk = Convert.FromHexString("b1bbcfcabaecb5c4d4b6baa3bbb3b1a7d7c5");

    /// <summary>CP932 bytes of 真紅の絶海に抱かれて, read out of the archive copy.</summary>
    private static readonly byte[] ArchiveCp932 = Convert.FromHexString("905e8d6782cc90e28a4382c995f882a982ea82c4");

    [Fact]
    public void SyntheticBytesDecodeDifferentlyPerLayer()
    {
        string loose = Sys4TextDecoding.Decode(LooseGbk, Sys4TextLayer.Loose);
        string archive = Sys4TextDecoding.Decode(ArchiveCp932, Sys4TextLayer.Archive);

        Assert.Equal("被鲜红的远海怀抱着", loose);
        Assert.Equal("真紅の絶海に抱かれて", archive);
        Assert.NotEqual(loose, Sys4TextDecoding.Decode(LooseGbk, Sys4TextLayer.Archive));
        Assert.NotEqual(archive, Sys4TextDecoding.Decode(ArchiveCp932, Sys4TextLayer.Loose));
    }

    [Fact]
    public void MissingCharactersAreCountedInReadingOrder()
    {
        IReadOnlyList<char> missing = HanziCoverage.MissingIn("被鲜红的远海怀抱着", ch => ch is not ('鲜' or '红'));

        Assert.Equal(['鲜', '红'], missing);
        Assert.Empty(HanziCoverage.MissingIn("被鲜红的", _ => true));
    }

    [Fact]
    public void OffsetsAreTheOperandPositionsInTheFile()
    {
        // Two dwords (type 2 + string index 2), then the string dwords: its first byte sits at 0x3C + 2*4.
        byte[] script = ScriptWithOneString(LooseGbk);

        ScriptPreview preview = ScriptPreviewBuilder.Build("SC0000.BIN", script, skip: 0, take: 10, Sys4TextLayer.Loose);

        Assert.Equal(1, preview.TotalLines);
        PreviewLine line = Assert.Single(preview.Lines);
        Assert.Equal(0x3C + 2 * 4, line.Offset);
        Assert.Equal("被鲜红的远海怀抱着", line.Text);
    }

    [Fact]
    public void RealProbeShowsTheCalibrationLineAtItsOffset()
    {
        if (!Directory.Exists(RealData))
        {
            return;
        }
        string probe = Path.Combine(RealData, "SC0000.BIN");
        if (!File.Exists(probe))
        {
            return;
        }

        ScriptPreview preview = ScriptPreviewBuilder.Build(probe, skip: 0, take: int.MaxValue);

        Assert.True(preview.TotalLines > 200, $"expected a script with text, got {preview.TotalLines}");
        PreviewLine known = Assert.Single(preview.Lines, l => l.IsKnownSample);
        Assert.Equal(ScriptPreview.KnownOffset, known.Offset);
        Assert.Equal(ScriptPreview.KnownText, known.Text);
        Assert.True(preview.ShowsKnownSample);
    }

    /// <summary>An S4IC script whose only operand is one inline string (XOR 0xFF, NUL padded).</summary>
    private static byte[] ScriptWithOneString(byte[] operand)
    {
        var bytes = new List<byte>(operand);
        bytes.Add(0);
        while (bytes.Count % 4 != 0)
        {
            bytes.Add(0);
        }

        var dwords = new List<uint> { 2, 2 };
        for (int i = 0; i < bytes.Count; i += 4)
        {
            uint x = (uint)(bytes[i] | (bytes[i + 1] << 8) | (bytes[i + 2] << 16) | (bytes[i + 3] << 24));
            dwords.Add(x ^ 0xFFFFFFFFu);
        }

        byte[] file = new byte[0x3C + dwords.Count * 4];
        System.Text.Encoding.ASCII.GetBytes("SYS4438 ").CopyTo(file, 0);
        file[8] = 0x0b;
        for (int i = 0; i < dwords.Count; i++)
        {
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(0x3C + i * 4), dwords[i]);
        }
        return file;
    }
}
