using System.Globalization;
using System.Text;

namespace Ome.Platform.Ios.Diagnostics;

/// <summary>
/// One line that answers "who decoded this text, and with which code page" — the question a mojibake screenshot cannot.
/// </summary>
/// <remarks>
/// <para>
/// The prologue's text on the device came out as half-width katakana while the diagnostics' own decode of the same script read
/// proper Chinese, so two different paths were decoding the same bytes. Rather than guess which one draws the dialog, the
/// engine reports every text it presents through one hook, and this formats it: the raw bytes (hex), the byte count, the path
/// (which producer handed the text over), and what those bytes say under CP932 and under GBK, with the share of CJK ideographs
/// in each. Whichever preview looks like Chinese names the code page that path must use.
/// </para>
/// <para>
/// The judgement is deliberately crude and printed as data, not as a fix: a path that turns out to hold GBK bytes is then
/// switched to GBK at its own construction site, and the archive layer keeps CP932.
/// </para>
/// </remarks>
public static class TextPathProbe
{
    /// <summary>How many raw bytes the line quotes.</summary>
    public const int HexBytes = 32;

    /// <summary>How many characters each preview keeps.</summary>
    public const int PreviewChars = 24;

    /// <summary>
    /// Formats the probe line.
    /// </summary>
    /// <param name="path">Which producer handed the text over (<c>script.strings</c>, <c>string-bank</c>, <c>inline-operand</c>, …).</param>
    /// <param name="script">The script it came from, or empty.</param>
    /// <param name="offset">The instruction offset it came from, or -1.</param>
    /// <param name="decoded">The text as the engine produced it (what would be drawn).</param>
    /// <param name="raw">The bytes before decoding, when the producer still has them.</param>
    /// <param name="bank">Whether the producing operand was a string-bank reference.</param>
    /// <param name="scriptLayer">The executing script's layer (<c>loose</c>/<c>archive</c>), or null when unknown.</param>
    public static string Describe(string path, string script, int offset, string decoded, ReadOnlySpan<byte> raw = default,
                                  bool bank = false, string? scriptLayer = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        decoded ??= "";

        string hex = raw.Length == 0 ? "<none>" : Convert.ToHexString(raw[..Math.Min(raw.Length, HexBytes)]).ToLowerInvariant();
        int bytes = raw.Length;
        string cp932 = raw.Length == 0 ? decoded : DecodeOrPua(raw, 932);
        string gbk = raw.Length == 0 ? decoded : DecodeOrPua(raw, 936);
        string cp932Preview = Truncate(cp932);
        string gbkPreview = Truncate(gbk);
        double cp932Cjk = CjkRatio(cp932);
        double gbkCjk = CjkRatio(gbk);

        return $"text-probe path={path} script={script} at=0x{offset:x} bytes={bytes} hex={hex} "
               + $"bank={(bank ? 1 : 0)} src_script_layer={scriptLayer ?? "unknown"} "
               + $"cp932=\"{cp932Preview}\" cjk932={cp932Cjk:0.00} "
               + $"gbk=\"{gbkPreview}\" cjk936={gbkCjk:0.00} verdict={Verdict(cp932Cjk, gbkCjk)}";
    }

    /// <summary>Which decode looks like Chinese: <c>gbk</c>, <c>cp932</c>, <c>ambiguous</c> or <c>none</c>.</summary>
    /// <param name="cp932Ratio">Share of CJK ideographs in the CP932 decode.</param>
    /// <param name="gbkRatio">Share of CJK ideographs in the GBK decode.</param>
    public static string Verdict(double cp932Ratio, double gbkRatio)
    {
        const double Threshold = 0.5;
        if (gbkRatio >= Threshold && cp932Ratio < Threshold) return "gbk";
        if (cp932Ratio >= Threshold && gbkRatio < Threshold) return "cp932";
        if (cp932Ratio >= Threshold && gbkRatio >= Threshold) return "ambiguous";
        return "none";
    }

    /// <summary>The share of a string's non-space characters that are CJK ideographs.</summary>
    /// <param name="text">The text to measure.</param>
    public static double CjkRatio(string? text)
    {
        if (string.IsNullOrEmpty(text)) return 0;
        int counted = 0, cjk = 0;
        foreach (Rune rune in text.EnumerateRunes())
        {
            if (Rune.IsWhiteSpace(rune)) continue;
            counted++;
            if (IsCjkIdeograph(rune.Value)) cjk++;
        }

        return counted == 0 ? 0 : (double)cjk / counted;
    }

    private static bool IsCjkIdeograph(int scalar) =>
        scalar is >= 0x4E00 and <= 0x9FFF or >= 0x3400 and <= 0x4DBF or >= 0xF900 and <= 0xFAFF;

    private static string Truncate(string text)
    {
        string flattened = text.ReplaceLineEndings(" ");
        return flattened.Length <= PreviewChars ? flattened : flattened[..PreviewChars] + "…";
    }

    private static string DecodeOrPua(ReadOnlySpan<byte> raw, int codePage)
    {
        try
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            return Encoding.GetEncoding(codePage, EncoderFallback.ReplacementFallback,
                                        DecoderFallback.ReplacementFallback).GetString(raw);
        }
        catch (Exception)
        {
            return "<undecodable>";
        }
    }
}
