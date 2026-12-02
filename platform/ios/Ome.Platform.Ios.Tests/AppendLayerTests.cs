using System.Buffers.Binary;
using System.Text;

namespace Ome.Platform.Ios.Tests;

/// <summary>
/// The append layers are generic (#W82, audit #W76): the game mounts every <c>*.AAI</c> it finds, so the check
/// enumerates them instead of assuming 01..04, requires the equally-named <c>.ALF</c>, and requires every record to
/// fit inside it. Numbering does not have to be contiguous, and a missing later layer is not a failure.
/// </summary>
public sealed class AppendLayerTests
{
    private static readonly string RealData = Environment.GetEnvironmentVariable("OME_GAME_DATA") ?? @"F:\download\CKDDM";

    private static readonly (string Name, long Size)[] Packs =
    [
        ("DATA1.ALF", 635_742_734),
        ("DATA2.ALF", 1_681_107_129),
        ("DATA3.ALF", 242_701_957),
        ("DATA4.ALF", 851_592_429),
        ("DATA5.ALF", 608_887_316),
        ("DATA6.ALF", 625_964_852),
        ("APPEND01.ALF", 113_265_900),
        ("APPEND02.ALF", 974_975),
        ("APPEND03.ALF", 158_335_749),
        ("APPEND04.ALF", 288_089_324),
    ];

    [Fact]
    public void FourLayersPass()
    {
        if (!Directory.Exists(RealData))
        {
            return;
        }
        using var dir = FullFixture(includeAppend04: true);

        GameDataValidationResult result = GameDataValidator.Validate(dir.Path);

        Assert.True(result.Ok, string.Join("; ", result.Failed.Select(c => $"{c.Id}: {c.Detail}")));
        Assert.Equal(38, result.Checks.Count);
        Assert.Equal(4, result.Fingerprint.AppendRecords.Count);
        Assert.Contains(result.Checks, c => c.Id == "append.append04.records" && c.Ok);
    }

    [Fact]
    public void ThreeLayersWithoutAppend04StillPass()
    {
        if (!Directory.Exists(RealData))
        {
            return;
        }
        using var dir = FullFixture(includeAppend04: false);

        GameDataValidationResult result = GameDataValidator.Validate(dir.Path);

        Assert.True(result.Ok, string.Join("; ", result.Failed.Select(c => $"{c.Id}: {c.Detail}")));
        Assert.DoesNotContain(result.Checks, c => c.Id.Contains("append04", StringComparison.Ordinal));
        Assert.Equal(3, result.Fingerprint.AppendRecords.Count);
    }

    [Fact]
    public void MissingArchiveFailsAndNamesTheLayer()
    {
        if (!Directory.Exists(RealData))
        {
            return;
        }
        using var dir = FullFixture(includeAppend04: true);
        File.Delete(Path.Combine(dir.Path, "APPEND03.ALF"));

        GameDataValidationResult result = GameDataValidator.Validate(dir.Path);

        Assert.False(result.Ok);
        GameDataCheck failed = Assert.Single(result.Failed);
        Assert.Equal("append.append03.alf.present", failed.Id);
        Assert.Contains("第 3 个 APPEND", result.UserMessage);
    }

    [Fact]
    public void RecordBeyondTheArchiveFailsWithMaxEnd()
    {
        if (!Directory.Exists(RealData))
        {
            return;
        }
        using var dir = FullFixture(includeAppend04: true);
        // APPEND02's records end at 974,975; a 1,000-byte file must be reported as too short.
        using (var stream = new FileStream(Path.Combine(dir.Path, "APPEND02.ALF"), FileMode.Create, FileAccess.Write))
        {
            stream.SetLength(1_000);
        }

        GameDataValidationResult result = GameDataValidator.Validate(dir.Path);

        Assert.False(result.Ok);
        GameDataCheck failed = Assert.Single(result.Failed);
        Assert.Equal("append.append02.index_fits", failed.Id);
        Assert.Contains("974975", failed.Detail);
        Assert.Contains("1000", failed.Detail);
        Assert.Contains("第 2 个 APPEND", result.UserMessage);
    }

    [Fact]
    public void SyntheticAaiWithoutArchiveFailsGenerically()
    {
        using var dir = new TempDir();
        dir.WriteIdentity();
        dir.Write("APPEND07.AAI", AaiCatalog.Build([("$7$SC0000.BIN", 0, 100)], "APPEND07.ALF"));

        GameDataValidationResult result = GameDataValidator.Validate(dir.Path);

        Assert.Contains(result.Failed, c => c.Id == "append.append07.alf.present");
        Assert.Contains("第 7 个 APPEND", GameImportMessages.For("append.append07.alf.present"));
    }

    [Fact]
    public void SyntheticRecordBeyondTheArchiveFailsWithMaxEnd()
    {
        using var dir = new TempDir();
        dir.WriteIdentity();
        dir.Write("APPEND09.AAI", AaiCatalog.Build([("$9$SC0000.BIN", offset: 100, size: 100)], "APPEND09.ALF"));
        dir.WriteSparse("APPEND09.ALF", 50);

        GameDataValidationResult result = GameDataValidator.Validate(dir.Path);

        GameDataCheck failed = Assert.Single(result.Failed, c => c.Id == "append.append09.index_fits");
        Assert.Contains("200", failed.Detail);
        Assert.Contains("50", failed.Detail);
        Assert.Contains("第 9 个 APPEND", GameImportMessages.For(failed.Id));
    }

    private static TempDir FullFixture(bool includeAppend04)
    {
        var dir = new TempDir();
        dir.WriteIdentity();
        File.Copy(Path.Combine(RealData, "SYS4INI.BIN"), Path.Combine(dir.Path, "SYS4INI.BIN"));
        foreach (string aai in new[] { "APPEND01.AAI", "APPEND02.AAI", "APPEND03.AAI", "APPEND04.AAI" })
        {
            if (!includeAppend04 && aai.StartsWith("APPEND04", StringComparison.Ordinal))
            {
                continue;
            }
            File.Copy(Path.Combine(RealData, aai), Path.Combine(dir.Path, aai));
        }
        foreach ((string name, long size) in Packs)
        {
            if (!includeAppend04 && name.StartsWith("APPEND04", StringComparison.Ordinal))
            {
                continue;
            }
            dir.WriteSparse(name, size);
        }
        return dir;
    }

    /// <summary>A throwaway directory that stands in for one game install.</summary>
    private sealed class TempDir : IDisposable
    {
        public TempDir()
        {
            Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "ome-append-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void WriteIdentity()
        {
            byte[] buffer = new byte[GameDataValidator.IdentityBytes];
            (new byte[] { 0x53, 0x59, 0x53, 0x34, 0x34, 0x33, 0x38, 0x20, 0x0b, 0x00, 0x00, 0x00 }).CopyTo(buffer, 0);
            File.WriteAllBytes(System.IO.Path.Combine(Path, "SYSTEM4.BIN"), buffer);
        }

        public void Write(string name, byte[] bytes) => File.WriteAllBytes(System.IO.Path.Combine(Path, name), bytes);

        public void WriteSparse(string name, long size)
        {
            using var stream = new FileStream(System.IO.Path.Combine(Path, name), FileMode.Create, FileAccess.Write,
                FileShare.None, 1, FileOptions.None);
            stream.SetLength(size);
        }

        public void Dispose()
        {
            if (Directory.Exists(Path))
            {
                Directory.Delete(Path, recursive: true);
            }
        }
    }

    /// <summary>Builds a minimal S4AC catalog for a test, with literal-only LZSS (no compression needed).</summary>
    private static class AaiCatalog
    {
        private const int DataOffset = 0x114;

        public static byte[] Build(IReadOnlyList<(string Name, long Offset, long Size)> records, string archive = "APPEND00.ALF")
        {
            var payload = new List<byte>();
            payload.AddRange(BitConverter.GetBytes(1u)); // arc count = 1, little-endian
            byte[] arcName = new byte[256];
            Encoding.ASCII.GetBytes(archive).CopyTo(arcName, 0);
            payload.AddRange(arcName);
            payload.AddRange(BitConverter.GetBytes((uint)records.Count));
            foreach ((string name, long offset, long size) in records)
            {
                byte[] entry = new byte[80];
                Encoding.ASCII.GetBytes(name).CopyTo(entry, 0);
                BinaryPrimitives.WriteUInt32LittleEndian(entry.AsSpan(64), 0);
                BinaryPrimitives.WriteUInt32LittleEndian(entry.AsSpan(68), 0);
                BinaryPrimitives.WriteUInt32LittleEndian(entry.AsSpan(72), (uint)offset);
                BinaryPrimitives.WriteUInt32LittleEndian(entry.AsSpan(76), (uint)size);
                payload.AddRange(entry);
            }

            byte[] stream = LzssLiteral(payload.ToArray());
            byte[] file = new byte[DataOffset + 4 + stream.Length];
            Encoding.ASCII.GetBytes("S4AC438 ").CopyTo(file, 0);
            BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(DataOffset), (uint)stream.Length);
            stream.CopyTo(file, DataOffset + 4);
            return file;
        }

        private static byte[] LzssLiteral(byte[] data)
        {
            var output = new List<byte>(data.Length + data.Length / 8 + 1);
            for (int i = 0; i < data.Length; i += 8)
            {
                int count = Math.Min(8, data.Length - i);
                output.Add((byte)(count == 8 ? 0xFF : (1 << count) - 1));
                for (int j = 0; j < count; j++)
                {
                    output.Add(data[i + j]);
                }
            }
            return output.ToArray();
        }
    }
}
