namespace Ome.Platform.Ios;

/// <summary>
/// One game this port recognises: the identity bytes its <c>SYSTEM4.BIN</c> must start with, the index signature, and
/// the archives the index names. The import check is driven by this table, so a second work is recognised by its own
/// bytes instead of being rejected by the first work's hard-coded magic.
/// </summary>
/// <param name="Key">The game id used by the library and the engine (<c>arterial</c>, <c>madou</c>).</param>
/// <param name="DisplayName">What the library screen shows.</param>
/// <param name="System4Magic">The exact leading bytes of <c>SYSTEM4.BIN</c>, version byte included.</param>
/// <param name="System4Bytes">Exact size of <c>SYSTEM4.BIN</c>.</param>
/// <param name="IndexBytes">Exact size of <c>SYS4INI.BIN</c>.</param>
/// <param name="IndexSignature">The index's 8-byte signature, e.g. <c>S4IC438 </c>.</param>
/// <param name="Archives">The archive names the index must list, in order.</param>
/// <param name="IndexRecords">Records in the index including <c>@</c> placeholders.</param>
/// <param name="IndexRealEntries">Records with a real name.</param>
/// <param name="ArchiveBytes">Exact size per archive, including the append archives.</param>
/// <param name="AaiSignature">The append index's 8-byte signature, e.g. <c>S4AC438 </c>.</param>
public sealed record GameTitle(
    string Key,
    string DisplayName,
    byte[] System4Magic,
    long System4Bytes,
    long IndexBytes,
    string IndexSignature,
    IReadOnlyList<string> Archives,
    int IndexRecords,
    int IndexRealEntries,
    IReadOnlyDictionary<string, long> ArchiveBytes,
    string AaiSignature);

/// <summary>
/// The works this port knows, with the identity facts measured from their data (2026-12-02). Adding a work means one
/// entry here and nothing else: the validator, the library and the fingerprint all read this table.
/// </summary>
public static class GameTitles
{
    /// <summary>《創刻のアテリアル》 (SYS4438, v2.00 + APPEND01~04).</summary>
    public const string Arterial = "arterial";

    /// <summary>《魔導巧殻》 (SYS4443, 1.03 + AP01).</summary>
    public const string Madou = "madou";

    private static readonly Dictionary<string, long> ArterialArchives = new(StringComparer.OrdinalIgnoreCase)
    {
        ["DATA1.ALF"] = 635_742_734,
        ["DATA2.ALF"] = 1_681_107_129,
        ["DATA3.ALF"] = 242_701_957,
        ["DATA4.ALF"] = 851_592_429,
        ["DATA5.ALF"] = 608_887_316,
        ["DATA6.ALF"] = 625_964_852,
        ["APPEND01.ALF"] = 113_265_900,
        ["APPEND02.ALF"] = 974_975,
        ["APPEND03.ALF"] = 158_335_749,
        ["APPEND04.ALF"] = 288_089_324,
    };

    private static readonly Dictionary<string, long> MadouArchives = new(StringComparer.OrdinalIgnoreCase)
    {
        ["DATA1.ALF"] = 1_361_143_026,
        ["DATA2.ALF"] = 1_856_064_550,
        ["DATA3.ALF"] = 378_154_361,
        ["DATA4.ALF"] = 1_606_786_050,
        ["DATA5.ALF"] = 839_604_644,
        ["DATA6.ALF"] = 791_716_700,
        ["APPEND01.ALF"] = 61_240_078,
    };

    /// <summary>Every recognised work, longest identity first so detection cannot be shadowed by a shorter magic.</summary>
    public static readonly IReadOnlyList<GameTitle> All =
    [
        new GameTitle(
            Arterial, "创刻的脉动（SYS4438）",
            [0x53, 0x59, 0x53, 0x34, 0x34, 0x33, 0x38, 0x20, 0x0b, 0x00, 0x00, 0x00],
            System4Bytes: 14_400,
            IndexBytes: 447_630,
            IndexSignature: "S4IC438 ",
            Archives: ["DATA1.ALF", "DATA2.ALF", "DATA3.ALF", "DATA4.ALF", "DATA5.ALF", "DATA6.ALF"],
            IndexRecords: 21_501,
            IndexRealEntries: 21_349,
            ArchiveBytes: ArterialArchives,
            AaiSignature: "S4AC438 "),
        new GameTitle(
            Madou, "魔导巧壳（SYS4443）",
            [0x53, 0x59, 0x53, 0x34, 0x34, 0x34, 0x33, 0x20, 0x09],
            System4Bytes: 14_812,
            IndexBytes: 424_025,
            IndexSignature: "S4IC443 ",
            Archives: ["DATA1.ALF", "DATA2.ALF", "DATA3.ALF", "DATA4.ALF", "DATA5.ALF", "DATA6.ALF"],
            IndexRecords: 20_333,
            IndexRealEntries: 19_822,
            ArchiveBytes: MadouArchives,
            AaiSignature: "S4AC443 "),
    ];

    /// <summary>Finds the work whose identity bytes start this <c>SYSTEM4.BIN</c> header, or <c>null</c> when unknown.</summary>
    /// <param name="head">The file's first bytes (12 is enough for every registered work).</param>
    /// <returns>The matching work, or <c>null</c>.</returns>
    public static GameTitle? Detect(ReadOnlySpan<byte> head)
    {
        GameTitle? found = null;
        foreach (GameTitle title in All)
        {
            if (head.Length >= title.System4Magic.Length && head[..title.System4Magic.Length].SequenceEqual(title.System4Magic))
            {
                if (found is null || title.System4Magic.Length > found.System4Magic.Length)
                {
                    found = title;
                }
            }
        }
        return found;
    }

    /// <summary>Looks a work up by its key (the library's game id).</summary>
    /// <param name="key">e.g. <c>arterial</c>.</param>
    /// <returns>The work, or <c>null</c>.</returns>
    public static GameTitle? ByKey(string key) =>
        All.FirstOrDefault(t => string.Equals(t.Key, key, StringComparison.OrdinalIgnoreCase));

    /// <summary>Finds the work whose <c>SYS4INI</c> signature this is, for an index that another work's directory mixes in.</summary>
    /// <param name="signature">e.g. <c>S4IC443 </c>.</param>
    /// <returns>The work, or <c>null</c>.</returns>
    public static GameTitle? ByIndexSignature(string signature) =>
        All.FirstOrDefault(t => string.Equals(t.IndexSignature, signature, StringComparison.OrdinalIgnoreCase));
}
