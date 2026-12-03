using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Godot;
using Ome.Platform.Ios;
using Ome.Platform.Ios.Media;

namespace IosShell;

/// <summary>
/// The game library screen: every directory under <c>&lt;Documents&gt;/Games/</c>, whether it can be played, its
/// fingerprint, and — for unusable ones — what exactly is missing. Scanning happens on demand only (the refresh
/// button), never in <c>_Process</c>: the phone must not re-read the data directory while the player is reading.
/// Selecting a usable entry calls the engine entry point through <see cref="EngineLaunchBridge"/>; its outcome —
/// started, failed with the reason, or no engine in this build — is always shown, never swallowed.
/// </summary>
public partial class GameLibraryScreen : Control
{
    private VBoxContainer _entries = null!;
    private Label _status = null!;
    private Label _launch = null!;
    private Label _selfCheck = null!;
    //: The last scan, so the smoke can run the [Enter] path without a pointer.
    private LibraryScreenModel? _screen;

    public override void _Ready()
    {
        // A page that throws must not take the shell down: the guard covers the page with an ASCII error page instead.
        ShellUi.Guard(this, "GameLibrary._Ready", () =>
        {
            ShellStatus.Note("page", "GameLibrary");
            BuildLayout();
            ShellUi.AddBackground(this);
            // The ASCII self-check goes above the list: it renders even when the Chinese font is missing, and its
            // data= field answers "do I need to put the game data in" without reading anything else.
            _selfCheck = ShellSelfCheck.Add(this, "library");
            ShellUi.StyleAll(this);
            Refresh();
        });
    }

    private void BuildLayout()
    {
        // The page scrolls as a whole: its guidance text is long enough that, with the real font metrics, the column
        // exceeds a 390-unit-tall screen (the 844x390 gate caught it). One scroll for the page, not a nested one.
        VBoxContainer layout = ShellUi.AddScrollingLayout(this);

        var bar = new HBoxContainer();
        bar.AddThemeConstantOverride("separation", 12);
        layout.AddChild(bar);

        bar.AddChild(ShellUi.Label("游戏库 [Games]", ShellUi.Ink, 18, wrap: false));
        var refresh = ShellUi.Button("[Rescan]", "重新扫描", Refresh);
        refresh.SizeFlagsHorizontal = SizeFlags.ShrinkEnd;
        bar.AddChild(refresh);
        bar.AddChild(ShellUi.Button("[Back]", "返回", () => GetTree().ChangeSceneToFile("res://IosBoot.tscn")));

        _status = ShellUi.Label("", ShellUi.Ink);
        layout.AddChild(_status);
        _launch = ShellUi.Label("", ShellUi.Muted);
        layout.AddChild(_launch);

        _entries = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _entries.AddThemeConstantOverride("separation", 10);
        layout.AddChild(_entries);
    }

    private void Refresh()
    {
        foreach (Node child in _entries.GetChildren())
        {
            _entries.RemoveChild(child);
            child.QueueFree();
        }

        LibraryScreenModel screen = GameLibraryFlow.Scan(ShellPaths.DocumentsDirectory());
        _screen = screen;
        // "Can I play?" is "did the engine get packed into this app", not "did something register a launcher": in the
        // single package the engine is instantiated on [Enter], long after this page is drawn (#W228, app-v0.3.5).
        // Printed before the branch below: it is a fact about the package, so it is there with or without game data.
        bool packaged = EngineHandover.EngineShipped;
        string availability = packaged ? "packaged" : EngineLaunchBridge.Current is null ? "missing" : "registered";
        GD.Print($"[library] engine-availability={availability} scene={EngineHandover.EngineScenePath}");
        if (screen.State == LibraryScreenState.Guidance)
        {
            _status.Text = ShellTheme.HasCjk ? "还没有游戏数据" : "SHELL OK: no game data yet (this is normal)";
            _launch.Text = ShellTheme.HasCjk ? screen.Guidance : ShellSelfCheck.AsciiGuidance(ShellPaths.DocumentsDirectory());
            ShellSelfCheck.Refresh(_selfCheck, "library", $"data=guidance games=0 engine={availability}");
            return;
        }

        int usable = screen.Entries.Count(e => e.Ok);
        string engine = packaged
            ? "引擎：已打进本包（进入时启动）"
            : EngineLaunchBridge.Current is null
                ? "引擎：未接入"
                : "引擎：已注册（外部入口）";
        _status.Text = $"扫描到 {screen.Entries.Count} 个目录，其中 {usable} 个可用 · {engine}";
        ShellSelfCheck.Refresh(_selfCheck, "library",
            $"data=library games={screen.Entries.Count} usable={usable} engine={availability}");
        foreach (GameLibraryEntry entry in screen.Entries)
        {
            _entries.AddChild(EntryRow(entry));
        }
    }

    private Control EntryRow(GameLibraryEntry entry)
    {
        // The card fills the column it is in: a card that shrinks to its minimum width is what the phone showed (#W213).
        var box = new VBoxContainer { Name = "Card", SizeFlagsHorizontal = SizeFlags.ExpandFill };
        var header = new HBoxContainer { Name = "Header", SizeFlagsHorizontal = SizeFlags.ExpandFill };
        box.AddChild(header);

        string state = entry.Ok ? "可用" : "不可用";
        Label title = ShellUi.Label($"{GameTitleProfile.DisplayName(entry)}  ·  {entry.Id}  ·  {state}", ShellUi.Ink);
        title.Name = "Title";
        // An autowrapped label reports a minimum width of ~0: without ExpandFill an HBox hands it that zero width, the
        // text wraps one character per line, and the row grows taller than the card — the device's "button on top of
        // the text" in one measurement.
        title.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        header.AddChild(title);
        var open = ShellUi.Button("[Enter]", "进入", () => OnEntryActivated(entry));
        open.Name = "Enter";
        open.Disabled = !entry.Ok;
        // Keep the button at its own size, at the top of the row: an HBox otherwise stretches it to the row's height,
        // which is the tall overlay the phone showed next to the wrapped text.
        open.SizeFlagsHorizontal = SizeFlags.ShrinkEnd;
        open.SizeFlagsVertical = SizeFlags.ShrinkBegin;
        header.AddChild(open);

        string fingerprint = entry.Fingerprint.IdentityMagic == "missing"
            ? "指纹：无"
            : $"指纹：{Prefix(entry.Fingerprint.IdentityMagic)} · 索引 {entry.Fingerprint.Records?.ToString() ?? "?"} 条";
        box.AddChild(Text(fingerprint));

        // A package copied in one folder deeper than the entry: show the relative path so the player can see which
        // subfolder was taken as the game root.
        if (entry.SubPath.Length > 0)
        {
            box.AddChild(Text($"子目录：{entry.SubPath}"));
        }

        // Any note the import produced, e.g. a file found through the case-insensitive fallback. Nothing is renamed.
        foreach (string note in entry.Notes ?? [])
        {
            if (note.Length > 0)
            {
                box.AddChild(Text($"提示：{note}"));
            }
        }

        if (!entry.Ok)
        {
            string reason = string.IsNullOrWhiteSpace(entry.UserMessage) ? "数据不完整" : entry.UserMessage;
            string first = entry.FailedChecks.Count > 0 ? entry.FailedChecks[0] : "?";
            box.AddChild(Text($"原因：{reason}\n判定项：{first}", ShellUi.Warn));
        }
        else
        {
            box.AddChild(Text($"路径：{entry.Directory}"));
        }

        box.AddChild(new HSeparator());
        return box;
    }

    /// <summary>A wrapping card line, named so the layout probe can measure it.</summary>
    private static Label Text(string value, Color? colour = null)
    {
        Label label = ShellUi.Label(value, colour ?? ShellUi.Muted);
        label.Name = "Text";
        return label;
    }

    /// <summary>Selected: call the engine entry point and show exactly what came back.</summary>
    private void OnEntryActivated(GameLibraryEntry entry)
    {
        // The picture budget is chosen by the work's identity before anything decodes a picture (the runtime's
        // ImageBudget.DefaultProfile): 《魔导巧壳》 ships 2000×2000 pictures that arterial's threshold would downscale.
        ImageProfile profile = GameTitleProfile.Apply(entry);
        GD.Print($"[library] picture-profile={profile.Name} title={GameTitleProfile.DisplayName(entry)}");

        // The launcher: in the single package the engine is instantiated right here, on the tap; the bridge only serves a
        // build whose engine is an external entry point (it registers when an engine is already running).
        IEngineLauncher? launcher = EngineHandover.EngineShipped
            ? EngineHandover.Launcher(this)
            : EngineLaunchBridge.Current;
        EngineLaunchResult result = GameLibraryFlow.Launch(entry, launcher);
        _launch.Text = EngineLaunchText.Display(result);
        _launch.Modulate = result.Status switch
        {
            EngineLaunchStatus.Started => new Color(0.6f, 0.95f, 0.6f),
            EngineLaunchStatus.NotAvailable => new Color(1.0f, 0.85f, 0.45f),
            _ => new Color(1.0f, 0.45f, 0.45f),
        };
        GD.Print($"[library] launch id={entry.Id} status={result.Status} message={result.Message} detail={result.Detail}");
    }

    /// <summary>
    /// Runs the <c>[Enter]</c> path for the first usable entry. Headless runs have no finger to tap, so the smoke calls
    /// this and asserts the same log lines the button produces (#W228).
    /// </summary>
    /// <returns>Whether an entry was activated.</returns>
    public bool EnterFirstUsable()
    {
        GameLibraryEntry? entry = _screen?.Entries.FirstOrDefault(e => e.Ok);
        if (entry is null)
        {
            GD.Print("[smoke] enter=none");
            return false;
        }

        GD.Print($"[smoke] enter=activated id={entry.Id} root={entry.Directory}");
        OnEntryActivated(entry);
        return true;
    }

    private static string Prefix(string value) => value.Length <= 8 ? value : value[..8];
}
