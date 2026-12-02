namespace Ome.Platform.Ios;

/// <summary>One judged item of the import check: a stable id, the verdict, a human-readable detail, and whether
/// failing it invalidates the import (required) or only warns (optional).</summary>
/// <param name="Id">Stable check id, identical to <c>tools/audit/validate-game-data.py</c> (e.g.
/// <c>identity.system4.magic</c>).</param>
/// <param name="Ok">Whether the item passed.</param>
/// <param name="Detail">The measured value and the expectation, for logs and the diagnostics bundle.</param>
/// <param name="Required">Required items decide <see cref="GameDataValidationResult.Ok"/>; optional ones only
/// produce a warning.</param>
public sealed record GameDataCheck(string Id, bool Ok, string Detail, bool Required = true);

/// <summary>
/// What the import saw, kept on the library entry so a later version of the data can be told apart from this one
/// without re-reading five gigabytes.
/// </summary>
/// <param name="IdentityMagic">The first 12 bytes of <c>SYSTEM4.BIN</c> as lower-case hex, or <c>missing</c>.</param>
/// <param name="System4Bytes">Size of <c>SYSTEM4.BIN</c>, when present.</param>
/// <param name="Sys4IniBytes">Size of <c>SYS4INI.BIN</c>, when present.</param>
/// <param name="Sys4IniSignature">The catalog signature (<c>S4IC</c>), when it parsed.</param>
/// <param name="PackedSize">Length of the catalog's compressed stream.</param>
/// <param name="DecompressedSize">Length of the decompressed catalog.</param>
/// <param name="Archives">Archive names the catalog mounts.</param>
/// <param name="Records">Records including <c>@</c> placeholders.</param>
/// <param name="RealEntries">Records with a real name.</param>
/// <param name="AppendRecords">Record count per <c>APPEND0N.AAI</c>, for the layers that are present.</param>
/// <param name="Sha256">SHA-256 per file, only when the strict (deep) pass ran.</param>
public sealed record GameDataFingerprint(
    string IdentityMagic,
    long? System4Bytes,
    int? Sys4IniBytes,
    string? Sys4IniSignature,
    int? PackedSize,
    int? DecompressedSize,
    IReadOnlyList<string> Archives,
    int? Records,
    int? RealEntries,
    IReadOnlyDictionary<string, int> AppendRecords,
    IReadOnlyDictionary<string, string>? Sha256)
{
    /// <summary>The fingerprint of a directory nothing could be read from.</summary>
    public static GameDataFingerprint Empty { get; } = new(
        "missing", null, null, null, null, null, Array.Empty<string>(), null, null,
        new Dictionary<string, int>(), null);
}

/// <summary>
/// The verdict of an import check over one game directory: every judged item, the notes, the fingerprint, and the
/// one user-facing message the first failure implies.
/// </summary>
/// <param name="Directory">The directory that was checked (absolute).</param>
/// <param name="Ok">Whether every required item passed.</param>
/// <param name="Checks">Every judged item, in the reference script's order.</param>
/// <param name="Notes">Extra context lines (not verdicts).</param>
/// <param name="Fingerprint">What the import saw, for the library entry.</param>
/// <param name="TitleKey">The recognised work's key (<c>arterial</c>, <c>madou</c>), empty when unknown.</param>
public sealed record GameDataValidationResult(
    string Directory,
    bool Ok,
    IReadOnlyList<GameDataCheck> Checks,
    IReadOnlyList<string> Notes,
    GameDataFingerprint Fingerprint,
    string TitleKey = "")
{
    /// <summary>Required items that failed, in check order. The first one decides the user message.</summary>
    public IReadOnlyList<GameDataCheck> Failed =>
        Checks.Where(c => c.Required && !c.Ok).ToList();

    /// <summary>Optional items that failed (warnings); they do not stop the import.</summary>
    public IReadOnlyList<GameDataCheck> Warnings =>
        Checks.Where(c => !c.Required && !c.Ok).ToList();

    /// <summary>The first failed id, or an empty string when nothing failed.</summary>
    public string FirstFailedId => Failed.Count > 0 ? Failed[0].Id : string.Empty;

    /// <summary>The message to show the user, chosen by the first required failure.</summary>
    public string UserMessage => GameImportMessages.For(Failed);
}
