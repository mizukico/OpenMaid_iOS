using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Godot;
using Ome.Platform.Ios;

namespace IosShell;

/// <summary>
/// Body-text preview: decodes one loose script with the layer rule (Loose → GBK) and shows its lines with the file
/// offset, so a device build can prove the prologue really reads Chinese without starting the engine. Missing
/// characters are painted red. The calibration sample — SC0000.BIN at 0x373FC, "被鲜红的远海怀抱着" — is marked with
/// ★ and can be jumped to with one button.
/// </summary>
public partial class PreviewScreen : Control
{
    private const int PageSize = ScriptPreviewBuilder.DefaultPageSize;

    private readonly StringBuilder _text = new();

    private OptionButton _file = null!;
    private Label _header = null!;
    private Label _status = null!;
    private RichTextLabel _body = null!;
    private Button _prev = null!;
    private Button _next = null!;

    private string _currentFile = ScriptPreviewBuilder.KnownFiles[0];
    private string _root = string.Empty;
    private int _skip;

    public override void _Ready()
    {
        ShellUi.Guard(this, "Preview._Ready", () =>
        {
            ShellStatus.Note("page", "Preview");
            BuildLayout();
            ShellUi.AddBackground(this);
            ShellSelfCheck.Add(this, "preview");
            ShellUi.StyleAll(this);
            _root = ShellPaths.GameDataRoot();
            string firstAvailable = ScriptPreviewBuilder.KnownFiles.FirstOrDefault(Exists) ?? _currentFile;
            _currentFile = firstAvailable;
            SelectInDropdown(firstAvailable);
            Load(0);
        });
    }

    private void BuildLayout()
    {
        // The page scrolls as a whole, exactly like the library and settings pages: with the real font metrics the
        // column is taller than a 390-unit screen (the 844x390 gate caught the Layout at 371 units, 17 past the
        // inset), and a container is never allowed to shrink below its children's combined minimum. One scroll for the
        // page, no nested scroll: the body text below grows the column instead of owning a second scroll view.
        VBoxContainer layout = ShellUi.AddScrollingLayout(this);
        layout.AddThemeConstantOverride("separation", 8);

        var bar = new HBoxContainer();
        bar.AddThemeConstantOverride("separation", 12);
        layout.AddChild(bar);
        bar.AddChild(new Label { Text = "正文预览（散文件层 → GBK）", SizeFlagsHorizontal = SizeFlags.ExpandFill });

        _file = new OptionButton();
        foreach (string name in ScriptPreviewBuilder.KnownFiles)
        {
            _file.AddItem(name);
        }
        _file.ItemSelected += index => LoadFrom(ScriptPreviewBuilder.KnownFiles[(int)index], 0);
        bar.AddChild(_file);

        var back = new Button { Text = "返回" };
        back.Pressed += () => GetTree().ChangeSceneToFile("res://Settings.tscn");
        bar.AddChild(back);

        _header = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart };
        layout.AddChild(_header);
        _status = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart };
        layout.AddChild(_status);

        var pager = new HBoxContainer();
        pager.AddThemeConstantOverride("separation", 12);
        layout.AddChild(pager);
        _prev = new Button { Text = "上一页" };
        _prev.Pressed += () => Load(Math.Max(0, _skip - PageSize));
        pager.AddChild(_prev);
        _next = new Button { Text = "下一页" };
        _next.Pressed += () => Load(_skip + PageSize);
        pager.AddChild(_next);
        var locate = new Button { Text = "定位到已知样本（SC0000 0x373FC）" };
        locate.Pressed += LocateKnownSample;
        pager.AddChild(locate);

        // FitContent: the label is exactly as tall as its lines, so the page's scroll (not a second one) reaches them.
        _body = new RichTextLabel
        {
            BbcodeEnabled = true,
            FitContent = true,
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SelectionEnabled = true,
        };
        layout.AddChild(_body);
    }

    private void SelectInDropdown(string name)
    {
        int index = ScriptPreviewBuilder.KnownFiles.ToList().IndexOf(name);
        if (index >= 0)
        {
            _file.Selected = index;
        }
    }

    private void Load(int skip)
    {
        _root = ShellPaths.GameDataRoot();
        // One line, so a run proves the page reads through the same Documents resolution as everything else (and never
        // the .app bundle, which was the v0.2.3 device bug).
        GD.Print($"[preview] root={_root} file={_currentFile}");
        string path = Path.Combine(_root, _currentFile);
        if (!File.Exists(path))
        {
            _header.Text = $"文件：{_currentFile}（{_root}/）";
            _status.Text = $"找不到这个脚本。把游戏文件夹放到：\n{_root}/\n"
                           + "至少需要 SYSTEM4.BIN、SYS4INI.BIN、DATA1~6.ALF、APPEND0N.AAI 与同名 .ALF。";
            _body.Text = string.Empty;
            _prev.Disabled = true;
            _next.Disabled = true;
            return;
        }

        ScriptPreview preview = ScriptPreviewBuilder.Build(path, skip, PageSize);
        _skip = preview.Skip;
        Render(preview);
    }

    private void Render(ScriptPreview preview)
    {
        Font font = ShellFonts.Create();
        _header.Text = $"文件：{preview.File} · 解码层：{LayerName(preview.Layer)} · 抽到 {preview.TotalLines} 条"
                       + $" · 第 {preview.Skip + 1}–{preview.Skip + preview.Lines.Count} 条";
        _status.Text = preview.TotalLines == 0
            ? "这个文件没有可显示的中文正文（可能是纯逻辑脚本，或数据不是汉化版）。"
            : preview.ShowsKnownSample
                ? $"★ 已知样本就在本页：SC0000.BIN 0x{ScriptPreview.KnownOffset:X} →「{ScriptPreview.KnownText}」"
                : $"主字体：{ShellFonts.Describe(font)}（缺字标红）";

        _text.Clear();
        foreach (PreviewLine line in preview.Lines)
        {
            if (line.IsKnownSample)
            {
                _text.Append("[color=#9be29b]★ 已知样本[/color] ");
            }
            _text.Append($"[color=#8a8a8a]0x{line.Offset:X}[/color] ");
            AppendColoredLine(_text, line.Text, font);
            _text.Append('\n');
        }
        _body.Text = _text.ToString();
        _prev.Disabled = preview.Skip <= 0;
        _next.Disabled = !preview.HasMore;
    }

    /// <summary>Appends one line, painting each character the font cannot render in red.</summary>
    private static void AppendColoredLine(StringBuilder target, string text, Font font)
    {
        foreach (char ch in text)
        {
            string glyph = ch == '[' ? "[lb]" : ch.ToString();
            if (char.IsWhiteSpace(ch) || font.HasChar(ch))
            {
                target.Append(glyph);
            }
            else
            {
                target.Append("[color=#ff5555]").Append(glyph).Append("[/color]");
            }
        }
    }

    private static string LayerName(Sys4TextLayer layer) =>
        layer == Sys4TextLayer.Loose ? "Loose（GBK 汉化层）" : "Archive（CP932 原版）";

    private void LoadFrom(string name, int skip)
    {
        _currentFile = name;
        Load(skip);
    }

    /// <summary>Jumps to the page holding the calibration sample.</summary>
    private void LocateKnownSample()
    {
        string path = Path.Combine(_root, ScriptPreview.KnownFile);
        if (!File.Exists(path))
        {
            _status.Text = $"没有 {ScriptPreview.KnownFile}，无法定位已知样本。";
            return;
        }

        ScriptPreview all = ScriptPreviewBuilder.Build(path, 0, int.MaxValue);
        int index = all.Lines.ToList().FindIndex(l => l.IsKnownSample);
        _currentFile = ScriptPreview.KnownFile;
        SelectInDropdown(_currentFile);
        Load(index < 0 ? 0 : index / PageSize * PageSize);
    }

    private bool Exists(string name) => File.Exists(Path.Combine(_root, name));
}
