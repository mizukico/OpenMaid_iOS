using System;
using Godot;
using Ome.Platform.Ios;

namespace IosShell;

/// <summary>
/// The settings / debug page, behind the boot screen's "设置/调试" button: the font full-set page lives here, not on
/// the first screen, because it is a diagnostic, not part of playing. Also shows the paths and whether an engine
/// entry point is wired, which is what a device log needs to explain a non-starting build.
/// </summary>
public partial class SettingsScreen : Control
{
    private Label _status = null!;

    public override void _Ready()
    {
        BuildLayout();
        Refresh();
    }

    private void BuildLayout()
    {
        var layout = new VBoxContainer { Name = "Layout" };
        layout.SetAnchorsPreset(LayoutPreset.FullRect);
        layout.AddThemeConstantOverride("separation", 10);
        AddChild(layout);

        var bar = new HBoxContainer();
        bar.AddThemeConstantOverride("separation", 12);
        layout.AddChild(bar);
        bar.AddChild(new Label { Text = "设置 / 调试", SizeFlagsHorizontal = SizeFlags.ExpandFill });
        var back = new Button { Text = "返回" };
        back.Pressed += () => GetTree().ChangeSceneToFile("res://IosBoot.tscn");
        bar.AddChild(back);

        var library = new Button { Text = "游戏库" };
        library.Pressed += () => GetTree().ChangeSceneToFile("res://GameLibrary.tscn");
        layout.AddChild(library);

        var fonts = new Button { Text = "字体全集渲染（诊断）" };
        fonts.Pressed += () => GetTree().ChangeSceneToFile("res://FontCoverage.tscn");
        layout.AddChild(fonts);

        var preview = new Button { Text = "正文预览（散文件 → GBK）" };
        preview.Pressed += () => GetTree().ChangeSceneToFile("res://Preview.tscn");
        layout.AddChild(preview);

        _status = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart };
        layout.AddChild(_status);
    }

    private void Refresh()
    {
        string documents = ShellPaths.DocumentsDirectory();
        string engine = EngineLaunchBridge.Current is null
            ? "未接入（本包只有壳）"
            : $"已注册（{EngineLaunchBridge.Current.GetType().Name}）";
        _status.Text = $"引擎入口：{engine}\n"
                       + $"Documents：{documents}\n"
                       + $"游戏数据应放：{ShellPaths.ImportPath()}/\n"
                       + $"user://：{ProjectSettings.GlobalizePath("user://")}";
    }
}
