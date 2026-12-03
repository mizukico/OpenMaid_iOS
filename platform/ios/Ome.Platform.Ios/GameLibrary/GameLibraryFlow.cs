using System;

namespace Ome.Platform.Ios;

/// <summary>What the first screen shows: either the library (some directories exist) or the import guidance.</summary>
public enum LibraryScreenState
{
    /// <summary>No game directory at all: show where the data goes and what it must contain.</summary>
    Guidance,

    /// <summary>At least one directory exists (usable or not): show the list.</summary>
    Library,
}

/// <summary>One screen's worth of state: which branch, the entries, and the guidance text.</summary>
/// <param name="State">Guidance or Library.</param>
/// <param name="Entries">Every directory found, in id order (empty in the Guidance branch).</param>
/// <param name="Guidance">The import guidance text (empty in the Library branch).</param>
public sealed record LibraryScreenModel(LibraryScreenState State, IReadOnlyList<GameLibraryEntry> Entries, string Guidance)
{
    /// <summary>Whether at least one entry can actually be played.</summary>
    public bool HasUsable => Entries.Any(e => e.Ok);
}

/// <summary>
/// The boot → library → launch flow, kept out of the Godot scene so it can be unit-tested on a desktop: decide which
/// screen to show, and turn one selection into a launch result that never silently swallows a failure.
/// </summary>
public static class GameLibraryFlow
{
    /// <summary>The folder a player copies games into, under the app's Documents directory.</summary>
    /// <param name="documentsDirectory">The app's Documents directory.</param>
    /// <returns><c>&lt;documents&gt;/Games</c> — the folder's name is fixed, the game folders inside are not.</returns>
    public static string ImportPath(string documentsDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(documentsDirectory);
        return Path.Combine(Path.GetFullPath(documentsDirectory), GameLibrary.GamesFolderName);
    }

    /// <summary>Scans the games root and decides which screen the app shows.</summary>
    /// <param name="documentsDirectory">The app's Documents directory.</param>
    /// <param name="entries">Overrides the scan (a test supplies entries); <c>null</c> scans.</param>
    /// <returns>The screen model.</returns>
    public static LibraryScreenModel Scan(string documentsDirectory, IReadOnlyList<GameLibraryEntry>? entries = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(documentsDirectory);
        IReadOnlyList<GameLibraryEntry> found = entries ?? GameLibrary.ScanDocuments(documentsDirectory);
        if (found.Count == 0)
        {
            return new LibraryScreenModel(LibraryScreenState.Guidance, found, Guidance(documentsDirectory));
        }
        return new LibraryScreenModel(LibraryScreenState.Library, found, string.Empty);
    }

    /// <summary>
    /// Launches one selected entry, turning every failure mode into a result the screen can show. Exceptions from the
    /// engine entry point are caught only to be reported — never dropped.
    /// </summary>
    /// <param name="entry">The selected entry, or <c>null</c> when nothing is selected.</param>
    /// <param name="launcher">The engine entry point; <c>null</c> means this build has none.</param>
    /// <returns>Started, Failed (with reason/detail), or NotAvailable.</returns>
    public static EngineLaunchResult Launch(GameLibraryEntry? entry, IEngineLauncher? launcher)
    {
        if (entry is null)
        {
            return EngineLaunchResult.Failed("没有选中游戏。");
        }
        if (!entry.Ok)
        {
            string reason = string.IsNullOrWhiteSpace(entry.UserMessage) ? "这个目录不可用。" : entry.UserMessage;
            return EngineLaunchResult.Failed($"「{entry.Id}」不可用：{reason}", entry.FailedChecks.Count > 0 ? entry.FailedChecks[0] : null);
        }
        if (launcher is null)
        {
            // One constant, shared with the shell's yellow state and the launcher's log line (#W111): the same sentence
            // must not exist in three places that can drift apart.
            return EngineLaunchResult.NotAvailable(EngineLaunchText.NotAvailable);
        }

        try
        {
            return launcher.Launch(entry.Directory);
        }
        catch (Exception ex)
        {
            return EngineLaunchResult.Failed($"引擎启动失败：{ex.Message}", ex.GetType().Name);
        }
    }

    /// <summary>The guidance text: where the data goes and how the app recognises it (IMPORT-SPEC wording, folder name free).</summary>
    /// <param name="documentsDirectory">The app's Documents directory.</param>
    /// <returns>Multi-line text for the empty-library screen.</returns>
    public static string Guidance(string documentsDirectory) =>
        "还没有游戏数据。\n"
        + $"把整个游戏文件夹拷到：{ImportPath(documentsDirectory)}/\n"
        + "文件夹名字随意：中文、日文、英文、空格、括号、符号都可以（例如「创刻的脉动」「母爛漫」「My Game (2024)!」）。\n"
        + "不需要按清单挑文件：整包拷进来即可，多出来的 exe / dll / 说明书 / 备份目录都会被忽略。\n"
        + "作品是读 SYSTEM4.BIN 的头判断的：创刻 SYS4438、巧壳 SYS4443。\n"
        + "也可以在外面再套一层文件夹（例如 Games/我的包/创刻/），只要 SYSTEM4.BIN 在下两层之内就能找到。\n"
        + "放好后点「重新扫描」。";
}
