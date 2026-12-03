using System;
using System.IO;
using Godot;
using Ome.Platform.Ios;
using Ome.Platform.Ios.Diagnostics;

namespace IosShell;

/// <summary>
/// The settings / debug page, behind the boot screen's "设置/调试" button: the font full-set page lives here, not on
/// the first screen, because it is a diagnostic, not part of playing. Also shows the paths and whether an engine
/// entry point is wired, which is what a device log needs to explain a non-starting build.
/// </summary>
public partial class SettingsScreen : Control
{
    private Label _status = null!;
    private Label _diagnosticsResult = null!;

    public override void _Ready()
    {
        ShellUi.Guard(this, "Settings._Ready", () =>
        {
            ShellStatus.Note("page", "Settings");
            BuildLayout();
            ShellUi.AddBackground(this);
            ShellSelfCheck.Add(this, "settings");
            ShellUi.StyleAll(this);
            Refresh();
        });
    }

    private void BuildLayout()
    {
        VBoxContainer layout = ShellUi.AddScrollingLayout(this);
        layout.AddThemeConstantOverride("separation", 10);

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

        var status = new Button { Text = "状态 / 诊断（截图用） [Status]" };
        status.Pressed += () => GetTree().ChangeSceneToFile("res://Status.tscn");
        layout.AddChild(status);

        // Diagnostics actions (contract §6): capture one frame, and export the zip the user can hand over.
        var diagnostics = new HBoxContainer();
        diagnostics.AddThemeConstantOverride("separation", 12);
        layout.AddChild(diagnostics);
        var capture = new Button { Text = "抓一帧" };
        capture.Pressed += OnCapture;
        diagnostics.AddChild(capture);
        var export = new Button { Text = "导出诊断包" };
        export.Pressed += OnExport;
        diagnostics.AddChild(export);

        _diagnosticsResult = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart };
        layout.AddChild(_diagnosticsResult);

        _status = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart };
        layout.AddChild(_status);
    }

    /// <summary>"抓一帧": asks the engine for one frame; the capture completes after the next draw.</summary>
    private void OnCapture()
    {
        DiagnosticsActionResult result =
            DiagnosticsActionsBridge.RequestCapture("user");
        _diagnosticsResult.Text = result.Message;
        GD.Print($"[diag-ui] capture ok={result.Ok} {result.Message}");
    }

    /// <summary>
    /// "导出诊断包": packs the diagnostics directory and opens the system share sheet when the platform supports it.
    /// When it does not (a shell-only build, or a platform without a share handler), the full zip path is shown and
    /// copied to the clipboard so the user can still take it through the Files app.
    /// </summary>
    private void OnExport()
    {
        DiagnosticsActionResult result = DiagnosticsActionsBridge.Export();
        if (!result.Ok || string.IsNullOrEmpty(result.Path))
        {
            _diagnosticsResult.Text = result.Message;
            GD.Print($"[diag-ui] export ok={result.Ok} {result.Message}");
            return;
        }

        DisplayServer.ClipboardSet(result.Path);
        Error opened = OS.ShellOpen("file://" + result.Path);
        string folder = Path.GetDirectoryName(result.Path) ?? result.Path;
        _diagnosticsResult.Text = opened == Error.Ok
            ? $"{result.Message}\n已交给系统分享面板：{result.Path}"
            : $"{result.Message}\n系统没有弹出分享面板；路径已复制到剪贴板。\n"
              + $"也可以在 Files App 的「我的 iPhone / OpenMaid」里的这个目录取：{folder}/\n完整路径：{result.Path}";
        GD.Print($"[diag-ui] export ok path={result.Path} shell_open={opened}");
    }

    private void Refresh()
    {
        string documents = ShellPaths.DocumentsDirectory();
        // Same rule as the library (#W228): the engine's presence is a fact about this package, not about a bridge that
        // only an already-running engine registers.
        string engine = EngineHandover.EngineShipped
            ? $"已打进本包（{EngineHandover.EngineScenePath}，进入时启动）"
            : EngineLaunchBridge.Current is null
                ? "未接入（本包只有壳）"
                : $"已注册（{EngineLaunchBridge.Current.GetType().Name}）";
        _status.Text = $"引擎入口：{engine}\n"
                       + $"Documents：{documents}\n"
                       + $"游戏数据应放：{ShellPaths.GamesRoot()}/（游戏文件夹名字随意）\n"
                       + $"user://：{ProjectSettings.GlobalizePath("user://")}";
    }
}
