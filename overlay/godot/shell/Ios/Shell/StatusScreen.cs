using System;
using System.Linq;
using Godot;
using Ome.Platform.Ios;

namespace IosShell;

/// <summary>
/// The status page: one screen the player can screenshot to convey the run's state — version, OS, screen and safe area,
/// bundle id, the sandbox paths, the font that is actually in use, the library scan, the log file with its size, and the
/// last 40 log lines.
/// </summary>
/// <remarks>
/// Deliberately not a redesign: it is one extra page behind Settings/调试, built from the same shell widgets as the rest,
/// scrollable so it also works on a 390-unit-tall screen. It writes nothing per frame: the page refreshes on open and when
/// the player taps 刷新.
/// </remarks>
public partial class StatusScreen : Control
{
    private Label _selfCheck = null!;
    private Label _summary = null!;
    private Label _state = null!;
    private RichTextLabel _body = null!;
    private RichTextLabel _lines = null!;

    public override void _Ready()
    {
        // Evidence before chrome: the gate must learn the run's state even if the page's UI cannot be built, and the log
        // is opened here too when the boot path did not get to it (idempotent). Nothing below is awaited.
        ShellStatus.EnsureStarted(ShellPaths.DocumentsDirectory());
        ShellFacts facts;
        try
        {
            facts = ShellStatus.Facts(this, PagesState());
        }
        catch (Exception error)
        {
            GD.PrintErr($"[status] facts failed: {error.GetType().Name}: {error.Message}");
            GD.Print("[status] ready fields=0");
            GD.Print("[status] summary=unavailable");
            GD.Print("[status] log=unavailable bytes=0");
            return;
        }

        Report(facts);
        ShellUi.Guard(this, "Status._Ready", () => Build(facts));
    }

    /// <summary>The three evidence lines the gate asserts on (and the same values the page shows).</summary>
    /// <param name="facts">The run's facts.</param>
    private static void Report(ShellFacts facts)
    {
        GD.Print($"[status] ready fields={ShellReport.PageLines(facts).Count}");
        GD.Print($"[status] summary={ShellReport.Summary(facts)}");
        GD.Print($"[status] log={facts.LogPath} bytes={facts.LogBytes}");
    }

    private void Build(ShellFacts facts)
    {
        ShellUi.AddBackground(this);
        VBoxContainer layout = ShellUi.AddScrollingLayout(this);
        layout.AddThemeConstantOverride("separation", 8);

        layout.AddChild(ShellUi.Label("状态 / 诊断 [Status]", ShellUi.Ink, 18, wrap: false));
        _selfCheck = ShellSelfCheck.Add(this, "status");

        _summary = ShellUi.Label("", ShellUi.Ok, 14);
        layout.AddChild(_summary);

        // A flow container, not a row: five labelled buttons exceed an 844-unit-wide screen, and a row would make the whole
        // column wider than the viewport (no scrolling reaches that). Wrapping keeps every action reachable.
        var actions = new HFlowContainer();
        actions.AddThemeConstantOverride("h_separation", 8);
        actions.AddThemeConstantOverride("v_separation", 6);
        layout.AddChild(actions);
        actions.AddChild(ShellUi.Button("[Copy summary]", "摘要", CopySummary));
        actions.AddChild(ShellUi.Button("[Copy log path]", "日志路径", CopyLogPath));
        actions.AddChild(ShellUi.Button("[Share log]", "分享", ShareLog));
        actions.AddChild(ShellUi.Button("[Refresh]", "刷新", Refresh));
        actions.AddChild(ShellUi.Button("[Back]", "返回", () => GetTree().ChangeSceneToFile("res://IosBoot.tscn")));

        _state = ShellUi.Label("", ShellUi.Muted, 13);
        layout.AddChild(_state);

        // FitContent would make the label's minimum width follow its longest line (a sandbox path), which then makes the
        // scrolling column wider than the screen — the 844x390 gate caught exactly that. A fixed height with the label's
        // own scroll keeps the column narrow and the long lines reachable.
        _body = new RichTextLabel
        {
            BbcodeEnabled = false,
            FitContent = false,
            SelectionEnabled = true,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            CustomMinimumSize = new Vector2(0, 300),
        };
        _body.AddThemeFontSizeOverride("normal_font_size", 13);
        layout.AddChild(_body);

        layout.AddChild(ShellUi.Label("最近 40 行日志 [last 40 log lines]", ShellUi.Muted, 13, wrap: false));
        _lines = new RichTextLabel
        {
            BbcodeEnabled = false,
            FitContent = false,
            SelectionEnabled = true,
            AutowrapMode = TextServer.AutowrapMode.Off,
            CustomMinimumSize = new Vector2(0, 260),
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
        };
        _lines.AddThemeFontSizeOverride("normal_font_size", 12);
        layout.AddChild(_lines);

        ShellUi.StyleAll(this);
        Show(facts);
    }

    /// <summary>Re-reads the facts and redraws (the [Refresh] button).</summary>
    private void Refresh()
    {
        ShellFacts facts = ShellStatus.Facts(this, PagesState());
        Report(facts);
        Show(facts);
    }

    /// <summary>Renders one set of facts; never gathers on its own.</summary>
    private void Show(ShellFacts facts)
    {
        _summary.Text = ShellReport.Summary(facts);
        _selfCheck.Text = ShellSelfCheck.Line("status", $"games={facts.GamesCount} log={facts.LogBytes}");
        _state.Text = $"日志：{facts.LogPath}（{facts.LogBytes} 字节）";
        _body.Text = string.Join('\n', ShellReport.PageLines(facts));

        string[] tail = ShellStatus.Log?.Tail(40).ToArray() ?? [];
        _lines.Text = tail.Length == 0 ? "(no log lines yet)" : string.Join('\n', tail);
    }

    /// <summary>How many of the shipped pages this package carries, e.g. <c>4/4 ok</c>.</summary>
    private static string PagesState()
    {
        string[] pages = ["GameLibrary", "FontCoverage", "Preview", "Settings"];
        int present = pages.Count(page => ResourceLoader.Exists($"res://{page}.tscn"));
        return $"{present}/{pages.Length} {(present == pages.Length ? "ok" : "missing")}";
    }

    private void CopySummary()
    {
        try
        {
            DisplayServer.ClipboardSet(_summary.Text);
            _state.Text = "摘要已复制到剪贴板。";
        }
        catch (Exception error)
        {
            _state.Text = $"复制失败（{error.GetType().Name}），请截图。";
        }
    }

    private void CopyLogPath()
    {
        try
        {
            DisplayServer.ClipboardSet(ShellStatus.Log?.Path ?? "no log");
            _state.Text = $"日志路径已复制：{ShellStatus.Log?.Path}";
        }
        catch (Exception error)
        {
            _state.Text = $"复制失败（{error.GetType().Name}）：{ShellStatus.Log?.Path}";
        }
    }

    private void ShareLog()
    {
        string path = ShellStatus.Log?.Path ?? string.Empty;
        if (path.Length == 0)
        {
            _state.Text = "还没有日志文件。";
            return;
        }

        try
        {
            OS.ShellOpen("file://" + path);
            _state.Text = $"已请求分享；拿不到时用这个路径：{path}";
        }
        catch (Exception)
        {
            // Not every platform can open a file URL; the path is the fallback and is always shown.
            _state.Text = $"这个平台不支持分享，用这个路径：{path}";
        }
    }
}
