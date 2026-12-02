using System.Buffers.Binary;

namespace Ome.Platform.Ios;

/// <summary>
/// The code points a TrueType/OpenType font maps (its <c>cmap</c>), read without a font engine so the import and
/// diagnostics screens can answer "does this font have this character" on the host and on the device alike.
/// </summary>
public static class FontCmap
{
    /// <summary>Code points covered by the font's cmap (formats 4 and 12; TTC collections read the first face).</summary>
    /// <param name="font">The whole font file.</param>
    /// <returns>The mapped code points.</returns>
    /// <exception cref="InvalidDataException">The data is not a sfnt font or has no usable cmap.</exception>
    public static IReadOnlySet<int> CodePoints(byte[] font)
    {
        ArgumentNullException.ThrowIfNull(font);
        if (font.Length < 12)
        {
            throw new InvalidDataException("font is shorter than its header");
        }

        uint sfnt = BinaryPrimitives.ReadUInt32BigEndian(font);
        int baseOffset = 0;
        if (sfnt == 0x74746366) // 'ttcf'
        {
            if (font.Length < 16)
            {
                throw new InvalidDataException("font collection header is truncated");
            }
            baseOffset = (int)BinaryPrimitives.ReadUInt32BigEndian(font.AsSpan(12));
        }

        int tableCount = BinaryPrimitives.ReadUInt16BigEndian(font.AsSpan(baseOffset + 4));
        int cmapOffset = -1;
        for (int i = 0; i < tableCount; i++)
        {
            int at = baseOffset + 12 + i * 16;
            if (at + 16 > font.Length)
            {
                break;
            }
            string tag = System.Text.Encoding.ASCII.GetString(font, at, 4);
            if (tag == "cmap")
            {
                cmapOffset = (int)BinaryPrimitives.ReadUInt32BigEndian(font.AsSpan(at + 8));
                break;
            }
        }
        if (cmapOffset < 0)
        {
            throw new InvalidDataException("font has no cmap table");
        }

        int subtables = BinaryPrimitives.ReadUInt16BigEndian(font.AsSpan(cmapOffset + 2));
        var codePoints = new HashSet<int>();
        for (int i = 0; i < subtables; i++)
        {
            int record = cmapOffset + 4 + i * 8;
            if (record + 8 > font.Length)
            {
                break;
            }
            int subtable = cmapOffset + (int)BinaryPrimitives.ReadUInt32BigEndian(font.AsSpan(record + 4));
            if (subtable + 2 > font.Length)
            {
                continue;
            }
            int format = BinaryPrimitives.ReadUInt16BigEndian(font.AsSpan(subtable));
            switch (format)
            {
                case 4:
                    ReadFormat4(font, subtable, codePoints);
                    break;
                case 12:
                    ReadFormat12(font, subtable, codePoints);
                    break;
            }
        }
        return codePoints;
    }

    private static void ReadFormat4(byte[] font, int at, HashSet<int> into)
    {
        int segCountX2 = BinaryPrimitives.ReadUInt16BigEndian(font.AsSpan(at + 6));
        int segCount = segCountX2 / 2;
        int endsBase = at + 14;
        int startsBase = endsBase + segCountX2 + 2;
        int deltasBase = startsBase + segCountX2;
        int rangeOffsetsBase = deltasBase + segCountX2;
        for (int i = 0; i < segCount; i++)
        {
            int end = BinaryPrimitives.ReadUInt16BigEndian(font.AsSpan(endsBase + i * 2));
            int start = BinaryPrimitives.ReadUInt16BigEndian(font.AsSpan(startsBase + i * 2));
            short delta = BinaryPrimitives.ReadInt16BigEndian(font.AsSpan(deltasBase + i * 2));
            int rangeOffset = BinaryPrimitives.ReadUInt16BigEndian(font.AsSpan(rangeOffsetsBase + i * 2));
            if (start > end)
            {
                continue;
            }
            for (int code = start; code <= end && code != 0xFFFF; code++)
            {
                if (rangeOffset == 0)
                {
                    int glyph = (code + delta) & 0xFFFF;
                    if (glyph != 0)
                    {
                        into.Add(code);
                    }
                    continue;
                }
                int pos = rangeOffsetsBase + i * 2 + rangeOffset + (code - start) * 2;
                if (pos + 2 > font.Length)
                {
                    continue;
                }
                int g = BinaryPrimitives.ReadUInt16BigEndian(font.AsSpan(pos));
                if (g != 0 && (g + delta & 0xFFFF) != 0)
                {
                    into.Add(code);
                }
            }
        }
    }

    private static void ReadFormat12(byte[] font, int at, HashSet<int> into)
    {
        uint groups = BinaryPrimitives.ReadUInt32BigEndian(font.AsSpan(at + 12));
        for (uint i = 0; i < groups; i++)
        {
            int pos = at + 16 + (int)i * 12;
            if (pos + 12 > font.Length)
            {
                break;
            }
            uint start = BinaryPrimitives.ReadUInt32BigEndian(font.AsSpan(pos));
            uint end = BinaryPrimitives.ReadUInt32BigEndian(font.AsSpan(pos + 4));
            for (uint code = start; code <= end && code <= 0x10FFFF; code++)
            {
                into.Add((int)code);
            }
        }
    }
}
