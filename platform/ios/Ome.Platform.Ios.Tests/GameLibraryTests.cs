using System.Security.Cryptography;

namespace Ome.Platform.Ios.Tests;

/// <summary>
/// The import contract from the audit (<c>DATA-VALIDATION-2026-12-02.md</c> §1/§4): the real directory passes,
/// the three counter-examples that the audit script catches are caught here with the same ids, and an incomplete
/// directory stays in the library as an explained, unusable entry.
/// </summary>
public sealed class GameLibraryTests
{
    /// <summary>The real 《創刻の脈動》 data used for the pass case, when this machine has it.</summary>
    private static readonly string RealData = Environment.GetEnvironmentVariable("OME_GAME_DATA") ?? @"F:\download\CKDDM";

    /// <summary>Ids and order the reference script emits for a passing directory (structure layer, 41 checks).</summary>
    private static readonly string[] ExpectedCheckIds =
    [
        "identity.system4.bytes",
        "identity.system4.magic",
        "index.sys4ini.present",
        "index.sys4ini.bytes",
        "index.sys4ini.parses",
        "index.sys4ini.arcs",
        "index.sys4ini.records",
        "index.sys4ini.real_entries",
        "packs.data1.alf.bytes",
        "packs.data2.alf.bytes",
        "packs.data3.alf.bytes",
        "packs.data4.alf.bytes",
        "packs.data5.alf.bytes",
        "packs.data6.alf.bytes",
        "packs.data1.alf.index_fits",
        "packs.data2.alf.index_fits",
        "packs.data3.alf.index_fits",
        "packs.data4.alf.index_fits",
        "packs.data5.alf.index_fits",
        "packs.data6.alf.index_fits",
        "packs.index_offsets",
        "append.append01_aai.present",
        "append.append01_aai.arcs",
        "append.append01_aai.records",
        "append.append01_alf.bytes",
        "append.append01_alf.index_fits",
        "append.append02_aai.present",
        "append.append02_aai.arcs",
        "append.append02_aai.records",
        "append.append02_alf.bytes",
        "append.append02_alf.index_fits",
        "append.append03_aai.present",
        "append.append03_aai.arcs",
        "append.append03_aai.records",
        "append.append03_alf.bytes",
        "append.append03_alf.index_fits",
        "append.append04_aai.present",
        "append.append04_aai.arcs",
        "append.append04_aai.records",
        "append.append04_alf.bytes",
        "append.append04_alf.index_fits",
    ];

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
    public void RealDirectoryPassesWithTheReferenceCheckList()
    {
        if (!Directory.Exists(RealData))
        {
            return; // no game data on this machine: CI runs the synthetic cases only
        }

        GameDataValidationResult result = GameDataValidator.Validate(RealData);

        Assert.True(result.Ok, string.Join("; ", result.Failed.Select(c => $"{c.Id}: {c.Detail}")));
        Assert.Equal(ExpectedCheckIds, result.Checks.Select(c => c.Id));
        Assert.Empty(result.Failed);
        Assert.Empty(result.Warnings);
        Assert.Equal("53595334343338200b000000", result.Fingerprint.IdentityMagic);
        Assert.Equal(14_400, result.Fingerprint.System4Bytes);
        Assert.Equal(447_630, result.Fingerprint.Sys4IniBytes);
        Assert.Equal("S4IC", result.Fingerprint.Sys4IniSignature);
        Assert.Equal(21_501, result.Fingerprint.Records);
        Assert.Equal(21_349, result.Fingerprint.RealEntries);
        Assert.Equal(["DATA1.ALF", "DATA2.ALF", "DATA3.ALF", "DATA4.ALF", "DATA5.ALF", "DATA6.ALF"],
            result.Fingerprint.Archives);
        Assert.Equal(888, result.Fingerprint.AppendRecords["APPEND01.AAI"]);
        Assert.Equal(1_767, result.Fingerprint.AppendRecords["APPEND04.AAI"]);
        Assert.Contains(result.Notes, n => n.Contains("87 个脚本只在归档里", StringComparison.Ordinal));
    }

    [Fact]
    public void DirectoryWithOnlyTheIdentityFileFailsOnTheIndexFirst()
    {
        using var dir = new TempGameDirectory();
        dir.WriteIdentity(System4Magic);

        GameDataValidationResult result = GameDataValidator.Validate(dir.Path);

        Assert.False(result.Ok);
        Assert.Equal(
            [
                "index.sys4ini.present",
                "packs.data1.alf.bytes",
                "packs.data2.alf.bytes",
                "packs.data3.alf.bytes",
                "packs.data4.alf.bytes",
                "packs.data5.alf.bytes",
                "packs.data6.alf.bytes",
                "append.append01_aai.present",
                "append.append02_aai.present",
                "append.append03_aai.present",
            ],
            result.Failed.Select(c => c.Id));
        Assert.Equal("index.sys4ini.present", result.FirstFailedId);
        Assert.Equal("缺 SYS4INI.BIN（资源索引）：只有 ALF 没有索引，游戏无法定位任何资源。", result.UserMessage);
        Assert.Equal("53595334343338200b000000", result.Fingerprint.IdentityMagic);
    }

    [Fact]
    public void ArchivesWithoutIndexStillFailOnTheMissingIndex()
    {
        using var dir = new TempGameDirectory();
        dir.WriteIdentity(System4Magic);
        foreach ((string name, long size) in Packs.Where(p => p.Name.StartsWith("DATA", StringComparison.Ordinal)))
        {
            dir.WriteSparse(name, size);
        }

        GameDataValidationResult result = GameDataValidator.Validate(dir.Path);

        Assert.False(result.Ok);
        Assert.Equal(
            [
                "index.sys4ini.present",
                "append.append01_aai.present",
                "append.append02_aai.present",
                "append.append03_aai.present",
            ],
            result.Failed.Select(c => c.Id));
        Assert.Equal("缺 SYS4INI.BIN（资源索引）：只有 ALF 没有索引，游戏无法定位任何资源。", result.UserMessage);
    }

    [Fact]
    public void AnotherAgeWorkFailsOnTheHeaderAlone()
    {
        if (!Directory.Exists(RealData))
        {
            return; // the full fixture needs the real catalogs this machine has
        }

        using var dir = new TempGameDirectory();
        dir.WriteIdentity(System4443Magic);
        File.Copy(Path.Combine(RealData, "SYS4INI.BIN"), Path.Combine(dir.Path, "SYS4INI.BIN"));
        foreach (string aai in new[] { "APPEND01.AAI", "APPEND02.AAI", "APPEND03.AAI", "APPEND04.AAI" })
        {
            File.Copy(Path.Combine(RealData, aai), Path.Combine(dir.Path, aai));
        }
        foreach ((string name, long size) in Packs)
        {
            dir.WriteSparse(name, size);
        }

        GameDataValidationResult result = GameDataValidator.Validate(dir.Path);

        Assert.False(result.Ok);
        Assert.Equal(41, result.Checks.Count);
        GameDataCheck only = Assert.Single(result.Failed);
        Assert.Equal("identity.system4.magic", only.Id);
        Assert.Equal("SYSTEM4.BIN 头不是 SYS4438：若头是 SYS4443，那是《魔导巧壳》，请换数据。", result.UserMessage);
        Assert.Contains(result.Notes, n => n.Contains("头不是 SYS4438", StringComparison.Ordinal));
        Assert.Contains(result.Notes, n => n.Contains("只在归档里", StringComparison.Ordinal));
    }

    [Fact]
    public void LibraryKeepsAnUnusableDirectoryAsAnExplainedEntry()
    {
        string documents = Path.Combine(Path.GetTempPath(), "ome-library-" + Guid.NewGuid().ToString("N"));
        string games = Path.Combine(documents, "Games");
        string arterial = Path.Combine(games, "arterial");
        string unknown = Path.Combine(games, "not-a-game");
        Directory.CreateDirectory(arterial);
        Directory.CreateDirectory(unknown);
        try
        {
            using (var dir = new TempGameDirectory(arterial))
            {
                dir.WriteIdentity(System4Magic);
            }

            IReadOnlyList<GameLibraryEntry> entries = GameLibrary.ScanDocuments(documents);

            Assert.Equal(["arterial", "not-a-game"], entries.Select(e => e.Id));
            Assert.All(entries, e => Assert.False(e.Ok));
            Assert.Equal("index.sys4ini.present", entries[0].FailedChecks[0]);
            Assert.Equal("缺 SYS4INI.BIN（资源索引）：只有 ALF 没有索引，游戏无法定位任何资源。", entries[0].UserMessage);
            Assert.Contains("identity.system4.bytes", entries[1].FailedChecks);
            Assert.Equal("SYSTEM4.BIN 大小不对，这份数据不是 v2.00 原版/不是本作。", entries[1].UserMessage);
            Assert.Equal(Path.Combine(games, "arterial"), entries[0].Directory);
        }
        finally
        {
            Directory.Delete(documents, recursive: true);
        }
    }

    private static readonly byte[] System4Magic =
        [0x53, 0x59, 0x53, 0x34, 0x34, 0x33, 0x38, 0x20, 0x0b, 0x00, 0x00, 0x00];

    private static readonly byte[] System4443Magic =
        [0x53, 0x59, 0x53, 0x34, 0x34, 0x34, 0x33, 0x20, 0x0b, 0x00, 0x00, 0x00];

    /// <summary>A throwaway directory that stands in for one game install.</summary>
    private sealed class TempGameDirectory : IDisposable
    {
        private readonly bool _owned;

        public TempGameDirectory(string? path = null)
        {
            _owned = path is null;
            Path = path ?? System.IO.Path.Combine(System.IO.Path.GetTempPath(), "ome-game-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        /// <summary>Writes a 14,400-byte identity file whose first 12 bytes are the given header.</summary>
        public void WriteIdentity(byte[] magic)
        {
            byte[] buffer = new byte[GameDataValidator.IdentityBytes];
            magic.CopyTo(buffer, 0);
            File.WriteAllBytes(System.IO.Path.Combine(Path, "SYSTEM4.BIN"), buffer);
        }

        /// <summary>Creates a file of exactly <paramref name="size"/> bytes without writing its contents.</summary>
        public void WriteSparse(string name, long size)
        {
            using var stream = new FileStream(System.IO.Path.Combine(Path, name), FileMode.Create, FileAccess.Write,
                FileShare.None, 1, FileOptions.None);
            stream.SetLength(size);
        }

        public void Dispose()
        {
            if (_owned && Directory.Exists(Path))
            {
                Directory.Delete(Path, recursive: true);
            }
        }
    }
}
