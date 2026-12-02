using System.Buffers.Binary;
using System.Text;

namespace Ome.Platform.Ios.Tests;

/// <summary>
/// The archive-fallback note must fire only when the archive copy really carries text (#W85). The 87 archive-only
/// scripts of the real data are pure logic (audit #W72: 0 CP932, 0 GBK hits), so counting "missing loose file"
/// alone would tell the user about Japanese text that does not exist.
/// </summary>
public sealed class ArchiveFallbackNoteTests
{
    /// <summary>CP932 bytes of タイトル (title), used as the "real text" operand.</summary>
    private static readonly byte[] Cp932Title = [0x83, 0x5e, 0x83, 0x43, 0x83, 0x67, 0x83, 0x8b];

    [Fact]
    public void ArchiveOnlyScriptWithTextIsReported()
    {
        using var dir = new Fixture();
        dir.WriteIndex(("ARCHONLY.BIN", 0, ScriptWithText()));
        dir.WriteArchive("DATA1.ALF", 0, ScriptWithText());

        GameDataValidationResult result = GameDataValidator.Validate(dir.Path);

        string note = Assert.Single(result.Notes);
        Assert.Contains("1 个脚本没有散文件", note);
        Assert.Contains("汉化没有覆盖", note);
        Assert.Contains("不是导入出错", note);
    }

    [Fact]
    public void ArchiveOnlyLogicScriptIsNotReported()
    {
        using var dir = new Fixture();
        byte[] logicOnly = ScriptWithoutText();
        dir.WriteIndex(("HISTORY.BIN", 0, logicOnly));
        dir.WriteArchive("DATA1.ALF", 0, logicOnly);

        GameDataValidationResult result = GameDataValidator.Validate(dir.Path);

        Assert.Empty(result.Notes);
    }

    [Fact]
    public void LooseScriptIsNeverReportedEvenWhenTheArchiveHasText()
    {
        using var dir = new Fixture();
        dir.WriteIndex(("SC0000.BIN", 0, ScriptWithText()));
        dir.WriteArchive("DATA1.ALF", 0, ScriptWithText());
        File.WriteAllBytes(Path.Combine(dir.Path, "SC0000.BIN"), ScriptWithText());

        GameDataValidationResult result = GameDataValidator.Validate(dir.Path);

        Assert.Empty(result.Notes);
    }

    /// <summary>An S4IC script whose only operand is one inline CP932 string.</summary>
    private static byte[] ScriptWithText()
    {
        var dwords = new List<uint> { 2, 2 };
        var bytes = new List<byte>(Cp932Title);
        bytes.Add(0);
        while (bytes.Count % 4 != 0)
        {
            bytes.Add(0);
        }
        for (int i = 0; i < bytes.Count; i += 4)
        {
            uint x = (uint)(bytes[i] | (bytes[i + 1] << 8) | (bytes[i + 2] << 16) | (bytes[i + 3] << 24));
            dwords.Add(x ^ 0xFFFFFFFFu);
        }
        return Script(dwords);
    }

    /// <summary>An S4IC script with no string operand at all (pure logic, like the real archive-only ones).</summary>
    private static byte[] ScriptWithoutText() => Script(new List<uint> { 0, 0, 0, 0, 0, 0, 0, 0 });

    private static byte[] Script(IReadOnlyList<uint> dwords)
    {
        byte[] file = new byte[0x3C + dwords.Count * 4];
        Encoding.ASCII.GetBytes("SYS4438 ").CopyTo(file, 0);
        file[8] = 0x0b;
        for (int i = 0; i < dwords.Count; i++)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(0x3C + i * 4), dwords[i]);
        }
        return file;
    }

    /// <summary>Identity file + synthetic SYS4INI + DATA1.ALF, enough to reach the note logic.</summary>
    private sealed class Fixture : IDisposable
    {
        private const int IndexSize = 447_630;

        public Fixture()
        {
            Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "ome-note-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
            byte[] identity = new byte[GameDataValidator.IdentityBytes];
            (new byte[] { 0x53, 0x59, 0x53, 0x34, 0x34, 0x33, 0x38, 0x20, 0x0b, 0x00, 0x00, 0x00 }).CopyTo(identity, 0);
            File.WriteAllBytes(System.IO.Path.Combine(Path, "SYSTEM4.BIN"), identity);
        }

        public string Path { get; }

        /// <summary>A six-archive S4IC index whose single record points at DATA1.ALF offset 0.</summary>
        public void WriteIndex((string Name, int ArchiveId, byte[] Script) record)
        {
            var payload = new List<byte>();
            payload.AddRange(BitConverter.GetBytes(6u));
            foreach (string arc in new[] { "DATA1.ALF", "DATA2.ALF", "DATA3.ALF", "DATA4.ALF", "DATA5.ALF", "DATA6.ALF" })
            {
                byte[] name = new byte[256];
                Encoding.ASCII.GetBytes(arc).CopyTo(name, 0);
                payload.AddRange(name);
            }
            payload.AddRange(BitConverter.GetBytes(1u));
            byte[] entry = new byte[80];
            Encoding.ASCII.GetBytes(record.Name).CopyTo(entry, 0);
            BinaryPrimitives.WriteUInt32LittleEndian(entry.AsSpan(64), (uint)record.ArchiveId);
            BinaryPrimitives.WriteUInt32LittleEndian(entry.AsSpan(68), 0);
            BinaryPrimitives.WriteUInt32LittleEndian(entry.AsSpan(72), 0);
            BinaryPrimitives.WriteUInt32LittleEndian(entry.AsSpan(76), (uint)record.Script.Length);
            payload.AddRange(entry);

            byte[] stream = LzssLiteral(payload.ToArray());
            byte[] file = new byte[IndexSize];
            Encoding.ASCII.GetBytes("S4IC438 ").CopyTo(file, 0);
            BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(0x134), (uint)stream.Length);
            stream.CopyTo(file, 0x138);
            File.WriteAllBytes(System.IO.Path.Combine(Path, "SYS4INI.BIN"), file);
        }

        /// <summary>DATA1.ALF at its real size, with the script written at the given offset.</summary>
        public void WriteArchive(string name, long offset, byte[] script)
        {
            long size = name.Equals("DATA1.ALF", StringComparison.OrdinalIgnoreCase) ? 635_742_734 : 1_681_107_129;
            using var stream = new FileStream(System.IO.Path.Combine(Path, name), FileMode.Create, FileAccess.Write,
                FileShare.None, 1, FileOptions.None);
            stream.SetLength(size);
            stream.Seek(offset, SeekOrigin.Begin);
            stream.Write(script);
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

        public void Dispose()
        {
            if (Directory.Exists(Path))
            {
                Directory.Delete(Path, recursive: true);
            }
        }
    }
}
