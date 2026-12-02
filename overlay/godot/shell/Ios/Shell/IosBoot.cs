using System;
using System.Collections.Generic;
using System.IO;
using Godot;
using Ome.Platform.Ios;

namespace IosShell;

/// <summary>
/// The iOS shell's first scene: it reports what it found, then either starts the engine or says what is missing.
/// It compiles and runs without the engine (stage 1), so a shell-only build proves the launch path on the phone;
/// the game stage drops the same scene into the staged engine project, where <c>res://Main.tscn</c> exists.
/// </summary>
/// <remarks>
/// The two facts it checks are the two ways a device build looks broken in exactly the same way — a black screen:
/// the engine scene is not in the package (staging/export mistake), or the game data is not in the sandbox
/// (provisioning mistake). It checks the catalog the engine itself looks for (<c>SYS4INI.BIN</c>, case-insensitive,
/// as <c>InstallFileNames</c> does) rather than guessing from the folder name.
/// </remarks>
public partial class IosBoot : Control
{
    /// <summary>The engine's main scene inside the package, put there by the game stage's staging step.</summary>
    private const string EngineScenePath = "res://Main.tscn";

    /// <summary>The file that marks a game install's root; the engine refuses a root without it.</summary>
    private const string CatalogName = "SYS4INI.BIN";

    private Label _status = null!;
    private RichTextLabel _detail = null!;
    private Label _selfCheck = null!;

    public override void _Ready()
    {
        // A 4:3 landscape game: fix this before the engine measures anything.
        DisplayServer.ScreenSetOrientation(DisplayServer.ScreenOrientation.Landscape);
        // The UI font first: every label and button below (and every control created later) must resolve to a font with
        // Chinese glyphs, not to Godot's Latin-only built-in one.
        ShellTheme.Install(this);
        _status = GetNode<Label>("Layout/Status");
        _detail = GetNode<RichTextLabel>("Layout/Detail");
        AddNavigation();
        // The ASCII line that tells "font has no CJK glyphs" apart from "nothing was drawn at all".
        _selfCheck = ShellSelfCheck.Add(this, "boot");

        string[] args = OS.GetCmdlineUserArgs();
        string? gameRoot = ArgumentValue(args, "--game-root");
        bool engineShipped = ResourceLoader.Exists(EngineScenePath);
        bool dataReady = gameRoot is { Length: > 0 } && HasCatalog(gameRoot);
        LibraryScreenModel screen = GameLibraryFlow.Scan(ShellPaths.DocumentsDirectory());
        ShellSelfCheck.Refresh(_selfCheck, "boot",
            $"engine={(engineShipped ? "yes" : "no")} data={(dataReady ? "root" : "none")} games={screen.Entries.Count}");

        if (engineShipped && dataReady)
        {
            StartEngine(gameRoot!);
            return;
        }

        var lines = new List<string>
        {
            $"壳：{ProjectSettings.GetSetting("application/config/name").AsString()}"
                + $"（程序集 {typeof(IosBoot).Assembly.GetName().Name}）",
            $"引擎主场景 {EngineScenePath}：{(engineShipped ? "已包含" : "缺失")}",
            $"游戏数据 --game-root={gameRoot ?? "<未指定>"}："
                + (dataReady ? $"找到 {CatalogName}" : "不可用"),
            $"user:// = {ProjectSettings.GlobalizePath("user://")}",
            "",
        };
        if (!engineShipped)
        {
            _status.Text = Say("壳已启动：这个包还没有引擎", "SHELL OK: this build has no engine");
            lines.Add("这是壳单独导出（阶段 1）的预期结果：包里没有 Main.tscn，也没有引擎程序集。");
            lines.Add("要看引擎：按 GAME-SHELL.md §5 第 2 步导出游戏阶段，壳会自动把 Main.tscn 拉起来。");
        }
        else
        {
            _status.Text = Say("壳已启动：缺少游戏数据", "SHELL OK: engine present, game data missing");
            lines.Add("包里已有引擎，但 --game-root 指向的目录不存在，或其中没有 " + CatalogName + "。");
            lines.Add("iOS 上这份数据由 platform/ios 的运行时放进沙盒并把 --game-root 传进来；壳本身不搬数据。");
            lines.Add("命令行可覆盖：--game-root <含 " + CatalogName + " 的目录>。");
        }
        _detail.Text = string.Join('\n', lines);

        // Boot flow: any directory moves the app on to the library (which says per entry what is wrong); an empty root
        // shows the import guidance here instead of a blank screen. The scan already ran for the self-check line.
        if (screen.State == LibraryScreenState.Library)
        {
            CallDeferred(nameof(OpenLibrary));
            return;
        }
        _status.Text = Say("还没有游戏数据", "SHELL OK: no game data yet (this is normal)");
        _detail.Text = ShellTheme.HasCjk ? screen.Guidance : ShellSelfCheck.AsciiGuidance(ShellPaths.DocumentsDirectory());
        ShellSelfCheck.Refresh(_selfCheck, "boot", $"engine={(engineShipped ? "yes" : "no")} data=guidance games=0");
    }

    /// <summary>The Chinese sentence when the UI font has glyphs, an ASCII one otherwise: a blank screen must not be the
    /// only thing a missing font produces.</summary>
    private static string Say(string chinese, string ascii) => ShellTheme.HasCjk ? chinese : ascii;

    /// <summary>
    /// Two pages the first device build must carry: the game library (what the sandbox holds and whether it can be
    /// played) and the font full-set page (whether the device font covers the game's characters). The engine, when
    /// it starts, hides the whole shell UI, so these never overlap the game.
    /// </summary>
    private void AddNavigation()
    {
        var row = new HBoxContainer { Name = "Navigation" };
        row.AddThemeConstantOverride("separation", 12);
        var library = new Button { Text = "游戏库" };
        library.Pressed += () => GetTree().ChangeSceneToFile("res://GameLibrary.tscn");
        row.AddChild(library);
        // Fonts are a diagnostic, not part of playing: they sit behind 设置/调试, never on the first screen.
        var settings = new Button { Text = "设置/调试" };
        settings.Pressed += () => GetTree().ChangeSceneToFile("res://Settings.tscn");
        row.AddChild(settings);
        GetNode<Control>("Layout").AddChild(row);
    }

    /// <summary>Opens the game library from the deferred call in <see cref="_Ready"/>.</summary>
    private void OpenLibrary() => GetTree().ChangeSceneToFile("res://GameLibrary.tscn");

    /// <summary>Instantiates the engine scene as a child and hides the shell's own UI.</summary>
    /// <param name="gameRoot">The accepted game directory (the engine's <c>--game-root</c>).</param>
    private void StartEngine(string gameRoot)
    {
        PackedScene? scene = GD.Load<PackedScene>(EngineScenePath);
        if (scene == null)
        {
            _status.Text = "引擎主场景无法载入";
            _detail.Text = $"{EngineScenePath} 存在但载入失败：查看 logcat/Console 里的 Godot 错误。";
            return;
        }
        Node engine = scene.Instantiate();
        AddChild(engine);
#if OME_IOS_PLATFORM
        // The runtime registers the diagnostics host; the front end must ask for the capture. In the game stage this
        // file is compiled into the engine assembly (GAME-SHELL.md §5 step 2), so this is the one place that can wire
        // the triggers without patching upstream Main.cs. TryEnable is idempotent, so a build that also applies
        // patches/ios/0002 stays correct.
        if (engine is Main main)
        {
            Ome.Ios.Diagnostics.IosDiagnosticsBootstrap.TryEnable(main);

            // The picture budget follows the work's identity: 《创刻的脉动》 may decode up to 2048×1152 unchanged, while
            // 《魔导巧壳》 ships 2000×2000 pictures, so one constant cannot serve both.
            Ome.Platform.Ios.Media.ImageProfile profile = GameTitleProfile.ApplyRoot(gameRoot);
            GD.Print($"[prologue] picture-profile={profile.Name} max-pixels={profile.MaxPixels} max-edge={profile.MaxLongEdge}");

            // The prologue's six checkpoints: the shell measures the data-side beats and watches the VM's public trace
            // state for the script entry, the picture loads and the first draw.
            main.AddChild(new PrologueWatch(main, gameRoot));
        }
#endif
        GetNode<Control>("Layout").Visible = false;
        GetNode<ColorRect>("Background").Visible = false;
        // The engine draws and handles input from here on; the shell must not eat either.
        MouseFilter = MouseFilterEnum.Ignore;
        SetProcess(false);
        _status.Text = "引擎已启动";
    }

    /// <summary>The value of <c>--flag value</c>, as the engine's own argument reader takes it.</summary>
    private static string? ArgumentValue(string[] args, string flag)
    {
        for (int index = 0; index < args.Length - 1; index++)
            if (args[index] == flag)
                return args[index + 1];
        return null;
    }

    /// <summary>
    /// Whether <paramref name="root"/> holds the install's catalog. iOS file systems match case, and an install a
    /// translation touched can carry <c>SYS4INI.bin</c>, so the lookup ignores case exactly as the engine does.
    /// </summary>
    private static bool HasCatalog(string root)
    {
        if (!Directory.Exists(root)) return false;
        if (File.Exists(Path.Combine(root, CatalogName))) return true;
        try
        {
            foreach (string path in Directory.EnumerateFiles(root))
                if (string.Equals(Path.GetFileName(path), CatalogName, StringComparison.OrdinalIgnoreCase))
                    return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return false;
        }
        return false;
    }
}
