using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;

namespace Ome.Platform.Ios;

/// <summary>How an import attempt ended.</summary>
public enum GameImportOutcome
{
    /// <summary>Everything checked out; the plan is ready to run.</summary>
    Ready,

    /// <summary>Refused before copying anything (bad data, no room, target exists).</summary>
    Rejected,

    /// <summary>Copying stopped part-way; the staging folder is kept and the attempt can be retried.</summary>
    Interrupted,

    /// <summary>Every file was copied and the staging folder was renamed into place.</summary>
    Completed,
}

/// <summary>One file an import would copy.</summary>
/// <param name="Name">The file name (the import layout is flat).</param>
/// <param name="Length">Its size in bytes.</param>
public sealed record GameImportFile(string Name, long Length);

/// <summary>What an import will do: where it reads, where it validates into, and how much data it moves.</summary>
/// <param name="Source">The folder the user picked (read-only; never modified).</param>
/// <param name="Target">The final directory: <c>&lt;games&gt;/&lt;titleKey&gt;</c>.</param>
/// <param name="Staging">Where the copy is built: <c>&lt;games&gt;/.importing-&lt;titleKey&gt;</c>.</param>
/// <param name="TitleKey">The work's key (<c>arterial</c>, <c>madou</c>).</param>
/// <param name="DisplayName">The work's display name, for the screen.</param>
/// <param name="Files">Top-level files to copy, in name order.</param>
/// <param name="TotalBytes">Their total size.</param>
/// <param name="FreeBytes">Free space seen at planning time (for the human-readable message).</param>
public sealed record GameImportPlan(
    string Source,
    string Target,
    string Staging,
    string TitleKey,
    string DisplayName,
    IReadOnlyList<GameImportFile> Files,
    long TotalBytes,
    long FreeBytes)
{
    /// <summary>Bytes that must be free for the copy: the data plus the safety margin.</summary>
    public long RequiredBytes => TotalBytes + GameImportPlanner.SpaceMarginBytes;
}

/// <summary>One progress step: which file, how many done, and how many bytes moved.</summary>
/// <param name="FilesCopied">Files finished (including ones kept from an earlier attempt).</param>
/// <param name="FilesTotal">Files in the plan.</param>
/// <param name="FileName">The file being copied now.</param>
/// <param name="BytesCopied">Bytes already in the staging folder.</param>
/// <param name="BytesTotal">The plan's total bytes.</param>
public sealed record GameImportProgress(int FilesCopied, int FilesTotal, string FileName, long BytesCopied, long BytesTotal)
{
    /// <summary>0..1 of the plan's bytes; 1 when the plan is empty.</summary>
    public double Fraction => BytesTotal <= 0 ? 1.0 : Math.Clamp((double)BytesCopied / BytesTotal, 0.0, 1.0);
}

/// <summary>The outcome of planning or running an import: what happened and what to tell the player.</summary>
/// <param name="Outcome">Ready / Rejected / Interrupted / Completed.</param>
/// <param name="Message">One sentence for the screen; never empty.</param>
/// <param name="Plan">The plan, when one was made.</param>
/// <param name="Detail">A machine-readable reason: the failing check id, the numbers, or the exception type.</param>
public sealed record GameImportResult(GameImportOutcome Outcome, string Message, GameImportPlan? Plan = null, string? Detail = null)
{
    /// <summary>Whether the attempt can be retried after fixing the cause.</summary>
    public bool CanRetry => Outcome is GameImportOutcome.Interrupted;

    /// <summary>A refusal.</summary>
    public static GameImportResult Rejected(string message, string? detail = null) =>
        new(GameImportOutcome.Rejected, message, null, detail);

    /// <summary>A stop that kept its staging folder.</summary>
    public static GameImportResult Interrupted(string message, GameImportPlan? plan, string? detail = null) =>
        new(GameImportOutcome.Interrupted, message, plan, detail);

    /// <summary>Success, with the plan that was carried out.</summary>
    public static GameImportResult Completed(GameImportPlan plan) =>
        new(GameImportOutcome.Completed, $"已导入：{plan.DisplayName}（{plan.Files.Count} 个文件）", plan);
}

/// <summary>
/// The file operations an import performs. The copy path is behind this interface so the whole decision — validate,
/// space, copy, rename — can be exercised on a development host with a fake store, including interruption and a disk
/// that fills up, without touching a real game folder.
/// </summary>
public interface IGameImportFileSystem
{
    /// <summary>Whether a directory exists.</summary>
    bool DirectoryExists(string path);

    /// <summary>Whether a file exists.</summary>
    bool FileExists(string path);

    /// <summary>A file's size in bytes.</summary>
    long FileLength(string path);

    /// <summary>Top-level files in a directory (hidden files included: this data has them).</summary>
    IReadOnlyList<string> EnumerateFiles(string path);

    /// <summary>Top-level subdirectories in a directory.</summary>
    IReadOnlyList<string> EnumerateDirectories(string path);

    /// <summary>Free bytes on the volume that holds <paramref name="path"/>.</summary>
    long GetAvailableFreeSpace(string path);

    /// <summary>Creates a directory (and its parents).</summary>
    void CreateDirectory(string path);

    /// <summary>Copies one file, reporting each chunk's bytes and stopping when the token is cancelled.</summary>
    void CopyFile(string source, string target, Action<long>? onBytes, CancellationToken cancellation);

    /// <summary>Deletes a directory tree.</summary>
    void DeleteDirectory(string path);

    /// <summary>Renames a directory; a rename inside one volume is the atomic step that makes an import visible.</summary>
    void MoveDirectory(string source, string target);
}
