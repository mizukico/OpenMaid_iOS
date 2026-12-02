namespace Ome.Platform.Ios;

/// <summary>
/// The user-facing message an import failure implies. The wording is the last column of the audit's criteria
/// table (<c>DATA-VALIDATION-2026-12-02.md</c> §1), so the app and the audit script say the same thing; the first
/// required failure picks the message.
/// </summary>
public static class GameImportMessages
{
    /// <summary>Fallback when a failure has no dedicated sentence yet.</summary>
    public const string Unknown = "这份数据不完整或不是本作，请重新获取后再导入。";

    /// <summary>Told to the user when some scripts exist only in the archives: their text will stay Japanese.</summary>
    public const string ArchiveFallbackJapanese =
        "这份数据的散文件不完整：缺失的脚本会从归档读取原文，相关对话将显示日文（不是中文汉化）。";

    /// <summary>The message for "N scripts have no loose file, so they will render the CP932 original".</summary>
    /// <param name="missingLooseScripts">How many script records the archives hold but the game root does not.</param>
    /// <returns>The message to show next to the import result.</returns>
    public static string ForArchiveFallback(int missingLooseScripts) =>
        $"{missingLooseScripts} 个脚本只在归档里（无散文件）：这些脚本的正文会显示日文原文，不是中文。";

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
            // append.append01_aai.* / append.append01_alf.* — the layer number is the two digits after "append".
            string layer = checkId.Length >= 15 ? checkId[7..9] : "NN";
            if (checkId.EndsWith("aai.absent", StringComparison.Ordinal))
            {
                return "缺 APPEND04（v2.0 第四层）：`$4$` 内容不可用，主线可玩但内容不全。";
            }
            if (checkId.EndsWith("aai.present", StringComparison.Ordinal))
            {
                return $"缺 APPEND{layer} 索引：v2.0 追加内容不可用（基础盘仍可玩，但剧情不完整）。";
            }
            if (checkId.EndsWith("aai.arcs", StringComparison.Ordinal))
            {
                return "AAI 指向的档案名不对：AAI 与 ALF 被拆散/混装。";
            }
            if (checkId.EndsWith("aai.records", StringComparison.Ordinal))
            {
                return $"APPEND{layer} 记录数不是 888/57/996：版本不同或 AAI 损坏。";
            }
            if (checkId.EndsWith("alf.bytes", StringComparison.Ordinal))
            {
                return $"APPEND{layer}.ALF 大小不符：该层内容不完整。";
            }
            if (checkId.EndsWith("alf.index_fits", StringComparison.Ordinal))
            {
                return $"APPEND{layer} 索引越界：索引与档案不是同一批。";
            }
            return Unknown;
        }
        if (checkId.StartsWith("deep.", StringComparison.Ordinal))
        {
            return "文件内容与本发布指纹不符：同名同大小但字节不同，需重新获取。";
        }

        return checkId switch
        {
            "identity.system4.bytes" => "SYSTEM4.BIN 大小不对，这份数据不是 v2.00 原版/不是本作。",
            "identity.system4.magic" => "SYSTEM4.BIN 头不是 SYS4438：若头是 SYS4443，那是《魔导巧壳》，请换数据。",
            "index.sys4ini.present" => "缺 SYS4INI.BIN（资源索引）：只有 ALF 没有索引，游戏无法定位任何资源。",
            "index.sys4ini.bytes" => "SYS4INI.BIN 大小不对：不是本版本，或文件被截断。",
            "index.sys4ini.parses" => "SYS4INI.BIN 解不开：文件损坏或不是 S4IC 格式。",
            "index.sys4ini.arcs" => "索引里的档案清单不对：这不是本作六卷 DATA 的索引。",
            "index.sys4ini.records" => "索引记录数不对：版本不同或索引被改写。",
            "index.sys4ini.real_entries" => "索引条目数不是 21,349：数据版本与本移植基线不一致。",
            "packs.index_offsets" => "索引里有记录指向档案外的位置：索引/档案不配套。",
            _ => Unknown,
        };
    }
}
