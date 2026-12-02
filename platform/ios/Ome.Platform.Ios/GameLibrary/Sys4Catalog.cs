using System.Buffers.Binary;
using System.Text;

namespace Ome.Platform.Ios;

/// <summary>One record of an S4IC/S4AC catalog: a named file inside one of the game's archives.</summary>
/// <param name="Name">The resource name stored in the catalog (cp932, NUL-terminated in the file).</param>
/// <param name="ArchiveId">Index into <see cref="Sys4Catalog.Archives"/>.</param>
/// <param name="FileNumber">Sequence number inside that archive.</param>
/// <param name="Offset">Byte offset of the resource inside the archive.</param>
/// <param name="Size">Byte length of the resource.</param>
public sealed record Sys4CatalogRecord(string Name, int ArchiveId, int FileNumber, long Offset, long Size);

/// <summary>
/// A parsed <c>SYS4INI.BIN</c> or <c>APPEND0N.AAI</c> catalog: the game's own answer key mapping a resource name
/// to an archive, an offset and a length.
/// </summary>
/// <remarks>
/// Container: 8-byte signature (<c>S4IC</c> / <c>S4AC</c> families), then a little-endian u32 packed length at a
/// signature-specific offset, then an LZSS stream (GARbro variant: 0x1000-byte ring buffer, initial position
/// 0xFEE, 1 = literal, 0 = two-byte back-reference of length 3 + low nibble). The decompressed stream starts with
/// the archive-name list followed by the fixed-size records. This mirrors the reference implementation in
/// <c>tools/audit/validate-game-data.py</c> byte for byte, so the managed import check and that script agree.
/// </remarks>
public sealed class Sys4Catalog
{
    private const int FrameSize = 0x1000;
    private const int FrameInitPos = 0xFEE;
    private const int ArcNameLen = 256;
    private const int FileEntryLen = 80;
    private const int MaxArchives = 64;
    private const int MaxRecords = 1_000_000;
    private const string Placeholder = "@";

    private static readonly Dictionary<string, int> DataOffsets = new(StringComparer.Ordinal)
    {
        ["S4AC"] = 0x114,
        ["S4IC"] = 0x134,
        ["S3IC"] = 0x134,
        ["S3IN"] = 0x12C,
    };

    private Sys4Catalog(string signature, IReadOnlyList<string> archives, IReadOnlyList<Sys4CatalogRecord> records,
        int packedSize, int decompressedSize)
    {
        Signature = signature;
        Archives = archives;
        Records = records;
        PackedSize = packedSize;
        DecompressedSize = decompressedSize;
    }

    /// <summary>The four-character signature at offset 0 (<c>S4IC</c> / <c>S4AC</c> / …).</summary>
    public string Signature { get; }

    /// <summary>The archive names the catalog mounts, in the order it stores them.</summary>
    public IReadOnlyList<string> Archives { get; }

    /// <summary>Every record, including <c>@</c> placeholders.</summary>
    public IReadOnlyList<Sys4CatalogRecord> Records { get; }

    /// <summary>Length of the compressed stream that follows the signature-specific header field.</summary>
    public int PackedSize { get; }

    /// <summary>Length of the decompressed catalog stream.</summary>
    public int DecompressedSize { get; }

    /// <summary>Records with a real name (placeholders <c>@</c> excluded), as the validator counts them.</summary>
    public IReadOnlyList<Sys4CatalogRecord> RealRecords =>
        Records.Where(r => r.Name != Placeholder).ToList();

    /// <summary>Reads and parses a catalog file.</summary>
    /// <param name="path">File to read; opened read-only.</param>
    /// <returns>The parsed catalog.</returns>
    /// <exception cref="InvalidDataException">The signature, the packed length, the LZSS stream or the record
    /// counts are not consistent with an S4IC/S4AC catalog.</exception>
    public static Sys4Catalog Load(string path)
    {
        byte[] raw = File.ReadAllBytes(path);
        if (raw.Length < 4)
        {
            throw new InvalidDataException("catalog is shorter than its signature");
        }

        string sig4 = Encoding.ASCII.GetString(raw, 0, 4);
        if (!DataOffsets.TryGetValue(sig4, out int at))
        {
            throw new InvalidDataException($"unknown catalog signature 0x{Convert.ToHexString(raw, 0, Math.Min(8, raw.Length))}");
        }
        if (at + 4 > raw.Length)
        {
            throw new InvalidDataException("catalog header is truncated");
        }

        int packed = (int)BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(at, 4));
        if (packed < 0 || at + 4 + packed > raw.Length)
        {
            throw new InvalidDataException($"packed stream truncated: {raw.Length - at - 4} of {packed} bytes");
        }

        byte[] blob = LzssDecompress(raw.AsSpan(at + 4, packed));
        if (blob.Length < 8)
        {
            throw new InvalidDataException("decompressed catalog is empty");
        }

        int arcCount = (int)BinaryPrimitives.ReadUInt32LittleEndian(blob);
        if (arcCount is < 0 or > MaxArchives)
        {
            throw new InvalidDataException($"implausible archive count {arcCount}");
        }

        var archives = new List<string>(arcCount);
        int p = 4;
        for (int i = 0; i < arcCount; i++)
        {
            if (p + ArcNameLen > blob.Length)
            {
                throw new InvalidDataException("archive-name table is truncated");
            }
            archives.Add(CString(blob.AsSpan(p, ArcNameLen)));
            p += ArcNameLen;
        }
        if (p + 4 > blob.Length)
        {
            throw new InvalidDataException("record count is missing");
        }

        int recordCount = (int)BinaryPrimitives.ReadUInt32LittleEndian(blob.AsSpan(p, 4));
        p += 4;
        if (recordCount is < 0 or > MaxRecords)
        {
            throw new InvalidDataException($"implausible record count {recordCount}");
        }
        if (p + (long)recordCount * FileEntryLen > blob.Length)
        {
            throw new InvalidDataException($"record table is truncated: {recordCount} records");
        }

        var records = new List<Sys4CatalogRecord>(recordCount);
        for (int i = 0; i < recordCount; i++)
        {
            int at2 = p + i * FileEntryLen;
            string name = CString(blob.AsSpan(at2, 64));
            int archiveId = (int)BinaryPrimitives.ReadUInt32LittleEndian(blob.AsSpan(at2 + 64, 4));
            int fileNumber = (int)BinaryPrimitives.ReadUInt32LittleEndian(blob.AsSpan(at2 + 68, 4));
            long offset = BinaryPrimitives.ReadUInt32LittleEndian(blob.AsSpan(at2 + 72, 4));
            long size = BinaryPrimitives.ReadUInt32LittleEndian(blob.AsSpan(at2 + 76, 4));
            records.Add(new Sys4CatalogRecord(name, archiveId, fileNumber, offset, size));
        }

        return new Sys4Catalog(sig4, archives, records, packed, blob.Length);
    }

    private static string CString(ReadOnlySpan<byte> field)
    {
        int nul = field.IndexOf((byte)0);
        if (nul >= 0)
        {
            field = field[..nul];
        }
        // The reference script decodes names as cp932; every name in this release is ASCII (25,057 records across
        // SYS4INI + the four AAI files: zero non-ASCII), and Latin-1 is byte-for-byte identical to cp932 there. It
        // is used instead of Encoding.GetEncoding(932) because the codepage provider is an extra dependency that a
        // NativeAOT device build would have to carry: on an all-ASCII name the two cannot differ.
        return Encoding.Latin1.GetString(field);
    }

    private static byte[] LzssDecompress(ReadOnlySpan<byte> src)
    {
        byte[] frame = new byte[FrameSize];
        int fpos = FrameInitPos;
        var output = new List<byte>(src.Length * 4);
        int i = 0;
        while (i < src.Length)
        {
            byte control = src[i++];
            for (int bit = 1; bit <= 0x80; bit <<= 1)
            {
                if ((control & bit) != 0)
                {
                    if (i >= src.Length)
                    {
                        return output.ToArray();
                    }
                    byte literal = src[i++];
                    output.Add(literal);
                    frame[fpos] = literal;
                    fpos = (fpos + 1) & 0xFFF;
                }
                else
                {
                    if (i + 1 >= src.Length)
                    {
                        return output.ToArray();
                    }
                    int lo = src[i];
                    int hi = src[i + 1];
                    i += 2;
                    int offset = ((hi & 0xF0) << 4) | lo;
                    int count = 3 + (hi & 0x0F);
                    for (int n = 0; n < count; n++)
                    {
                        byte b = frame[offset & 0xFFF];
                        offset++;
                        output.Add(b);
                        frame[fpos] = b;
                        fpos = (fpos + 1) & 0xFFF;
                    }
                }
            }
        }
        return output.ToArray();
    }
}
