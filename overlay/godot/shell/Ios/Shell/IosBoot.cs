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
/// <para>
/// <b>Built in code, not in the scene file.</b> The page used to read its labels out of <c>IosBoot.tscn</c>; a scene whose
/// node names drift (or that fails to load a sub-resource) then throws inside <c>_Ready</c> and leaves a black screen with
/// no UI and no clue. The scene is now just a <see cref="Control"/> with this script, and every label, container and
/// button is created here — a broken scene file can at worst cost the script attachment, and the page cannot lose its
/// own layout to a missing node.
/// </para>
/// <para>
/// <b>Nothing may leave the screen black.</b> <see cref="_Ready"/> prints a boot marker, runs the whole setup inside
/// <see cref="ShellUi.Guard"/>-style protection and, if anything throws, covers the page with an ASCII error page naming
/// the exception. The self-check line (ASCII) and the four ASCII-labelled buttons are created before any game data or
/// font is inspected, so "the shell is up" is always visible.
/// </para>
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
    private int _smokePages;

    public override void _Ready()
    {
        GD.Print("[shell] boot begin");
        try
        {
            Build();
            GD.Print("[shell] boot ok");
        }
        catch (Exception error)
        {
            ShellUi.ShowFatal(this, "IosBoot._Ready", error);
        }
    }

    /// <summary>Builds the page, then decides which screen the app shows. Runs inside <see cref="_Ready"/>'s guard.</summary>
    private void Build()
    {
        // A 4:3 landscape game: fix this before the engine measures anything.
        DisplayServer.ScreenSetOrientation(DisplayServer.ScreenOrientation.Landscape);
        ShellTheme.Install(this);
        ShellUi.AddBackground(this);

        VBoxContainer layout = ShellUi.AddLayout(this);
        layout.AddChild(ShellUi.Label("Open Maid iOS", ShellUi.Ink, 22, wrap: false));
        // The ASCII line that tells "font has no CJK glyphs" apart from "nothing was drawn at all".
        _selfCheck = ShellSelfCheck.Add(this, "boot");
        _status = ShellUi.Label("starting...", ShellUi.Ink, 16);
        layout.AddChild(_status);

        _detail = new RichTextLabel
        {
            Name = "Detail",
            BbcodeEnabled = true,
            ScrollFollowing = true,
            SizeFlagsVertical = SizeFlags.ExpandFill,
            MouseFilter = MouseFilterEnum.Ignore,
        };
        _detail.AddThemeFontSizeOverride("normal_font_size", 14);
        layout.AddChild(_detail);

        // The guidance has to be actionable, not just text: this is where the player imports the 5 GiB through the
        // app's own document picker instead of fighting LiveContainer's container from a computer.
        layout.AddChild(new ImportPanel(AfterImport));
        layout.AddChild(Navigation());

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

        if (IsSmoke())
        {
            RunSmoke(screen, engineShipped, dataReady);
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

    /// <summary>
    /// The headless smoke run (<c>--smoke</c>): prove the boot page built and every page can be instantiated and run its
    /// <c>_Ready</c>, then quit with a code the driver reads. It runs the same code a device run does — nothing is
    /// stubbed inside the pages — only the Documents directory is pointed at a throwaway path and the font may be named
    /// with <c>--font-file=</c>, so a package with no fonts can be exercised too.
    /// </summary>
    /// <param name="screen">What the library scan found (empty in the no-data case).</param>
    /// <param name="engineShipped">Whether <c>Main.tscn</c> is in the package.</param>
    /// <param name="dataReady">Whether <c>--game-root</c> names an install.</param>
    private void RunSmoke(LibraryScreenModel screen, bool engineShipped, bool dataReady)
    {
        _status.Text = Say("还没有游戏数据", "SHELL OK: no game data yet (this is normal)");
        bool asciiGuidance = !ShellTheme.HasCjk;
        _detail.Text = asciiGuidance ? ShellSelfCheck.AsciiGuidance(ShellPaths.DocumentsDirectory()) : screen.Guidance;
        // The guidance lives in a RichTextLabel, which a headless log cannot see: print which form was chosen (and the
        // ASCII form itself) so the smoke run can assert that a font-less package still explains what to do.
        GD.Print(asciiGuidance
            ? $"[smoke] guidance=ascii text={ShellSelfCheck.AsciiGuidance(ShellPaths.DocumentsDirectory()).Replace('\n', ' ')}"
            : "[smoke] guidance=cjk");
        GD.Print($"[smoke] boot-page ok engine={(engineShipped ? "yes" : "no")} "
                 + $"data={(dataReady ? "root" : "none")} games={screen.Entries.Count}");

        // The import entry must be a visible, clickable control with an ASCII token, not only a sentence.
        bool importEntry = false;
        foreach (Node node in FindChildren("*", "Button", owned: false, recursive: true))
        {
            if (node is Button button && button.Text.StartsWith("[Import]", StringComparison.Ordinal))
            {
                importEntry = true;
                break;
            }
        }

        GD.Print($"[smoke] import-entry={(importEntry ? "present" : "missing")}");
        SmokeImport();

        string[] pages = ["GameLibrary", "FontCoverage", "Preview", "Settings"];
        foreach (string page in pages)
        {
            string path = $"res://{page}.tscn";
            int failuresBefore = ShellUi.FailureCount;
            try
            {
                if (!ResourceLoader.Exists(path))
                {
                    GD.Print($"[smoke] page={page} missing ({path})");
                    continue;
                }

                PackedScene scene = GD.Load<PackedScene>(path);
                Node instance = scene.Instantiate();
                AddChild(instance);
                RemoveChild(instance);
                instance.QueueFree();

                if (ShellUi.FailureCount != failuresBefore)
                {
                    GD.PrintErr($"[smoke] page={page} failed at {ShellUi.LastFailureWhere}");
                    continue;
                }

                _smokePages++;
                GD.Print($"[smoke] page={page} ok");
            }
            catch (Exception error)
            {
                GD.PrintErr($"[smoke] page={page} threw {error.GetType().Name}: {error.Message}");
            }
        }

        GD.Print($"[smoke] pages={_smokePages}/{pages.Length}");
        CallDeferred(nameof(FinishSmoke));
    }

    /// <summary>Ends the smoke run with 0 only when all four pages loaded; the driver also checks the log lines.</summary>
    private void FinishSmoke()
    {
        GD.Print($"[smoke] done pages={_smokePages}/4");
        GetTree().Quit(_smokePages == 4 ? 0 : 3);
    }

    /// <summary>
    /// Runs one real import decision when the smoke run names a folder (<c>--import-source=</c>): the same planner, the
    /// same validator and the same copy the Import panel uses, so the refusal path is proven by the gate and not only by
    /// unit tests. The smoke pass uses a throwaway folder, so a "rejected" result is the expected one.
    /// </summary>
    private void SmokeImport()
    {
        string? source = FlagValue("--import-source");
        if (source is null)
        {
            return;
        }

        GameImportResult planned = GameImportPlanner.Plan(source, ShellPaths.GamesRoot(), new PhysicalGameImportFileSystem());
        GD.Print($"[smoke] import=plan outcome={planned.Outcome} detail={planned.Detail}");
        if (planned.Outcome != GameImportOutcome.Ready || planned.Plan is null)
        {
            GD.Print($"[smoke] import=rejected message={planned.Message}");
            return;
        }

        GameImportResult run = GameImporter.Run(planned.Plan, new PhysicalGameImportFileSystem());
        GD.Print($"[smoke] import=run outcome={run.Outcome} detail={run.Detail}");
    }

    /// <summary>Whether this process was started for the headless smoke run.</summary>
    private static bool IsSmoke() => Array.IndexOf(OS.GetCmdlineUserArgs(), "--smoke") >= 0;

    /// <summary>
    /// Four pages the first device build must carry, each with an ASCII token so the row is navigable even when no font
    /// can draw Chinese. The engine, when it starts, hides the whole shell UI, so these never overlap the game.
    /// </summary>
    private HBoxContainer Navigation()    {
        var row = new HBoxContainer { Name = "Navigation" };
        row.AddThemeConstantOverride("separation", 8);
        row.AddChild(ShellUi.Button("[Games]", "游戏库", () => SwitchTo("res://GameLibrary.tscn")));
        row.AddChild(ShellUi.Button("[Fonts]", "字体", () => SwitchTo("res://FontCoverage.tscn")));
        row.AddChild(ShellUi.Button("[Preview]", "预览", () => SwitchTo("res://Preview.tscn")));
        row.AddChild(ShellUi.Button("[Settings]", "设置", () => SwitchTo("res://Settings.tscn")));
        return row;
    }

    /// <summary>Changes scene and, if the scene cannot be loaded, says so on the page instead of doing nothing.</summary>
    /// <param name="scene">The scene path.</param>
    private void SwitchTo(string scene)
    {
        try
        {
            Error error = GetTree().ChangeSceneToFile(scene);
            if (error != Error.Ok)
            {
                ShellUi.ShowFatal(this, $"ChangeSceneToFile({scene})",
                    new InvalidOperationException($"Godot returned {error}"));
            }
        }
        catch (Exception error)
        {
            ShellUi.ShowFatal(this, $"ChangeSceneToFile({scene})", error);
        }
    }

    /// <summary>Opens the game library from the deferred call in <see cref="Build"/>.</summary>
    private void OpenLibrary() => SwitchTo("res://GameLibrary.tscn");

    /// <summary>
    /// After a successful import: rescan; a usable entry now exists, so move straight to the library (which shows it
    /// as available). A failure to switch keeps the boot page, whose self-check line now says what is on disk.
    /// </summary>
    private void AfterImport()
    {
        LibraryScreenModel screen = GameLibraryFlow.Scan(ShellPaths.DocumentsDirectory());
        ShellSelfCheck.Refresh(_selfCheck, "boot", $"engine=no data={(screen.HasUsable ? "installed" : "guidance")} games={screen.Entries.Count}");
        if (screen.HasUsable)
        {
            SwitchTo("res://GameLibrary.tscn");
        }
        else
        {
            _status.Text = Say("导入完成，但数据仍不可用：看这一行的原因。", "Import finished but the data is still not usable.");
        }
    }

    /// <summary>Instantiates the engine scene as a child and hides the shell's own UI.</summary>
    /// <param name="gameRoot">The accepted game directory (the engine's <c>--game-root</c>).</param>
    private void StartEngine(string gameRoot)
    {
        try
        {
            PackedScene? scene = GD.Load<PackedScene>(EngineScenePath);
            if (scene == null)
            {
                _status.Text = Say("引擎主场景无法载入", "SHELL FAILED: engine scene could not be loaded");
                _detail.Text = $"{EngineScenePath} 存在但载入失败：查看 logcat/Console 里的 Godot 错误。";
                return;
            }

            Node engine = scene.Instantiate();
            AddChild(engine);
#if OME_IOS_PLATFORM
            if (engine is Main main)
            {
                Ome.Ios.Diagnostics.IosDiagnosticsBootstrap.TryEnable(main);

                // The picture budget follows the work's identity: 《创刻的脉动》 may decode up to 2048×1152 unchanged,
                // while 《魔导巧壳》 ships 2000×2000 pictures, so one constant cannot serve both.
                Ome.Platform.Ios.Media.ImageProfile profile = GameTitleProfile.ApplyRoot(gameRoot);
                GD.Print($"[prologue] picture-profile={profile.Name} max-pixels={profile.MaxPixels} max-edge={profile.MaxLongEdge}");

                // The prologue's six checkpoints: the shell measures the data-side beats and watches the VM's public
                // trace state for the script entry, the picture loads and the first draw.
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
        catch (Exception error)
        {
            ShellUi.ShowFatal(this, "IosBoot.StartEngine", error);
        }
    }

    /// <summary>The value of a <c>--flag=value</c> argument (the form the smoke switches use), or null.</summary>
    private static string? FlagValue(string flag)
    {
        foreach (string argument in OS.GetCmdlineUserArgs())
        {
            if (argument.StartsWith(flag + "=", StringComparison.Ordinal))
            {
                string value = argument[(flag.Length + 1)..];
                return string.IsNullOrWhiteSpace(value) ? null : value;
            }
        }

        return null;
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

    /// <summary>The Chinese sentence when the UI font has glyphs, an ASCII one otherwise: a blank screen must not be the
    /// only thing a missing font produces.</summary>
    private static string Say(string chinese, string ascii) => ShellTheme.HasCjk ? chinese : ascii;
}
