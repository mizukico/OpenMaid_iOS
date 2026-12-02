using System.Text;

namespace Ome.Platform.Ios;

/// <summary>One inline string operand: where it starts in the file, and its bytes (after the codec's XOR).</summary>
/// <param name="Offset">File offset of the first character byte (<c>0x3C + index × 4</c>).</param>
/// <param name="Bytes">The operand's bytes, already XOR-decoded, NUL trimmed.</param>
public sealed record Sys4ScriptString(int Offset, byte[] Bytes);

/// <summary>
/// Reads the inline string operands out of an S4IC script, the way the engine does (operand type 2, characters
/// stored as dwords XOR <c>0xFFFFFFFF</c>, NUL-terminated).
/// </summary>
/// <remarks>
/// Used to answer one question for the import flow: does the archive copy of a script that lost its loose file
/// actually contain text? Most archive-only scripts are pure logic and carry no strings at all, so reporting them as
/// "will show Japanese" would be wrong. The offset lets a diagnostic page quote the same <c>file:0x…</c> position the
/// corpus statistics use.
/// </remarks>
public static class Sys4ScriptStrings
{
    private const int HeaderBytes = 0x3C;

    /// <summary>Every non-empty inline string operand, with its file offset, in the order the code holds them.</summary>
    /// <param name="script">The whole script file.</param>
    /// <returns>Operands with offsets; empty when the file is not an S4IC script.</returns>
    public static IReadOnlyList<Sys4ScriptString> ExtractWithOffsets(byte[] script)
    {
        ArgumentNullException.ThrowIfNull(script);
        if (script.Length < HeaderBytes || script.Length % 4 != 0 || !script.AsSpan(0, 4).SequenceEqual("SYS4"u8))
        {
            return Array.Empty<Sys4ScriptString>();
        }

        int count = (script.Length - HeaderBytes) / 4;
        var result = new List<Sys4ScriptString>();
        for (int i = 0; i < count - 1; i++)
        {
            uint type = ReadDword(script, i);
            int start = (int)ReadDword(script, i + 1);
            if (type != 2 || start < 0 || start >= count)
            {
                continue;
            }
            var raw = new List<byte>();
            int j = start;
            while (j < count)
            {
                uint x = ReadDword(script, j) ^ 0xFFFFFFFFu;
                raw.Add((byte)(x & 0xFF));
                raw.Add((byte)((x >> 8) & 0xFF));
                raw.Add((byte)((x >> 16) & 0xFF));
                raw.Add((byte)((x >> 24) & 0xFF));
                if (raw.Contains((byte)0))
                {
                    break;
                }
                j++;
            }
            int nul = raw.IndexOf((byte)0);
            byte[] text = (nul >= 0 ? raw.GetRange(0, nul) : raw).ToArray();
            if (text.Length > 0)
            {
                result.Add(new Sys4ScriptString(HeaderBytes + start * 4, text));
            }
        }
        return result;
    }

    /// <summary>Every non-empty inline string operand of the script, without offsets (kept for existing callers).</summary>
    /// <param name="script">The whole script file.</param>
    /// <returns>Raw operand bytes (after the XOR); empty when the file is not an S4IC script.</returns>
    public static IReadOnlyList<byte[]> Extract(byte[] script) =>
        ExtractWithOffsets(script).Select(s => s.Bytes).ToList();

    /// <summary>
    /// Whether the script holds at least one operand that is real text: non-ASCII, no control byte, no 0xFF (a
    /// structure mis-hit), and strictly decodable as CP932 or GBK into CJK/kana.
    /// </summary>
    /// <param name="script">The whole script file.</param>
    /// <returns><c>true</c> when the archive copy would really render text.</returns>
    public static bool HasDisplayableText(byte[] script) =>
        ExtractWithOffsets(script).Any(s => IsDisplayable(s.Bytes));

    /// <summary>Whether one operand is real text: non-ASCII, no control byte, no 0xFF, strict CP932/GBK + CJK.</summary>
    /// <param name="raw">The operand bytes after the XOR.</param>
    /// <returns><c>true</c> when it would render as text.</returns>
    public static bool IsDisplayable(byte[] raw)
    {
        ArgumentNullException.ThrowIfNull(raw);
        if (raw.Length < 2 || !raw.Any(b => b >= 0x80) || raw.Any(b => b < 0x20 || b == 0x7F) || raw.Contains((byte)0xFF))
        {
            return false;
        }
        if (Sys4TextDecoding.TryDecodeStrict(raw, Sys4TextLayer.Archive, out string cp932) && ContainsCjk(cp932))
        {
            return true;
        }
        return Sys4TextDecoding.TryDecodeStrict(raw, Sys4TextLayer.Loose, out string gbk) && ContainsCjk(gbk);
    }

    /// <summary>Whether the text holds a CJK ideograph or kana (i.e. it would look like text to a player).</summary>
    /// <param name="text">Decoded text.</param>
    /// <returns><c>true</c> when it contains a CJK/kana code point.</returns>
    public static bool ContainsCjk(string text)
    {
        foreach (char ch in text)
        {
            int o = ch;
            if (o is >= 0x3040 and <= 0x30FF or >= 0x3400 and <= 0x4DBF or >= 0x4E00 and <= 0x9FFF
                or >= 0xF900 and <= 0xFAFF or >= 0xFF66 and <= 0xFF9F)
            {
                return true;
            }
        }
        return false;
    }

    private static uint ReadDword(byte[] script, int index) =>
        BitConverter.ToUInt32(script, HeaderBytes + index * 4);
}
