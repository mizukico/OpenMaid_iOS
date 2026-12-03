namespace Ome.Platform.Ios;

/// <summary>
/// The user-facing message an import failure implies. The wording for identity/index/packs follows the last column
/// of the audit's criteria table (<c>DATA-VALIDATION-2026-12-02.md</c> §1); the append layers are worded generically
/// because their number is a property of the release, not of the format. The first required failure picks the
/// message.
/// </summary>
public static class GameImportMessages
{
    /// <summary>Fallback when a failure has no dedicated sentence yet.</summary>
    public const string Unknown = "这份数据不完整或不是本作，请重新获取后再导入。";

    /// <summary>Told to the user when some scripts exist only in the archives: their text will stay Japanese.</summary>
    public const string ArchiveFallbackJapanese =
        "这份数据的散文件不完整，且缺少的脚本在归档里确有正文：这部分内容汉化没有覆盖，会显示日文原文（不是导入出错）。";

    /// <summary>The message for "N archive-only scripts really carry text, so they will render the CP932 original".</summary>
    /// <param name="missingLooseScripts">How many archive-only scripts actually contain inline text.</param>
    /// <returns>The message to show next to the import result.</returns>
    public static string ForArchiveFallback(int missingLooseScripts) =>
        $"{missingLooseScripts} 个脚本没有散文件、但归档里确有正文：这部分内容汉化没有覆盖，会按日文原文显示（不是导入出错）。";

    /// <summary>The message for the first required failure, or an empty string when nothing required failed.</summary>
    /// <param name="failed">Required failures in check order; only the first one is used.</param>
    /// <returns>The message to show the user.</returns>
    public static string For(IReadOnlyList<GameDataCheck> failed)
    {
        ArgumentNullException.ThrowIfNull(failed);
        return failed.Count == 0 ? string.Empty : For(failed[0].Id);
    }

    /// <summary>The message for one check id.</summary>
    /// <param name="checkId">The stable check id, e.g. <c>identity.system4.magic</c>.</param>
    /// <returns>The message to show the user, or <see cref="Unknown"/> for an id without a dedicated sentence.</returns>
    public static string For(string checkId)
    {
        ArgumentNullException.ThrowIfNull(checkId);
        if (checkId.StartsWith("packs.data", StringComparison.Ordinal))
        {
            string[] parts = checkId.Split('.');
            string data = parts.Length > 1 ? parts[1].ToUpperInvariant() : "DATA";
            return checkId.EndsWith(".index_fits", StringComparison.Ordinal)
                ? $"索引与 {data}.ALF 不是同一批：索引指向的位置超出档案。"
                : $"{data}.ALF 大小不符：这一卷缺失、换版或被截断。";
        }
        if (checkId.StartsWith("append.append", StringComparison.Ordinal))
        {
            // append.append01.alf.present → layer 1; append.append12.index_fits → layer 12. Never assume 1..4.
            ReadOnlySpan<char> rest = checkId.AsSpan("append.append".Length);
            int digits = 0;
            while (digits < rest.Length && char.IsAsciiDigit(rest[digits]))
            {
                digits++;
            }
            string layer = digits > 0 && int.TryParse(rest[..digits], out int number)
                ? number.ToString(System.Globalization.CultureInfo.InvariantCulture)
                : "N";
            if (checkId.EndsWith(".alf.present", StringComparison.Ordinal))
            {
                return $"缺第 {layer} 个 APPEND 的数据文件：这一层的索引在，但同名的 .ALF 数据文件不在，追加内容读不出来。";
            }
            if (checkId.EndsWith(".parses", StringComparison.Ordinal))
            {
                return $"第 {layer} 个 APPEND 的索引解不开：文件损坏或不是 S4AC 格式。";
            }
            if (checkId.EndsWith(".arcs", StringComparison.Ordinal))
            {
                return $"第 {layer} 个 APPEND 的索引指向的档案名不对：AAI 与 ALF 被拆散/混装。";
            }
            if (checkId.EndsWith(".records", StringComparison.Ordinal))
            {
                return $"第 {layer} 个 APPEND 的索引里没有可用记录：索引损坏或版本不同。";
            }
            if (checkId.EndsWith(".index_fits", StringComparison.Ordinal))
            {
                return $"第 {layer} 个 APPEND 的索引越界：索引最大末端超过对应数据文件，索引与档案不是同一批。";
            }
            return Unknown;
        }
        if (checkId.StartsWith("deep.", StringComparison.Ordinal))
        {
            return "文件内容与本发布指纹不符：同名同大小但字节不同，需重新获取。";
        }

        return checkId switch
        {
            "identity.system4.present" => "这个文件夹（含下一层）里没有 SYSTEM4.BIN：没读到可识别的游戏头（创刻 SYS4438 / 巧壳 SYS4443）。把整个游戏文件夹原样拷进来即可，名字随意。",
            "identity.system4.bytes" => "SYSTEM4.BIN 大小不对，这份数据不是 v2.00 原版/不是本作。",
            "identity.system4.magic" => "没读到可识别的 SYSTEM4.BIN 头（创刻 SYS4438 / 巧壳 SYS4443）：未知作品，请换数据。",
            "index.sys4ini.present" => "缺 SYS4INI.BIN（资源索引）：只有 ALF 没有索引，游戏无法定位任何资源。",
            "index.sys4ini.bytes" => "SYS4INI.BIN 大小不对：不是本版本，或文件被截断。",
            "index.sys4ini.parses" => "SYS4INI.BIN 解不开：文件损坏或不是 S4IC 格式。",
            "index.sys4ini.arcs" => "索引里的档案清单不对：这不是本作六卷 DATA 的索引。",
            "index.sys4ini.records" => "索引记录数不对：版本不同或索引被改写。",
            "index.sys4ini.real_entries" => "索引条目数不是 21,349：数据版本与本移植基线不一致。",
            "packs.index_offsets" => "索引里有记录指向档案外的位置：索引/档案不配套。",
            "append.aai.present" => "这份数据没有任何 APPEND 层索引（*.AAI）：v2.0 追加内容不可用（基础盘仍可玩，但剧情不完整）。",
            _ => Unknown,
        };
    }
}
