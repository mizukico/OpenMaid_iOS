using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Godot;
using Ome.Platform.Ios;
using Ome.Platform.Ios.Diagnostics;

namespace IosShell;

/// <summary>
/// The shell's status: one run log on disk, the facts the status page prints, and the one-line summary the player can
/// copy. Everything here is event-driven (start, page change, scan, exception, a button) — there is no per-frame
/// recorder.
/// </summary>
/// <remarks>
/// <para>
/// <b>Why the app logs itself.</b> The player cannot read the device console, so the app writes
/// <c>Documents/OpenMaidLogs/shell-&lt;stamp&gt;.log</c> and shows the path; a screenshot of the status page then carries
/// the version, the device, the paths, the font and the library state, and the log file carries the detail.
/// </para>
/// <para>
/// The formatting itself lives in <see cref="ShellReport"/> (a Godot-free platform type, unit-tested); this class only
/// gathers what Godot knows. A gather that fails degrades to a readable placeholder instead of throwing: the status page
/// is the one page that must always render.
/// </para>
/// </remarks>
internal static class ShellStatus
{
    /// <summary>The project setting a build can stamp the app version into.</summary>
    public const string VersionSetting = "application/config/version";

    /// <summary>The project setting a build can stamp the bundle id into.</summary>
    public const string BundleSetting = "application/config/bundle_identifier";

    private static readonly Regex PlistBundle = new(
        "<key>CFBundleIdentifier</key>\\s*<string>([^<]+)</string>", RegexOptions.CultureInvariant);

    private static ShellLog? _log;

    /// <summary>The run log, or null before <see cref="Start"/>.</summary>
    public static ShellLog? Log => _log;

    /// <summary>
    /// Opens this run's log once and records the startup line. Tries the Documents folder first (the path the status page
    /// prints) and falls back to <c>user://OpenMaidLogs</c> when that folder cannot be created — a log that exists in a
    /// less convenient place beats no log at all.
    /// </summary>
    /// <param name="documentsDirectory">The app's Documents directory.</param>
    /// <param name="now">The start time (the file name's stamp).</param>
    /// <returns>The log, or null when neither folder could be written.</returns>
    public static ShellLog? Start(string documentsDirectory, DateTimeOffset now)
    {
        if (_log is not null)
        {
            return _log;
        }

        var candidates = new List<string> { documentsDirectory };
        try
        {
            candidates.Add(ProjectSettings.GlobalizePath("user://"));
        }
        catch (Exception)
        {
            // No usable user:// path: Documents is the only candidate.
        }

        foreach (string folder in candidates)
        {
            try
            {
                _log = ShellLog.Create(folder, now);
                _log.Append($"[shell] start version={Version()} os={OS.GetVersion()} docs={documentsDirectory}"
                            + $" log-folder={folder}");
                return _log;
            }
            catch (Exception error)
            {
                GD.PushWarning($"[status] cannot write the log under {folder}: {error.GetType().Name}");
            }
        }

        GD.PrintErr("[status] no log file could be created");
        return null;
    }

    /// <summary>Starts the log if it is not open yet (idempotent; the status page calls it too).</summary>
    /// <param name="documentsDirectory">The app's Documents directory.</param>
    public static void EnsureStarted(string documentsDirectory)
    {
        if (_log is null)
        {
            Start(documentsDirectory, DateTimeOffset.Now);
        }
    }

    /// <summary>Appends one event line, if the log is open.</summary>
    /// <param name="area">A short channel name, e.g. <c>page</c> or <c>nav</c>.</param>
    /// <param name="message">The line's text.</param>
    public static void Note(string area, string message) => _log?.Append($"[{area}] {message}");

    /// <summary>The app version: the project setting, or <c>dev</c> when a build did not stamp one.</summary>
    /// <returns>e.g. <c>v0.3.0</c>.</returns>
    public static string Version()
    {
        try
        {
            string value = ProjectSettings.GetSetting(VersionSetting, "dev").AsString();
            return string.IsNullOrWhiteSpace(value) ? "dev" : value;
        }
        catch (Exception)
        {
            return "dev";
        }
    }

    /// <summary>The bundle identifier: the command line, the project setting, or the app's Info.plist.</summary>
    /// <returns>The identifier, or <c>unknown</c>.</returns>
    public static string BundleId()
    {
        try
        {
            foreach (string argument in OS.GetCmdlineUserArgs())
            {
                if (argument.StartsWith("--bundle-id=", StringComparison.Ordinal))
                {
                    return argument["--bundle-id=".Length..];
                }
            }

            string setting = ProjectSettings.GetSetting(BundleSetting, string.Empty).AsString();
            if (!string.IsNullOrWhiteSpace(setting))
            {
                return setting;
            }

            string executable = OS.GetExecutablePath();
            string? directory = Path.GetDirectoryName(executable);
            if (directory is { Length: > 0 })
            {
                string plist = Path.Combine(directory, "Info.plist");
                if (File.Exists(plist))
                {
                    Match match = PlistBundle.Match(File.ReadAllText(plist, Encoding.UTF8));
                    if (match.Success)
                    {
                        return match.Groups[1].Value;
                    }
                }
            }
        }
        catch (Exception error)
        {
            Note("status", $"bundle-id lookup failed: {error.GetType().Name}");
        }

        return "unknown";
    }

    /// <summary>Gathers the facts for the status page and the log.</summary>
    /// <param name="page">A page, for the viewport size and the safe area.</param>
    /// <param name="pagesState">The pages state, e.g. <c>4/4 ok</c>.</param>
    /// <returns>The facts.</returns>
    public static ShellFacts Facts(Control page, string pagesState)
    {
        ArgumentNullException.ThrowIfNull(page);

        string documents = SafeText(() => ShellPaths.DocumentsDirectory());
        string games = SafeText(ShellPaths.GamesRoot);
        IReadOnlyList<string> library = [];
        int count = 0;
        try
        {
            LibraryScreenModel screen = GameLibraryFlow.Scan(documents);
            count = screen.Entries.Count;
            library = screen.Entries.Select(Describe).ToList();
        }
        catch (Exception error)
        {
            library = [$"scan failed: {error.GetType().Name}"];
        }

        // The viewport and display calls are the only ones that can fail outside the engine's control (a node not yet in
        // a tree, a platform without a display): a failed read becomes 0x0 / no insets, never an exception that would
        // take the status page — the one page that must always report — down with it.
        Vector2 logical = Vector2.Zero;
        Vector2I pixel = Vector2I.Zero;
        Vector4 safe = Vector4.Zero;
        try
        {
            logical = page.GetViewportRect().Size;
            pixel = DisplayServer.WindowGetSize();
            if (pixel.X <= 0 || pixel.Y <= 0)
            {
                pixel = DisplayServer.ScreenGetSize();
            }

            safe = ShellSafeArea.Insets(page);
        }
        catch (Exception error)
        {
            GD.PrintErr($"[status] viewport read failed: {error.GetType().Name}: {error.Message}");
        }
        (int covered, int total) = ShellTheme.GlyphCount(ShellTheme.Font);

        return new ShellFacts(
            Version: Version(),
            OsVersion: OsDescription(),
            LogicalSize: $"{logical.X:0}x{logical.Y:0}",
            PixelSize: $"{pixel.X}x{pixel.Y}",
            SafeArea: $"left={safe.X:0.#} top={safe.Y:0.#} right={safe.Z:0.#} bottom={safe.W:0.#}",
            BundleId: BundleId(),
            DocumentsPath: documents,
            GamesPath: games,
            GamesCount: count,
            Library: library,
            FontFamily: ShellTheme.FamilyName,
            FontSource: ShellTheme.Source,
            FontGlyphs: $"{covered}/{total}",
            FontHasCjk: ShellTheme.HasCjk,
            PagesState: pagesState,
            LogPath: _log?.Path ?? "no log",
            LogBytes: _log?.SizeBytes ?? 0);
    }

    /// <summary>The one-line summary for a page.</summary>
    /// <param name="page">A page, for the facts.</param>
    /// <param name="pagesState">The pages state.</param>
    /// <returns>The summary line.</returns>
    public static string Summary(Control page, string pagesState) => ShellReport.Summary(Facts(page, pagesState));

    /// <summary>Writes the facts and the last log lines to the log.</summary>
    /// <param name="page">A page, for the facts.</param>
    /// <param name="pagesState">The pages state.</param>
    public static void WriteReport(Control page, string pagesState)
    {
        if (_log is null)
        {
            return;
        }

        _log.AppendRange(ShellReport.LogLines(Facts(page, pagesState)));
    }

    /// <summary>Records a crash: the facts, the exception and the log path, so the log explains a black screen.</summary>
    /// <param name="page">A page, for the facts.</param>
    /// <param name="where">Where it happened.</param>
    /// <param name="error">The exception.</param>
    public static void RecordFailure(Control page, string where, Exception error)
    {
        if (_log is null)
        {
            return;
        }

        try
        {
            _log.Append($"[fatal] at={where} type={error.GetType().Name} message={error.Message}");
            _log.AppendRange(ShellReport.LogLines(Facts(page, "fatal")));
            string? stack = error.StackTrace;
            if (!string.IsNullOrWhiteSpace(stack))
            {
                foreach (string frame in stack.Split('\n'))
                {
                    _log.Append($"[fatal] {frame.Trim()}");
                }
            }

            _log.Append($"[fatal] log={_log.Path} ({_log.SizeBytes} bytes)");
        }
        catch (Exception secondary)
        {
            GD.PrintErr($"[status] could not record the failure: {secondary.GetType().Name}");
        }
    }

    /// <summary>The OS as a report reads it: <c>iOS 27.2.1</c> on a phone, <c>Windows 10…</c> on a desk.</summary>
    /// <returns>The description, or <c>?</c>.</returns>
    private static string OsDescription()
    {
        string name = SafeText(OS.GetName);
        string version = SafeText(OS.GetVersion);
        return string.IsNullOrWhiteSpace(name) || name == "?" ? version : $"{name} {version}";
    }

    private static string Describe(GameLibraryEntry entry)
    {
        string state = entry.Ok
            ? "可用"
            : "不可用：" + (string.IsNullOrWhiteSpace(entry.UserMessage) ? "数据不完整" : entry.UserMessage);
        string notes = entry.Notes is { Count: > 0 } list ? "；" + string.Join("；", list) : string.Empty;
        return $"{entry.Id} · {state}{notes}";
    }

    private static string SafeText(Func<string> read)
    {
        try
        {
            return read() ?? "?";
        }
        catch (Exception)
        {
            return "?";
        }
    }
}
