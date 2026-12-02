using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Godot;
using Ome.Platform.Ios;

namespace IosShell;

/// <summary>
/// The game library screen: every directory under <c>&lt;Documents&gt;/Games/</c>, whether it can be played, its
/// fingerprint, and — for unusable ones — what exactly is missing. Scanning happens on demand only (the refresh
/// button), never in <c>_Process</c>: the phone must not re-read the data directory while the player is reading.
/// </summary>
public partial class GameLibraryScreen : Control
{
    private const string GamesFolder = "Games";
    private const string ArterialId = "arterial";

    private VBoxContainer _entries = null!;
    private Label _status = null!;
    private string _documentsDirectory = string.Empty;

    public override void _Ready()
    {
        _documentsDirectory = DocumentsDirectory();
        BuildLayout();
        Refresh();
    }

    private void BuildLayout()
    {
        var layout = new VBoxContainer { Name = "Layout" };
        layout.SetAnchorsPreset(LayoutPreset.FullRect);
        layout.AddThemeConstantOverride("separation", 8);
        AddChild(layout);

        var bar = new HBoxContainer();
        bar.AddThemeConstantOverride("separation", 12);
        layout.AddChild(bar);

        bar.AddChild(new Label { Text = "游戏库（OpenMaid iOS）", SizeFlagsHorizontal = SizeFlags.ExpandFill });
        var refresh = new Button { Text = "重新扫描" };
        refresh.Pressed += Refresh;
        bar.AddChild(refresh);
        var back = new Button { Text = "返回" };
        back.Pressed += () => GetTree().ChangeSceneToFile("res://IosBoot.tscn");
        bar.AddChild(back);

        _status = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart };
        layout.AddChild(_status);

        var scroll = new ScrollContainer { SizeFlagsVertical = SizeFlags.ExpandFill };
        layout.AddChild(scroll);
        _entries = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _entries.AddThemeConstantOverride("separation", 10);
        scroll.AddChild(_entries);
    }

    private void Refresh()
    {
        foreach (Node child in _entries.GetChildren())
        {
            _entries.RemoveChild(child);
            child.QueueFree();
        }

        IReadOnlyList<GameLibraryEntry> entries = GameLibrary.ScanDocuments(_documentsDirectory);
        if (entries.Count == 0)
        {
            _status.Text = $"没有找到游戏数据。把导入规格里的文件平铺放到：\n{Path.Combine(_documentsDirectory, GamesFolder, ArterialId)}/";
            return;
        }

        int usable = entries.Count(e => e.Ok);
        _status.Text = $"扫描到 {entries.Count} 个目录，其中 {usable} 个可用"
                       + (usable == 0 ? "。不可用的原因在下面逐条列出。" : "。");
        foreach (GameLibraryEntry entry in entries)
        {
            _entries.AddChild(EntryRow(entry));
        }
    }

    private Control EntryRow(GameLibraryEntry entry)
    {
        var box = new VBoxContainer();
        var header = new HBoxContainer();
        box.AddChild(header);

        string state = entry.Ok ? "可用" : "不可用";
        header.AddChild(new Label
        {
            Text = $"{entry.Id}  ·  {state}",
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
        });

        var open = new Button { Text = "进入", Disabled = !entry.Ok };
        open.Pressed += () => OnEntryActivated(entry);
        header.AddChild(open);

        string fingerprint = entry.Fingerprint.IdentityMagic == "missing"
            ? "指纹：无"
            : $"指纹：{Prefix(entry.Fingerprint.IdentityMagic)} · 索引 {entry.Fingerprint.Records?.ToString() ?? "?"} 条";
        box.AddChild(new Label { Text = fingerprint });

        if (!entry.Ok)
        {
            string reason = string.IsNullOrWhiteSpace(entry.UserMessage) ? "数据不完整" : entry.UserMessage;
            string first = entry.FailedChecks.Count > 0 ? entry.FailedChecks[0] : "?";
            box.AddChild(new Label
            {
                Text = $"原因：{reason}\n判定项：{first}",
                AutowrapMode = TextServer.AutowrapMode.WordSmart,
            });
        }
        else
        {
            box.AddChild(new Label { Text = $"路径：{entry.Directory}", AutowrapMode = TextServer.AutowrapMode.WordSmart });
        }

        box.AddChild(new HSeparator());
        return box;
    }

    /// <summary>Placeholder for "start this game": the engine hand-off comes in a later step.</summary>
    private static void OnEntryActivated(GameLibraryEntry entry)
    {
        GD.Print($"[library] launch requested id={entry.Id} dir={entry.Directory} "
                 + $"fingerprint={entry.Fingerprint.IdentityMagic} records={entry.Fingerprint.Records}");
    }

    private static string Prefix(string value) => value.Length <= 8 ? value : value[..8];

    /// <summary>The app's Documents directory (on iOS this is the sandboxed Documents folder).</summary>
    private static string DocumentsDirectory()
    {
        string documents = OS.GetSystemDir(OS.SystemDir.Documents);
        if (!string.IsNullOrEmpty(documents) && Directory.Exists(documents))
        {
            return documents;
        }
        return ProjectSettings.GlobalizePath("user://");
    }
}
