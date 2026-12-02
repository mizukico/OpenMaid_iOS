using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Godot;
using Ome.Platform.Ios;

namespace IosShell;

/// <summary>
/// Renders every character the game uses (the 3,656-character set), so one glance shows whether the device font
/// covers it. Missing characters are drawn in red with their count and the first 50 listed, never as blank space —
/// a blank would look like a rendering bug instead of a missing glyph.
/// </summary>
/// <remarks>
/// The character set is data, not source: it comes from the game corpus (<c>internal/docs/ios/hanzi-3656.txt</c>),
/// which the build copies next to the binary. Lookup order: <c>--hanzi-list=&lt;path&gt;</c>, then
/// <c>user://hanzi-3656.txt</c>, then <c>res://Assets/hanzi-3656.txt</c>.
/// </remarks>
public partial class FontCoverageScreen : Control
{
    private const int MissingPreview = 50;

    private readonly string[] _fontNames = ["PingFang SC", "Noto Sans SC", "Noto Sans CJK SC", "Noto Sans JP"];

    private Label _header = null!;
    private Label _missing = null!;
    private RichTextLabel _glyphs = null!;

    public override void _Ready()
    {
        BuildLayout();
        Render();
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
        bar.AddChild(new Label { Text = "字体全集渲染（游戏用到的全部汉字）", SizeFlagsHorizontal = SizeFlags.ExpandFill });
        var again = new Button { Text = "重新检测" };
        again.Pressed += Render;
        bar.AddChild(again);
        var back = new Button { Text = "返回" };
        back.Pressed += () => GetTree().ChangeSceneToFile("res://IosBoot.tscn");
        bar.AddChild(back);

        _header = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart };
        layout.AddChild(_header);
        _missing = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart };
        layout.AddChild(_missing);

        var scroll = new ScrollContainer { SizeFlagsVertical = SizeFlags.ExpandFill };
        layout.AddChild(scroll);
        _glyphs = new RichTextLabel
        {
            BbcodeEnabled = true,
            FitContent = true,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SelectionEnabled = true,
        };
        scroll.AddChild(_glyphs);
    }

    private void Render()
    {
        var font = new SystemFont
        {
            FontNames = _fontNames,
            AllowSystemFallback = true,
        };
        string fontName = Describe(font);

        string? listPath = ResolveListPath();
        IReadOnlyList<string> characters;
        if (listPath is null || !File.Exists(listPath))
        {
            _header.Text = $"主字体：{fontName}";
            _missing.Text = "找不到汉字集文件（hanzi-3656.txt）。构建时应把它放到 res://Assets/ 或 user://，"
                            + "也可用 --hanzi-list=<路径> 指定。";
            _glyphs.Text = string.Empty;
            return;
        }

        characters = HanziCoverage.ParseList(File.ReadAllText(listPath, Encoding.UTF8));
        FontCoverageReport report = HanziCoverage.Measure(fontName, characters, ch => font.HasChar(ch));

        _header.Text = $"主字体：{fontName} ｜ 字集：{report.Total} 字 ｜ 缺字：{report.MissingCount} 个"
                       + $"（覆盖 {report.Coverage:P2}）";
        _missing.Text = report.MissingCount == 0
            ? "缺字列表：无 —— 这个字体覆盖了游戏用到的全部汉字。"
            : $"缺字前 {Math.Min(MissingPreview, report.MissingCount)} 个（红字）："
              + string.Join(" ", report.Missing.Take(MissingPreview));
        _glyphs.Text = RenderGlyphs(report, characters, font);
    }

    /// <summary>All characters in reading order; each missing one is red instead of drawn blank.</summary>
    private static string RenderGlyphs(FontCoverageReport report, IReadOnlyList<string> characters, Font font)
    {
        var missing = new HashSet<string>(report.Missing, StringComparer.Ordinal);
        var text = new StringBuilder(characters.Count * 8);
        text.Append($"[color=#9be29b]{Escape($"游戏字集 {report.Total} 字，第 1 页")}[/color]\n\n");
        foreach (string ch in characters)
        {
            if (missing.Contains(ch))
            {
                text.Append("[color=#ff5555]").Append(Escape(ch)).Append("[/color]");
            }
            else
            {
                text.Append(Escape(ch));
            }
        }
        return text.ToString();
    }

    /// <summary>BBCode has no escape for '[', so the one special character is neutralised.</summary>
    private static string Escape(string text) => text.Replace("[", "[lb]", StringComparison.Ordinal);

    private static string Describe(Font font)
    {
        string verbose = font.GetFontName();
        return string.IsNullOrWhiteSpace(verbose) ? "系统默认字体" : verbose;
    }

    private static string? ResolveListPath()
    {
        foreach (string argument in OS.GetCmdlineUserArgs())
        {
            const string flag = "--hanzi-list=";
            if (argument.StartsWith(flag, StringComparison.Ordinal))
            {
                return argument[flag.Length..];
            }
        }
        string user = ProjectSettings.GlobalizePath("user://hanzi-3656.txt");
        if (File.Exists(user))
        {
            return user;
        }
        string bundled = ProjectSettings.GlobalizePath("res://Assets/hanzi-3656.txt");
        return File.Exists(bundled) ? bundled : null;
    }
}
