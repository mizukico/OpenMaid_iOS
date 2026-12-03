using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading;

namespace Ome.Platform.Ios;

/// <summary>
/// Decides whether a folder can be imported, and does the copy: validate with the same 38 checks the library uses,
/// check the free space, copy into a hidden staging folder, re-validate the copy, then rename it into place in one step.
/// </summary>
/// <remarks>
/// <para>
/// <b>Never half-imported.</b> Files are copied to <c>&lt;games&gt;/.importing-&lt;key&gt;</c> and only a complete, verified
/// copy is renamed to <c>&lt;games&gt;/&lt;key&gt;</c>; a rename inside one volume is the atomic step, so a library scan
/// can never see a partial install. An interrupted attempt keeps its staging folder (finished files are reused on the
/// next try), and the library ignores <c>.importing-*</c> directories because the scan only looks at the ones it
/// validates — and a staging folder is never renamed unless it passes.
/// </para>
/// <para>
/// <b>Existing installs are refused, not overwritten.</b> Re-importing into a directory that already holds a work would
/// destroy a working install if the new data turned out to be worse; the message tells the player to delete the old
/// directory first. That is the one policy decision here, and it is deliberate.
/// </para>
/// <para>
/// The file operations sit behind <see cref="IGameImportFileSystem"/> so every branch — bad data, no room, interruption,
/// resume, success, existing target — is exercised on a development host without touching a real 5 GiB folder.
/// </para>
/// </remarks>
public static class GameImportPlanner
{
    /// <summary>Free space kept beyond the data itself: 256 MiB.</summary>
    public const long SpaceMarginBytes = 256L * 1024 * 1024;

    /// <summary>Validates, sizes and space-checks a folder, returning a plan to run or a rejection to show.</summary>
    /// <param name="sourceDirectory">The folder the user picked (read-only).</param>
    /// <param name="gamesRoot">The app's <c>Documents/Games</c>.</param>
    /// <param name="fileSystem">Where the checks read; a test injects a fake.</param>
    /// <param name="validate">The data validator; defaults to <see cref="GameDataValidator.Validate(string, bool, IGameFileSystem?)"/>.</param>
    /// <returns>Ready with a plan, or Rejected with the sentence to show.</returns>
    public static GameImportResult Plan(
        string sourceDirectory,
        string gamesRoot,
        IGameImportFileSystem fileSystem,
        Func<string, GameDataValidationResult>? validate = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(gamesRoot);
        ArgumentNullException.ThrowIfNull(fileSystem);
        validate ??= path => GameDataValidator.Validate(path);

        string source = Path.GetFullPath(sourceDirectory);
        string games = Path.GetFullPath(gamesRoot);
        if (!fileSystem.DirectoryExists(source))
        {
            return GameImportResult.Rejected("所选文件夹不存在。", "source.missing");
        }

        if (fileSystem.EnumerateDirectories(source).Count > 0)
        {
            return GameImportResult.Rejected(
                "所选文件夹里还有子目录：导入要求把文件平铺在同一个文件夹里（不要多套一层目录）。", "source.nested");
        }

        GameDataValidationResult validation = validate(source);
        if (!validation.Ok)
        {
            string message = string.IsNullOrWhiteSpace(validation.UserMessage)
                ? GameImportMessages.Unknown
                : validation.UserMessage;
            return GameImportResult.Rejected(message, validation.FirstFailedId);
        }

        string titleKey = validation.TitleKey;
        if (string.IsNullOrWhiteSpace(titleKey))
        {
            return GameImportResult.Rejected(GameImportMessages.Unknown, "identity.unknown");
        }

        GameTitle? title = GameTitles.ByKey(titleKey);
        string display = title is null || string.IsNullOrWhiteSpace(title.DisplayName) ? titleKey : title.DisplayName;
        string target = Path.Combine(games, titleKey);
        if (fileSystem.DirectoryExists(target))
        {
            return GameImportResult.Rejected(
                $"「{display}」已经导入过了（{target}）。要重新导入，请先在文件 App 里删掉这个目录再试——导入不会覆盖现有数据。",
                "target.exists");
        }

        var files = new List<GameImportFile>();
        long total = 0;
        foreach (string file in fileSystem.EnumerateFiles(source))
        {
            long length = fileSystem.FileLength(file);
            files.Add(new GameImportFile(Path.GetFileName(file), length));
            total += length;
        }

        if (files.Count == 0)
        {
            return GameImportResult.Rejected("所选文件夹里没有文件。", "source.empty");
        }

        fileSystem.CreateDirectory(games);
        long free = fileSystem.GetAvailableFreeSpace(games);
        string staging = Path.Combine(games, ".importing-" + titleKey);
        var plan = new GameImportPlan(source, target, staging, titleKey, display, files, total, free);
        if (free < plan.RequiredBytes)
        {
            return GameImportResult.Rejected(
                $"空间不够：这份数据 {FormatGiB(total)}，另需 {FormatGiB(SpaceMarginBytes)} 余量，共 {FormatGiB(plan.RequiredBytes)}；"
                + $"设备只剩 {FormatGiB(free)}。", $"space.free={free}");
        }

        return new GameImportResult(
            GameImportOutcome.Ready,
            $"可以导入：{display}，{files.Count} 个文件，{FormatGiB(total)}。", plan);
    }

    /// <summary>A byte count as GiB with two decimals, for the messages (and the tests).</summary>
    /// <param name="bytes">The count.</param>
    /// <returns>e.g. <c>5.08 GiB</c>.</returns>
    public static string FormatGiB(long bytes) =>
        (bytes / (1024.0 * 1024.0 * 1024.0)).ToString("0.00", CultureInfo.InvariantCulture) + " GiB";
}

/// <summary>Carries out one import plan: copy into staging, verify the copy, rename into place.</summary>
public static class GameImporter
{
    /// <summary>Runs a plan; interruption and I/O failures keep the staging folder and return <see cref="GameImportOutcome.Interrupted"/>.</summary>
    /// <param name="plan">What to copy, from <see cref="GameImportPlanner.Plan"/>.</param>
    /// <param name="fileSystem">Where the copy goes; a test injects a fake.</param>
    /// <param name="progress">Receives per-file and per-chunk progress (5 GiB takes a while — the screen must move).</param>
    /// <param name="cancellation">Cancels the copy; the staging folder stays and the attempt can be retried.</param>
    /// <param name="verify">Validates the finished staging folder; defaults to the same 38 checks.</param>
    /// <returns>Completed, or Interrupted (with the plan, so a retry reuses it).</returns>
    public static GameImportResult Run(
        GameImportPlan plan,
        IGameImportFileSystem fileSystem,
        IProgress<GameImportProgress>? progress = null,
        CancellationToken cancellation = default,
        Func<string, GameDataValidationResult>? verify = null)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(fileSystem);
        verify ??= path => GameDataValidator.Validate(path);

        try
        {
            fileSystem.CreateDirectory(plan.Staging);
            long copied = 0;
            int done = 0;
            foreach (GameImportFile file in plan.Files)
            {
                cancellation.ThrowIfCancellationRequested();
                string staged = Path.Combine(plan.Staging, file.Name);
                if (fileSystem.FileExists(staged) && fileSystem.FileLength(staged) == file.Length)
                {
                    // A finished file from an earlier interrupted attempt: keep it, do not copy 5 GiB again.
                    copied += file.Length;
                    done++;
                    progress?.Report(new GameImportProgress(done, plan.Files.Count, file.Name, copied, plan.TotalBytes));
                    continue;
                }

                string name = file.Name;
                string source = Path.Combine(plan.Source, file.Name);
                int finishedBeforeFile = done;
                fileSystem.CopyFile(source, staged, chunk =>
                {
                    copied += chunk;
                    progress?.Report(new GameImportProgress(finishedBeforeFile, plan.Files.Count, name, copied, plan.TotalBytes));
                }, cancellation);
                done++;
                progress?.Report(new GameImportProgress(done, plan.Files.Count, name, copied, plan.TotalBytes));
            }

            // The copy must pass the same checks the source did: a truncated file would otherwise be renamed into place
            // and then look like an installed game that fails to load.
            GameDataValidationResult verification = verify(plan.Staging);
            if (!verification.Ok)
            {
                string message = string.IsNullOrWhiteSpace(verification.UserMessage)
                    ? GameImportMessages.Unknown
                    : verification.UserMessage;
                return GameImportResult.Interrupted($"复制后的数据校验不通过：{message}", plan, verification.FirstFailedId);
            }

            fileSystem.MoveDirectory(plan.Staging, plan.Target);
            return GameImportResult.Completed(plan);
        }
        catch (OperationCanceledException)
        {
            return GameImportResult.Interrupted(
                "导入已取消：已复制的部分保留在临时目录里，点「重试」会从断点继续。", plan, "cancelled");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return GameImportResult.Interrupted(
                $"复制中断（{error.GetType().Name}）：已复制的部分保留在临时目录里，可以重试。", plan, error.GetType().Name);
        }
    }

    /// <summary>Deletes a staging folder left by an abandoned attempt (the player asked to start over).</summary>
    /// <param name="plan">The plan whose staging folder to remove.</param>
    /// <param name="fileSystem">Where the folder is.</param>
    /// <returns>Whether anything was removed.</returns>
    public static bool DiscardStaging(GameImportPlan plan, IGameImportFileSystem fileSystem)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(fileSystem);
        if (!fileSystem.DirectoryExists(plan.Staging))
        {
            return false;
        }

        fileSystem.DeleteDirectory(plan.Staging);
        return true;
    }
}
