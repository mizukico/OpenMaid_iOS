using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Ome.Platform.Ios;

/// <summary>
/// Judges whether a directory holds one of the works this port recognises, to the point where an import flow can say
/// "this is the right data" without trusting a file name.
/// </summary>
/// <remarks>
/// <para>
/// The work is identified first, from the exact leading bytes of <c>SYSTEM4.BIN</c> (see <see cref="GameTitles"/>;
/// SYS4438 for 《創刻のアテリアル》, SYS4443 for 《魔導巧殻》). Every later expectation — index signature, index record
/// counts, archive list and archive sizes — then comes from that work's entry, so a second game is accepted by its own
/// bytes instead of being refused by the first game's hard-coded magic. An unknown magic is still a failure: the table
/// is a whitelist, not "any SYS4 header".
/// </para>
/// <para>
/// If the identity file says one work but the index carries another work's signature, the directory mixes two games'
/// data and is refused with a message that names both; nothing is guessed.
/// </para>
/// </remarks>
public static class GameDataValidator
{
    /// <summary>The identity file whose exact size and header decide the work.</summary>
    public const string IdentityFile = "SYSTEM4.BIN";

    /// <summary>The resource index the game reads to locate every asset.</summary>
    public const string IndexFile = "SYS4INI.BIN";

    /// <summary>Bytes the identity check reads: enough for every registered work's magic.</summary>
    private const int IdentityHeadBytes = 12;

    /// <summary>Arterial's identity-file size, kept for fixtures and older callers (each work's size is in
    /// <see cref="GameTitles"/>).</summary>
    public const long IdentityBytes = 14_400;

    /// <summary>Checks one game directory.</summary>
    /// <param name="directory">The directory that holds the flat game files.</param>
    /// <param name="deep">Also compare SHA-256 of the files this release pins (arterial only).</param>
    /// <param name="files">The file access; a test injects a case-sensitive (iOS-like) one, null uses the real file system.</param>
    /// <returns>Every judged item, the work's key, the fingerprint and the user-facing message.</returns>
    public static GameDataValidationResult Validate(string directory, bool deep = false, IGameFileSystem? files = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        string root = Path.GetFullPath(directory);
        // Exact name first, then a unique case-insensitive match opened under its real name: a name the disk wrote in lower
        // case must be readable on iOS without renaming anything.
        var lookup = new GameFileLookup(root, files);

        var checks = new List<GameDataCheck>(41);
        var notes = new List<string>();
        var appendRecords = new Dictionary<string, int>(StringComparer.Ordinal);
        Dictionary<string, string>? hashes = deep ? new Dictionary<string, string>(StringComparer.Ordinal) : null;
        Sys4Catalog? indexCatalog = null;

        bool Add(bool ok, string id, string detail, bool required = true)
        {
            checks.Add(new GameDataCheck(id, ok, detail, required));
            return ok;
        }

        // Resolves one file name through the lookup and records how it was found (fallback or ambiguity) in the notes.
        GameFileMatch Resolve(string name)
        {
            GameFileMatch match = lookup.Find(name);
            if (match.Note is { Length: > 0 } note && !notes.Contains(note))
            {
                notes.Add(note);
            }

            return match;
        }

        // ---- identity: the exact header decides the work, then the exact size
        GameFileMatch identity = Resolve(IdentityFile);
        string identityPath = identity.Path ?? Path.Combine(root, IdentityFile);
        long? identitySize = identity.Found ? FileSize(identityPath) : null;
        byte[] head = identitySize is > 0 ? ReadHead(identityPath, IdentityHeadBytes) : [];
        GameTitle? title = head.Length > 0 ? GameTitles.Detect(head) : null;
        string magicHex = head.Length > 0 ? Convert.ToHexString(head).ToLowerInvariant() : "missing";

        Add(identitySize is not null && title is not null && identitySize == title.System4Bytes,
            "identity.system4.bytes",
            identitySize is { } s
                ? $"{s} 字节（{(title is null ? "未知作品，无法确定期望值" : $"期望 {title.System4Bytes}，{title.DisplayName}")}）"
                : identity.IsAmbiguous ? identity.Note ?? "ambiguous" : "文件不存在");
        Add(title is not null, "identity.system4.magic",
            title is not null
                ? $"头 {Spaced(head)} = {title.DisplayName}（{title.Key}）"
                : $"头 {Spaced(head)} 不属于任何已登记作品（未知作品；已登记：{string.Join("、", GameTitles.All.Select(t => t.Key))}）");
        if (title is null)
        {
            notes.Add("未知作品：SYSTEM4.BIN 的头不匹配任何已登记作品，导入被拒绝；新增作品需在 GameTitles 登记。");
        }

        // ---- expectations from the work's own entry (unknown work falls back to the first entry's archive list)
        GameTitle profile = title ?? GameTitles.All[0];
        IReadOnlyList<string> archives = profile.Archives;

        // ---- index: present, exact size, parses with THIS work's signature, names exactly its archives
        GameFileMatch index = Resolve(IndexFile);
        string indexPath = index.Path ?? Path.Combine(root, IndexFile);
        long? indexSize = index.Found ? FileSize(indexPath) : null;
        if (Add(indexSize is not null, "index.sys4ini.present",
                indexSize is { } n ? $"{n} 字节" : index.IsAmbiguous ? index.Note ?? "ambiguous" : "SYS4INI.BIN 不存在"))
        {
            bool bytesOk = Add(indexSize == profile.IndexBytes, "index.sys4ini.bytes",
                $"{indexSize} 字节（期望 {profile.IndexBytes}，{profile.DisplayName}）");
            try
            {
                indexCatalog = Sys4Catalog.Load(indexPath);
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
            {
                Add(false, "index.sys4ini.parses", $"解析失败：{ex.Message}");
            }

            if (indexCatalog is not null)
            {
                string signature = SignatureOf(indexPath);
                GameTitle? signatureOwner = GameTitles.ByIndexSignature(signature);
                bool sameWork = string.Equals(signature, profile.IndexSignature, StringComparison.Ordinal);
                if (!sameWork)
                {
                    Add(false, "index.sys4ini.parses",
                        $"索引签名 {signature.TrimEnd()} 属于{signatureOwner?.DisplayName ?? "另一作品"}"
                        + $"（{signatureOwner?.Key ?? "未登记"}），但本目录 SYSTEM4.BIN 是{profile.DisplayName}（{profile.Key}）："
                        + "目录混放了两部作品的数据，已拒绝。");
                    notes.Add("混放：SYSTEM4.BIN 与 SYS4INI.BIN 不是同一部作品，导入被拒绝。");
                }
                else if (bytesOk)
                {
                    Add(true, "index.sys4ini.parses",
                        $"签名 {signature.TrimEnd()}，解压后 {indexCatalog.Archives.Count} 个档案名 / {indexCatalog.Records.Count} 条记录");
                    Add(indexCatalog.Archives.SequenceEqual(archives), "index.sys4ini.arcs",
                        $"{string.Join(", ", indexCatalog.Archives)}（期望 {string.Join(", ", archives)}）");
                    Add(indexCatalog.Records.Count == profile.IndexRecords, "index.sys4ini.records",
                        $"{indexCatalog.Records.Count} 条（期望 {profile.IndexRecords}）");
                    Add(indexCatalog.RealRecords.Count == profile.IndexRealEntries, "index.sys4ini.real_entries",
                        $"{indexCatalog.RealRecords.Count} 条具名记录（期望 {profile.IndexRealEntries}），占位符 {indexCatalog.Records.Count - indexCatalog.RealRecords.Count} 条");
                }
            }
        }

        // ---- how many scripts will fall back to an archive copy that really has text (they will show Japanese)
        if (indexCatalog is not null)
        {
            var looseNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string file in Directory.EnumerateFiles(root))
            {
                looseNames.Add(Path.GetFileName(file));
            }

            int withText = 0;
            foreach (Sys4CatalogRecord record in indexCatalog.Records)
            {
                if (record.Name == "@" || !record.Name.EndsWith(".BIN", StringComparison.OrdinalIgnoreCase) ||
                    looseNames.Contains(record.Name) || record.ArchiveId < 0 ||
                    record.ArchiveId >= indexCatalog.Archives.Count)
                {
                    continue;
                }
                string archivePath = Path.Combine(root, indexCatalog.Archives[record.ArchiveId]);
                if (!File.Exists(archivePath))
                {
                    continue;
                }
                byte[] slice = ReadSlice(archivePath, record.Offset, record.Size);
                if (Sys4ScriptStrings.HasDisplayableText(slice))
                {
                    withText++;
                }
            }
            if (withText > 0)
            {
                notes.Add(GameImportMessages.ForArchiveFallback(withText));
            }
        }

        // ---- packs: every archive the index names, exact size, and the index must fit inside them
        var arcSizes = new Dictionary<string, long?>(StringComparer.Ordinal);
        foreach (string arc in archives)
        {
            GameFileMatch packed = Resolve(arc);
            long? got = packed.Found ? FileSize(packed.Path!) : null;
            arcSizes[arc] = got;
            long? expected = profile.ArchiveBytes.TryGetValue(arc, out long bytes) ? bytes : null;
            Add(expected is { } want ? got == want : got is > 0, $"packs.{arc.ToLowerInvariant()}.bytes",
                got is { } b
                    ? (expected is { } w ? $"{b} 字节（期望 {w}）" : $"{b} 字节")
                    : packed.IsAmbiguous ? packed.Note ?? "ambiguous" : "文件不存在");
        }

        if (indexCatalog is { Records.Count: > 0 } && indexCatalog.Archives.SequenceEqual(archives))
        {
            var worst = new Dictionary<string, long>(StringComparer.Ordinal);
            var bad = new List<string>();
            foreach (Sys4CatalogRecord record in indexCatalog.Records)
            {
                if (record.Name == "@")
                {
                    continue;
                }
                if (record.ArchiveId < 0 || record.ArchiveId >= indexCatalog.Archives.Count)
                {
                    bad.Add($"{record.Name}: 档案号越界 {record.ArchiveId}");
                    continue;
                }
                string arc = indexCatalog.Archives[record.ArchiveId];
                long end = record.Offset + record.Size;
                worst[arc] = Math.Max(worst.GetValueOrDefault(arc), end);
                long? have = arcSizes.GetValueOrDefault(arc);
                if (have is { } available && end > available)
                {
                    bad.Add($"{record.Name}: {arc}: 偏移 {record.Offset} + {record.Size} 超过档案 {available} 字节");
                }
            }
            foreach (string arc in indexCatalog.Archives)
            {
                long? have = arcSizes.GetValueOrDefault(arc);
                if (have is > 0)
                {
                    Add(worst.GetValueOrDefault(arc) <= have, $"packs.{arc.ToLowerInvariant()}.index_fits",
                        $"索引最大末端 {worst.GetValueOrDefault(arc)} / 档案 {have}");
                }
            }
            Add(bad.Count == 0, "packs.index_offsets",
                bad.Count == 0 ? "全部记录落在档案范围内" : $"{bad.Count} 条记录越界，例：{string.Join("; ", bad.Take(3))}");
        }

        // ---- append layers: every *.AAI in the root, its equally-named .ALF, and its records inside that ALF
        var rootFiles = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        foreach (string file in Directory.EnumerateFiles(root))
        {
            rootFiles[Path.GetFileName(file)] = new FileInfo(file).Length;
        }
        string[] aaiFiles = rootFiles.Keys
            .Where(n => n.EndsWith(".AAI", StringComparison.OrdinalIgnoreCase))
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        Add(aaiFiles.Length > 0, "append.aai.present",
            aaiFiles.Length > 0
                ? $"{aaiFiles.Length} 个 APPEND 索引：{string.Join(", ", aaiFiles)}"
                : "没有任何 *.AAI：v2.0 追加层索引缺失，追加内容不可用");

        foreach (string aaiFile in aaiFiles)
        {
            string stem = Path.GetFileNameWithoutExtension(aaiFile).ToLowerInvariant();
            string prefix = $"append.{stem}";
            string alfFile = Path.GetFileNameWithoutExtension(aaiFile).ToUpperInvariant() + ".ALF";
            string aaiPath = Path.Combine(root, aaiFile);

            bool alfPresent = rootFiles.ContainsKey(alfFile);
            Add(alfPresent, $"{prefix}.alf.present",
                alfPresent ? alfFile : $"缺 {alfFile}（{aaiFile} 存在，同名的数据文件不在）");

            Sys4Catalog catalog;
            try
            {
                catalog = Sys4Catalog.Load(aaiPath);
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
            {
                Add(false, $"{prefix}.parses", $"解析失败：{ex.Message}");
                continue;
            }

            string aaiSignature = SignatureOf(aaiPath);
            if (!string.Equals(aaiSignature, profile.AaiSignature, StringComparison.Ordinal))
            {
                Add(false, $"{prefix}.parses",
                    $"追加索引签名 {aaiSignature.TrimEnd()} 与{profile.DisplayName}的 {profile.AaiSignature.TrimEnd()} 不符："
                    + "疑似混放另一部作品的数据");
                continue;
            }

            int realCount = catalog.RealRecords.Count;
            appendRecords[aaiFile] = realCount;
            Add(catalog.Archives.Count == 1 && catalog.Archives[0].Equals(alfFile, StringComparison.OrdinalIgnoreCase),
                $"{prefix}.arcs", $"{string.Join(", ", catalog.Archives)}（期望 {alfFile}）");
            Add(realCount > 0, $"{prefix}.records", $"{realCount} 条记录");

            if (alfPresent)
            {
                long alfBytes = rootFiles[alfFile];
                long end = realCount == 0 ? 0 : catalog.RealRecords.Max(r => r.Offset + r.Size);
                Add(end <= alfBytes, $"{prefix}.index_fits", $"索引最大末端 {end} / 档案 {alfBytes}");
            }
        }

        // ---- deep: byte identity against the fingerprints pinned for arterial (other works have none yet)
        if (deep)
        {
            var deepNames = new List<string> { IdentityFile, IndexFile };
            deepNames.AddRange(archives);
            deepNames.AddRange(aaiFiles.Select(a => Path.GetFileNameWithoutExtension(a).ToUpperInvariant() + ".ALF"));
            foreach (string name in deepNames.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                string label = $"deep.{name.ToLowerInvariant().Replace('.', '_')}.sha256";
                GameFileMatch deepMatch = Resolve(name);
                string path = deepMatch.Path ?? Path.Combine(root, name);
                if (!deepMatch.Found || FileSize(path) is null)
                {
                    Add(false, label, deepMatch.IsAmbiguous ? deepMatch.Note! : "文件不存在，无法比对哈希");
                    continue;
                }
                if (title?.Key != GameTitles.Arterial || !DeepHashes.TryGetValue(name, out string? want))
                {
                    notes.Add($"{name} 不在本发布的指纹表里（{title?.Key ?? "未知作品"}），未做哈希比对。");
                    continue;
                }
                string got = Sha256Of(path);
                hashes![name] = got;
                Add(got == want, label, $"{got[..16]}…（期望 {want[..16]}…）");
            }
        }

        var fingerprint = new GameDataFingerprint(
            magicHex,
            identitySize,
            indexSize is null ? null : (int)indexSize.Value,
            indexCatalog?.Signature,
            indexCatalog?.PackedSize,
            indexCatalog?.DecompressedSize,
            indexCatalog?.Archives ?? Array.Empty<string>(),
            indexCatalog?.Records.Count,
            indexCatalog?.RealRecords.Count,
            appendRecords,
            hashes);

        return new GameDataValidationResult(root, checks.All(c => !c.Required || c.Ok), checks, notes, fingerprint,
            title?.Key ?? string.Empty);
    }

    private static readonly Dictionary<string, string> DeepHashes = new(StringComparer.OrdinalIgnoreCase)
    {
        ["SYSTEM4.BIN"] = "9e14182e50704b8464e5cbc66c38303fe236efa3c696af0e04504339caef342e",
        ["SYS4INI.BIN"] = "3b0d7671bf6a0c2b3aebbde4630ae0f143c58e21272202587aa3845491bc0277",
        ["DATA1.ALF"] = "b7a9c2dd255b3f0ee687773964edf522703040bd519b4a9f2cb4797970243ae1",
        ["DATA2.ALF"] = "bf0561915a3a7ad5899a115a1eb03b8daf06e8a7690f5c2b046026110cc00295",
        ["DATA3.ALF"] = "b1cc4f54dca80c3eba50bcb484e2ba3752caf18b20265ac9934c28aa86ae1dd4",
        ["DATA4.ALF"] = "12c07a95c18f416492b164edc3a224f5eba5ac677e1b5bcfadad49ff953477dc",
        ["DATA5.ALF"] = "24790e6baaf63911318d27cbca45c81410cc382934287defbe40b87dfe59be71",
        ["DATA6.ALF"] = "c3596b84d37681bce2c5f1c2d4b5040347a232ebb0735475940775c5e424998d",
        ["APPEND01.ALF"] = "f40cecddc5b9e5a2fefcc94b9e8a97dc58fd9bcfdc39e990cf1f7965136a7b62",
        ["APPEND02.ALF"] = "e2f31064eda381e4e04442517e1af12469c37182146d16354e0cfb4a2b793b02",
        ["APPEND03.ALF"] = "12bf7807b6d5be82881553a0f986303f5e90df0ee8d435abe2e425cbae26e6fa",
        ["APPEND04.ALF"] = "6775e872fa6a4371c66b13ac0a96c1e0791e406e2adbe9b88f57edd83bc847f7",
    };

    private static long? FileSize(string path)
    {
        var info = new FileInfo(path);
        return info.Exists ? info.Length : null;
    }

    private static byte[] ReadHead(string path, int count)
    {
        byte[] buffer = new byte[count];
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        int read = 0;
        while (read < count)
        {
            int n = stream.Read(buffer, read, count - read);
            if (n == 0)
            {
                break;
            }
            read += n;
        }
        return read == count ? buffer : buffer[..read];
    }

    /// <summary>The eight-byte signature a catalog or an index starts with (<c>S4IC438 </c>, <c>S4AC443 </c>).</summary>
    private static string SignatureOf(string path) => Encoding.ASCII.GetString(ReadHead(path, 8));

    /// <summary>Reads one archive slice (a resource), used to see whether an archive-only script carries text.</summary>
    private static byte[] ReadSlice(string path, long offset, long size)
    {
        if (size <= 0 || size > int.MaxValue)
        {
            return Array.Empty<byte>();
        }
        byte[] buffer = new byte[size];
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        stream.Seek(offset, SeekOrigin.Begin);
        int read = 0;
        while (read < buffer.Length)
        {
            int n = stream.Read(buffer, read, buffer.Length - read);
            if (n == 0)
            {
                break;
            }
            read += n;
        }
        return read == buffer.Length ? buffer : buffer[..read];
    }

    private static string Sha256Of(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1 << 20,
            FileOptions.SequentialScan);
        byte[] hash = SHA256.HashData(stream);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private static string Spaced(ReadOnlySpan<byte> bytes) =>
        string.Join(' ', bytes.ToArray().Select(b => b.ToString("X2", CultureInfo.InvariantCulture)));
}
