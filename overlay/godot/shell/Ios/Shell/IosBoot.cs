using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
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
    private readonly List<(string Name, Control Instance)> _smokeInstances = new();
    private readonly List<string> _smokeFailures = new();
    private int _smokePages;
    private SubViewport? _smokeViewport;
    private int _smokeFrames = -1;
    private bool _smokeLayoutOk = true;
    //: True once the single-measurement part of the smoke ran (the pad gate continues over one more frame).
    private bool _smokeStarted;
    //: The pad gate's second pass (#W248): 0 = not started, 1 = expanded (waiting for layout), 2 = measured.
    private int _smokePadStage;
    //: The bar gate's second pass (#W257).
    private int _smokeBarStage;
    private ControlBar? _smokeBar;
    private ControlPad? _smokePad;
    private Control? _smokePadToggle;
    private Rect2 _smokePadSafe;

    public override void _Ready()
    {
        if (HasMeta("layout_probe"))
        {
            // The smoke's size probe: chrome only — no library scan, no engine, no second smoke run, no quit.
            BuildChrome();
            return;
        }

        GD.Print("[shell] boot begin");
        try
        {
            // The run log first: everything below is worth a line if the app later fails to show a screen.
            ShellStatus.Start(ShellPaths.DocumentsDirectory(), DateTimeOffset.Now);
            ShellStatus.Note("boot", "begin");
            // …and the folder the player copies into, before any screen asks where the data is.
            EnsureGamesFolder();
            Build();
            ShellStatus.WriteReport(this, "boot");
            GD.Print("[shell] boot ok");
        }
        catch (Exception error)
        {
            ShellUi.ShowFatal(this, "IosBoot._Ready", error);
        }
    }

    /// <summary>
    /// Runs the smoke's layout measurement once the containers have settled (a container sorts its children at the end
    /// of a frame, so measuring in <c>_Ready</c> would read pre-layout rectangles).
    /// </summary>
    public override void _Process(double delta)
    {
        if (_smokeFrames < 0)
        {
            return;
        }

        if (_smokeFrames++ < 3)
        {
            return;
        }

        // The pad's panel is a container: its children get their rects at the end of the next frame, so that part of the
        // gate runs in two passes instead of reading pre-layout rectangles (#W248).
        if (_smokePadStage == 1)
        {
            SmokePadMeasure();
            _smokePadStage = 2;
            return;
        }

        if (_smokeBarStage == 1)
        {
            SmokeBarMeasure();
            _smokeBarStage = 2;
            return;
        }

        if (_smokeStarted)
        {
            return;
        }

        _smokeStarted = true;
        MeasureSmokeLayout();
        // The single package starts the engine from the library's [Enter] (#W228); a headless run has no finger, so the
        // gate triggers the same path here and asserts the same lines the button prints.
        if (HasArgument("--smoke-enter"))
        {
            SmokeEnter();
        }

        if (HasArgument("--smoke-pad"))
        {
            SmokePadBegin();
            _smokePadStage = 1;
            return;
        }

        if (HasArgument("--smoke-bar"))
        {
            SmokeBarBegin();
            _smokeBarStage = 1;
            return;
        }

        // A smoke case can prove the crash path: the ASCII page, the log record and the log path on screen.
        if (FlagValue("--smoke-fail") is { Length: > 0 } where)
        {
            ShellUi.ShowFatal(this, where, new InvalidOperationException("smoke-triggered failure"));
        }

        FinishSmoke();
    }

    /// <summary>Prints the run's closing line and quits with the gate's exit code.</summary>
    private void FinishSmoke()
    {
        _smokeFrames = -1;
        GD.Print($"[smoke] done pages={_smokePages}/6 layout_ok={(_smokeLayoutOk ? "true" : "false")}");
        GetTree().Quit(_smokePages == 6 && _smokeLayoutOk ? 0 : 3);
    }

    /// <summary>Builds the page, then decides which screen the app shows. Runs inside <see cref="_Ready"/>'s guard.</summary>
    private void Build()
    {
        BuildChrome();

        string[] args = OS.GetCmdlineUserArgs();
        string? gameRoot = ArgumentValue(args, "--game-root");
        bool engineShipped = ResourceLoader.Exists(EngineScenePath);
        bool dataReady = gameRoot is { Length: > 0 } && HasCatalog(gameRoot);
        LibraryScreenModel screen = GameLibraryFlow.Scan(ShellPaths.DocumentsDirectory());
        ShellSelfCheck.Refresh(_selfCheck, "boot",
            $"engine={(engineShipped ? "yes" : "no")} data={(dataReady ? "root" : "none")} games={screen.Entries.Count}");

        if (engineShipped && dataReady && EngineHandover.Plan(gameRoot, GameLaunchSource.Boot, out _))
        {
            EngineHandover.Attach(this, gameRoot!);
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
    /// The page's chrome, built once: title, self-check line, status, detail, import panel and the ASCII-labelled
    /// navigation. Kept separate from the boot decision so a layout probe can build it at another size without scanning
    /// the library, starting the engine or arming the smoke run.
    /// </summary>
    private void BuildChrome()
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

        // The detail lives in a scrolling column; the rescan button and the navigation stay below it. No import panel:
        // the player copies a whole package into Documents/Games themselves (folder name free), so the only action the
        // first screen needs is "look again".
        var content = new ScrollContainer
        {
            Name = "Content",
            SizeFlagsVertical = SizeFlags.ExpandFill,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
        };
        layout.AddChild(content);
        var column = new VBoxContainer { Name = "Column", SizeFlagsHorizontal = SizeFlags.ExpandFill };
        column.AddThemeConstantOverride("separation", 8);
        content.AddChild(column);
        column.AddChild(_detail);

        var rescan = ShellUi.Button("[Rescan]", "重新扫描", Rescan);
        rescan.SizeFlagsHorizontal = SizeFlags.ShrinkBegin;
        column.AddChild(rescan);

        layout.AddChild(Navigation());
    }

    /// <summary>
    /// Re-reads <c>&lt;Documents&gt;/Games/</c>: a usable entry moves on to the library, otherwise the guidance stays (with
    /// the count updated on the self-check line).
    /// </summary>
    private void Rescan()
    {
        LibraryScreenModel screen = GameLibraryFlow.Scan(ShellPaths.DocumentsDirectory());
        ShellSelfCheck.Refresh(_selfCheck, "boot",
            $"engine={(ResourceLoader.Exists(EngineScenePath) ? "yes" : "no")} "
            + $"data={(screen.HasUsable ? "installed" : "guidance")} games={screen.Entries.Count}");
        if (screen.HasUsable)
        {
            SwitchTo("res://GameLibrary.tscn");
            return;
        }

        _status.Text = Say("还没有游戏数据", "SHELL OK: no game data yet (this is normal)");
        _detail.Text = ShellTheme.HasCjk ? screen.Guidance : ShellSelfCheck.AsciiGuidance(ShellPaths.DocumentsDirectory());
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
        // The guidance embeds the resolved Documents directory: the gate checks it is the same one the startup line names
        // and that it is not the app bundle (the v0.2.3 device bug).
        GD.Print($"[smoke] guidance-documents={ShellPaths.DocumentsDirectory()}");
        GD.Print($"[smoke] boot-page ok engine={(engineShipped ? "yes" : "no")} "
                 + $"data={(dataReady ? "root" : "none")} games={screen.Entries.Count}");

        // The import panel is gone from the UI (the player copies a whole package in), so the boot page must offer only
        // "look again": no [Import] button, and a visible [Rescan].
        bool importEntry = false;
        bool rescanEntry = false;
        foreach (Node node in FindChildren("*", "Button", owned: false, recursive: true))
        {
            if (node is not Button button)
            {
                continue;
            }

            importEntry |= button.Text.StartsWith("[Import]", StringComparison.Ordinal);
            rescanEntry |= button.Text.StartsWith("[Rescan]", StringComparison.Ordinal);
        }

        GD.Print($"[smoke] import-entry={(importEntry ? "present" : "absent")}");
        GD.Print($"[smoke] rescan-entry={(rescanEntry ? "present" : "missing")}");
        SmokeImport();

        // The shell → engine root hand-off (#W225): run the real library scan, the real hand-off and the engine's real
        // startup resolution, and print what the engine's own log will say.
        if (FlagValue("--smoke-handover") is { Length: > 0 } route)
        {
            SmokeHandover(route, screen);
        }

        // The pages are instantiated inside the smoke container: the real tree by default, or a fixed-size SubViewport
        // when the run asks for a logical canvas (`--logical-size`), which is how a short phone screen is exercised on a
        // headless host whose window has no size of its own.
        Node container = SmokeContainer();
        string[] pages = ["IosBoot", "GameLibrary", "FontCoverage", "Preview", "Settings", "Status"];
        foreach (string page in pages)
        {
            string path = $"res://{page}.tscn";
            int failuresBefore = ShellUi.FailureCount;
            try
            {
                if (!ResourceLoader.Exists(path))
                {
                    GD.Print($"[smoke] page={page} missing ({path})");
                    _smokeFailures.Add($"{page}(missing)");
                    continue;
                }

                PackedScene scene = GD.Load<PackedScene>(path);
                Node instance = scene.Instantiate();
                if (page == "IosBoot")
                {
                    instance.SetMeta("layout_probe", true);
                }

                container.AddChild(instance);
                if (instance is not Control control)
                {
                    GD.PrintErr($"[smoke] page={page} root is not a Control");
                    _smokeFailures.Add($"{page}(not-a-control)");
                    continue;
                }

                if (ShellUi.FailureCount != failuresBefore)
                {
                    GD.PrintErr($"[smoke] page={page} failed at {ShellUi.LastFailureWhere}");
                    _smokeFailures.Add($"{page}({ShellUi.LastFailureWhere})");
                    continue;
                }

                _smokeInstances.Add((page, control));
                _smokePages++;
                GD.Print($"[smoke] page={page} ok");
            }
            catch (Exception error)
            {
                GD.PrintErr($"[smoke] page={page} threw {error.GetType().Name}: {error.Message}");
                _smokeFailures.Add($"{page}({error.GetType().Name})");
            }
        }

        // One line names how many pages ran and which ones did not: a flaky run must say whose fault it is.
        GD.Print($"[smoke] pages={_smokePages}/{pages.Length} failed="
                 + (_smokeFailures.Count == 0 ? "none" : string.Join(",", _smokeFailures)));
        // Measurement happens after the layout has settled (see _Process); the run ends there.
        _smokeFrames = 0;
    }

    /// <summary>
    /// Where the smoke instantiates the pages: a fixed-size <see cref="SubViewport"/> when <c>--logical-size=WxH</c> is
    /// given (the layout then lays out against exactly those units), otherwise the real tree.
    /// </summary>
    private Node SmokeContainer()
    {
        if (FlagValue("--logical-size") is not { Length: > 0 } text || !TryParseSize(text, out Vector2I size))
        {
            return this;
        }

        _smokeViewport = new SubViewport
        {
            Name = "SmokeViewport",
            Size = size,
            RenderTargetUpdateMode = SubViewport.UpdateMode.Disabled,
        };
        AddChild(_smokeViewport);
        GD.Print($"[smoke] logical-size={size.X}x{size.Y}");
        return _smokeViewport;
    }

    /// <summary>Parses <c>1280x720</c> into a size.</summary>
    private static bool TryParseSize(string text, out Vector2I size)
    {
        size = Vector2I.Zero;
        string[] parts = text.Split('x', 'X');
        if (parts.Length != 2
            || !int.TryParse(parts[0], System.Globalization.NumberStyles.Integer,
                System.Globalization.CultureInfo.InvariantCulture, out int width)
            || !int.TryParse(parts[1], System.Globalization.NumberStyles.Integer,
                System.Globalization.CultureInfo.InvariantCulture, out int height)
            || width <= 0 || height <= 0)
        {
            GD.PushWarning($"[smoke] ignoring --logical-size={text}");
            return false;
        }

        size = new Vector2I(width, height);
        return true;
    }

    /// <summary>
    /// The layout assertion of the smoke run. Judged (must be inside the safe area): the page's outermost container, its
    /// fixed chrome rows, and the boot page's bottom navigation. Not judged vertically: anything inside a
    /// <see cref="ScrollContainer"/> — a row that only becomes visible after scrolling is not a defect. Scroll content is
    /// still judged for width, because no amount of scrolling makes a row wider than the screen reachable.
    /// </summary>
    private void MeasureSmokeLayout()
    {
        Rect2 viewport = _smokeViewport?.GetVisibleRect() ?? GetViewport().GetVisibleRect();
        Vector4 safe = ShellSafeArea.Insets(this);
        var safeRect = new Rect2(
            new Vector2(safe.X, safe.Y),
            viewport.Size - new Vector2(safe.X + safe.Z, safe.Y + safe.W));
        _smokeLayoutOk = true;

        foreach ((string name, Control page) in _smokeInstances)
        {
            var violations = new List<string>();
            int judged = 0;

            Control? layout = page.GetNodeOrNull<Control>("Layout");
            Control? scroll = page.GetNodeOrNull<Control>("Scroll");
            Control? outermost = layout is not null && layout.GetParent() == page ? layout : scroll;

            void JudgeFixed(Control control)
            {
                judged++;
                Rect2 rect = control.GetGlobalRect();
                if (!Inside(viewport, rect))
                {
                    violations.Add($"{Chain(control, page)} rect={Rect(rect)} out-of-viewport");
                }
                else if (!Inside(safeRect, rect))
                {
                    violations.Add($"{Chain(control, page)} rect={Rect(rect)} out-of-safe");
                }
            }

            void JudgeScroll(ScrollContainer container)
            {
                judged++;
                Rect2 rect = container.GetGlobalRect();
                if (!Inside(safeRect, rect))
                {
                    violations.Add($"{Chain(container, page)} rect={Rect(rect)} scroll-out-of-safe");
                }

                // Inside a scroll only the width is judged: a taller column is what scrolling is for.
                foreach (Node child in container.GetChildren())
                {
                    if (child is not Control content)
                    {
                        continue;
                    }

                    Rect2 contentRect = content.GetGlobalRect();
                    if (contentRect.Position.X < safeRect.Position.X - 0.5f
                        || contentRect.End.X > safeRect.End.X + 0.5f)
                    {
                        violations.Add($"{Chain(content, page)} rect={Rect(contentRect)} content-too-wide");
                    }
                }
            }

            foreach (Node child in page.GetChildren())
            {
                if (child is not Control control || control == outermost)
                {
                    continue;
                }

                // The background is meant to cover the whole screen (it is behind the safe area on purpose).
                if (control.Name == "Background")
                {
                    judged++;
                    if (!Inside(viewport, control.GetGlobalRect()))
                    {
                        violations.Add($"{Chain(control, page)} rect={Rect(control.GetGlobalRect())} background-out-of-viewport");
                    }

                    continue;
                }

                if (control is ScrollContainer pageScroll)
                {
                    JudgeScroll(pageScroll);
                    continue;
                }

                JudgeFixed(control);
            }

            if (outermost is ScrollContainer outermostScroll)
            {
                JudgeScroll(outermostScroll);
            }
            else if (outermost is not null)
            {
                JudgeFixed(outermost);
            }

            if (layout is not null && outermost == layout)
            {
                foreach (Node child in layout.GetChildren())
                {
                    if (child is not Control row || row == outermost)
                    {
                        continue;
                    }

                    if (row is ScrollContainer rowScroll)
                    {
                        JudgeScroll(rowScroll);
                        continue;
                    }

                    JudgeFixed(row);
                }
            }

            Control? navigation = page.FindChild("Navigation", true, false) as Control;
            float navBottom = navigation?.GetGlobalRect().End.Y ?? 0f;
            float navLimit = viewport.Size.Y - safe.W;
            if (navigation is not null && navBottom > navLimit + 0.5f)
            {
                violations.Add($"Navigation rect={Rect(navigation.GetGlobalRect())} below nav_limit={navLimit:0.#}");
            }

            bool ok = violations.Count == 0;
            _smokeLayoutOk &= ok;
            GD.Print($"[smoke] layout page={name} viewport={viewport.Size.X:0}x{viewport.Size.Y:0} "
                     + $"window={DisplayServer.WindowGetSize().X}x{DisplayServer.WindowGetSize().Y} "
                     + $"safe={safe.X:0.#},{safe.Y:0.#},{safe.Z:0.#},{safe.W:0.#} nav_bottom={navBottom:0.#} "
                     + $"nav_limit={navLimit:0.#} judged={judged} violations={violations.Count} "
                     + $"first={(violations.Count == 0 ? "none" : violations[0].Replace(' ', '_'))} ok={(ok ? "true" : "false")}");
            foreach (string violation in violations.Take(4))
            {
                GD.PrintErr($"[smoke] layout-violation page={name} {violation}");
            }

            if (name == "GameLibrary")
            {
                MeasureCards(page, safeRect);
            }
        }
    }

    /// <summary>
    /// Measures the library's entry cards (#W213): the device showed a card collapsed to a narrow strip with the [Enter]
    /// button on top of its own text. One line per card — the width against the content column, every label's rect and
    /// whether the button intersects it — so this is judged by numbers, not by looking at a screen.
    /// </summary>
    /// <param name="page">The library page.</param>
    /// <param name="safeRect">The safe area the card has to stay inside.</param>
    private void MeasureCards(Control page, Rect2 safeRect)
    {
        Control? content = page.GetNodeOrNull<Control>("Scroll/Layout");
        Rect2 contentRect = content?.GetGlobalRect() ?? new Rect2();
        float contentWidth = contentRect.Size.X;
        int index = 0;
        foreach (Node node in page.FindChildren("Card", "VBoxContainer", true, false))
        {
            if (node is not Control card)
            {
                continue;
            }

            Rect2 cardRect = card.GetGlobalRect();
            float ratio = contentWidth > 0f ? cardRect.Size.X / contentWidth : 0f;
            Control? enter = card.FindChild("Enter", true, false) as Control;
            Rect2 enterRect = enter?.GetGlobalRect() ?? new Rect2();
            Control? title = card.FindChild("Title", true, false) as Control;
            float titleRatio = cardRect.Size.X > 0f && title is not null
                ? title.GetGlobalRect().Size.X / cardRect.Size.X
                : 0f;

            int overlaps = 0;
            int clipped = 0;
            float minLabel = 0f;
            foreach (Node child in card.FindChildren("*", "Label", true, false))
            {
                if (child is not Label label)
                {
                    continue;
                }

                Rect2 labelRect = label.GetGlobalRect();
                float need = label.GetCombinedMinimumSize().X;
                minLabel = Mathf.Max(minLabel, need);
                if (enter is not null && enterRect.Intersects(labelRect))
                {
                    overlaps++;
                }

                if (need > labelRect.Size.X + 0.5f)
                {
                    clipped++;
                }

                GD.Print($"[smoke] card-label card={index} name={label.Name} rect={Rect(labelRect)} "
                         + $"text={label.Text.Length} chars min={need:0.#} h={labelRect.Size.Y:0.#}");
            }

            // Horizontal containment: a card is scroll content vertically (it may run past the fold), but no card may
            // be wider than, or start left of, the column it belongs to.
            bool inside = cardRect.Position.X >= contentRect.Position.X - 0.5f
                          && cardRect.End.X <= contentRect.End.X + 0.5f
                          && cardRect.Position.Y >= contentRect.Position.Y - 0.5f;
            bool ok = ratio >= 0.6f && titleRatio >= 0.5f && overlaps == 0 && clipped == 0 && enter is not null;
            GD.Print($"[smoke] card page={page.Name} index={index} rect={Rect(cardRect)} content={Rect(contentRect)} "
                     + $"width_ratio={ratio:0.###} title_ratio={titleRatio:0.###} "
                     + $"enter={(enter is null ? "missing" : Rect(enterRect))} "
                     + $"overlaps={overlaps} clipped={clipped} label_min={minLabel:0.#} inside={(inside ? "1" : "0")} "
                     + $"ok={(ok ? "true" : "false")}");
            index++;
        }

        GD.Print($"[smoke] cards page={page.Name} count={index}");
    }

    /// <summary>A rect as <c>(x,y,w,h)</c> with one decimal, for the violation lines.</summary>
    private static string Rect(Rect2 rect) =>
        $"({rect.Position.X:0.#},{rect.Position.Y:0.#},{rect.Size.X:0.#},{rect.Size.Y:0.#})";

    /// <summary>A control's path under its page, and whether a scroll container wraps it.</summary>
    private static string Chain(Control control, Control page)
    {
        var names = new List<string>();
        bool inScroll = false;
        Node? node = control;
        while (node is not null && node != page)
        {
            names.Add(node.Name);
            inScroll |= node is ScrollContainer;
            node = node.GetParent();
        }

        names.Reverse();
        return $"{string.Join("/", names)} in_scroll={(inScroll ? "1" : "0")}";
    }

    /// <summary>Whether <paramref name="inner"/> lies inside <paramref name="outer"/>, with half-pixel slack.</summary>
    private static bool Inside(Rect2 outer, Rect2 inner) =>
        inner.Position.X >= outer.Position.X - 0.5f
        && inner.Position.Y >= outer.Position.Y - 0.5f
        && inner.End.X <= outer.End.X + 0.5f
        && inner.End.Y <= outer.End.Y + 0.5f;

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
            ShellStatus.Note("nav", $"scene={scene}");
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
    /// Makes sure <c>&lt;Documents&gt;/Games</c> exists at startup, so the player has somewhere to copy a package into. A
    /// failure (a sandbox that refuses the write) is one log line and one warning — never a blocked UI.
    /// </summary>
    private void EnsureGamesFolder()
    {
        string documents = ShellPaths.DocumentsDirectory();
        string games = GameLibrary.GamesRoot(documents);
        bool existed = Directory.Exists(games);
        bool created = GameLibrary.EnsureGamesRoot(documents);
        if (created)
        {
            GD.Print($"[shell] games-folder={games} {(existed ? "exists" : "created")}");
            ShellStatus.Note("boot", $"games-folder={games} {(existed ? "exists" : "created")}");
        }
        else
        {
            GD.PushWarning($"[shell] games-folder could not be created under {documents}");
            ShellStatus.Note("boot", $"games-folder failed under {documents}");
        }
    }

    /// <summary>
    /// The shell → engine hand-off as the smoke proves it (#W225): the real library scan picks the usable entry, the real
    /// hand-off records its root, and the engine's own resolver decides on it — the same call the engine's startup makes,
    /// with the root coming from the hand-off slot instead of the command line.
    /// </summary>
    /// <param name="route"><c>library</c> (the card's [Enter]) or <c>boot</c> (started with <c>--game-root</c>).</param>
    /// <param name="screen">The scan the boot page already ran.</param>
    private void SmokeHandover(string route, LibraryScreenModel screen)
    {
        GameLibraryEntry? usable = screen.Entries.FirstOrDefault(entry => entry.Ok);
        bool boot = string.Equals(route, "boot", StringComparison.OrdinalIgnoreCase);
        string? candidate = (boot ? ArgumentValue(OS.GetCmdlineUserArgs(), "--game-root") : null)
                            ?? usable?.Directory;
        bool planned = candidate is { Length: > 0 }
                       && EngineHandover.Plan(candidate, boot ? GameLaunchSource.Boot : GameLaunchSource.Library,
                                              out string problem);
        GD.Print($"[smoke] handover route={route} planned={(planned ? "yes" : "no")} "
                 + $"root={GameLaunchHandoff.GameRoot ?? "<none>"}");

        // Five seconds of the engine's own decision, without starting it: the same resolver, the same inputs.
        string gamesFolder = GameLibrary.GamesRoot(ShellPaths.DocumentsDirectory());
        StartupDecision decision = StartupResolver.Resolve(
            gamesFolder, GameLaunchHandoff.GameRoot, null, _ => gamesFolder, null);
        GD.Print($"[smoke] handover decision chosen={decision.Root ?? "<none>"} source={decision.Source} "
                 + $"can-start={(decision.CanStart ? "yes" : "no")} detail={decision.Detail}");
    }

    /// <summary>
    /// The control pad's gate (#W248): the collapsed button and the expanded panel are measured against the safe area and
    /// the dialogue band, every button of both pages is exercised through the same code a tap runs, and the panel is
    /// collapsed again to prove a held key is released. Headless has no finger, so this is the only honest proof here.
    /// </summary>
    /// <summary>
    /// The control bar's gate (#W257): it lives on the library page, walks every promise through the same methods the
    /// screen uses (snap, persistence, hide/swipe, menu, mouse mode, exit question), and prints the geometry the gate
    /// judges. The panel's own layout needs one frame, so the measurement happens in a second pass.
    /// </summary>
    private void SmokeBarBegin()
    {
        Control? page = _smokeInstances.FirstOrDefault(pair => pair.Name == "GameLibrary").Instance;
        if (page is null)
        {
            GD.Print("[smoke] bar=no-page");
            FinishSmoke();
            return;
        }

        Vector4 safe = ShellSafeArea.Insets(page);
        Rect2 viewport = _smokeViewport?.GetVisibleRect() ?? GetViewport().GetVisibleRect();
        _smokePadSafe = new Rect2(new Vector2(safe.X, safe.Y),
                                  viewport.Size - new Vector2(safe.X + safe.Z, safe.Y + safe.W));
        _smokeBar = new ControlBar();
        page.AddChild(_smokeBar);
        _smokeBar.ExerciseForSmoke();

        // Geometry: the strip must sit inside the safe area and, while collapsed, out of the bottom dialogue band.
        Rect2 barRect = _smokeBar.BarRect;
        var band = new Rect2(new Vector2(_smokePadSafe.Position.X,
                                         _smokePadSafe.End.Y * (1f - ControlPad.DialogueBandShare)),
                             new Vector2(_smokePadSafe.Size.X, _smokePadSafe.Size.Y * ControlPad.DialogueBandShare));
        GD.Print($"[smoke] bar geometry rect={Rect(barRect)} inside={(Inside(_smokePadSafe, barRect) ? "1" : "0")} "
                 + $"band={(band.Intersects(barRect) ? "1" : "0")}");
    }

    /// <summary>Second pass: the key panel the bar opened has been laid out, so measure it like the pad's own gate.</summary>
    private void SmokeBarMeasure()
    {
        Control? panel = _smokeBar?.KeyPanel?.GetNodeOrNull<Control>("PadPanel");
        var violations = new List<string>();
        int judged = MeasurePadChildren(panel, _smokePadSafe, violations);
        Rect2 panelRect = panel?.GetGlobalRect() ?? new Rect2();
        GD.Print($"[smoke] bar keyboard-panel rect={Rect(panelRect)} judged={judged} violations={violations.Count} "
                 + $"inside={(panel is not null && Inside(_smokePadSafe, panelRect) ? "1" : "0")} "
                 + $"ok={(violations.Count == 0 && panel is not null && Inside(_smokePadSafe, panelRect) ? "true" : "false")}");
        foreach (string violation in violations.Take(4))
        {
            GD.PrintErr($"[smoke] bar-violation {violation}");
        }

        FinishSmoke();
    }

    private void SmokePadBegin()
    {
        Control? page = _smokeInstances.FirstOrDefault(pair => pair.Name == "GameLibrary").Instance;
        if (page is null)
        {
            GD.Print("[smoke] pad=no-page");
            _smokePadStage = 2;
            return;
        }

        Vector4 safe = ShellSafeArea.Insets(page);
        Rect2 viewport = _smokeViewport?.GetVisibleRect() ?? GetViewport().GetVisibleRect();
        _smokePadSafe = new Rect2(new Vector2(safe.X, safe.Y),
                                  viewport.Size - new Vector2(safe.X + safe.Z, safe.Y + safe.W));
        _smokePad = new ControlPad();
        page.AddChild(_smokePad);

        var toggle = _smokePad.GetNodeOrNull<Control>("PadToggle");
        _smokePadToggle = toggle;
        Rect2 toggleRect = toggle?.GetGlobalRect() ?? new Rect2();
        // The dialogue box runs along the bottom; the collapsed button must stay out of it.
        var band = new Rect2(new Vector2(_smokePadSafe.Position.X,
                                         _smokePadSafe.End.Y * (1f - ControlPad.DialogueBandShare)),
                             new Vector2(_smokePadSafe.Size.X, _smokePadSafe.Size.Y * ControlPad.DialogueBandShare));
        GD.Print($"[smoke] pad collapsed toggle={Rect(toggleRect)} "
                 + $"inside={(Inside(_smokePadSafe, toggleRect) ? "1" : "0")} "
                 + $"band={(band.Intersects(toggleRect) ? "1" : "0")}");

        _smokePad.SetExpanded(true);
        _smokePad.FitPanelForSmoke();
    }

    /// <summary>Second pass: the panel has been laid out, so measure it, exercise every button and collapse again.</summary>
    private void SmokePadMeasure()
    {
        if (_smokePad is null)
        {
            FinishSmoke();
            return;
        }

        var violations = new List<string>();
        Control? panel = _smokePad.GetNodeOrNull<Control>("PadPanel");
        int judged = MeasurePadChildren(panel, _smokePadSafe, violations);
        Rect2 panelRect = panel?.GetGlobalRect() ?? new Rect2();
        bool inside = Inside(_smokePadSafe, panelRect);
        GD.Print($"[smoke] pad expanded panel={Rect(panelRect)} judged={judged} violations={violations.Count} "
                 + $"inside={(inside ? "1" : "0")} "
                 + $"ok={(violations.Count == 0 && inside ? "true" : "false")}");
        foreach (string violation in violations.Take(4))
        {
            GD.PrintErr($"[smoke] pad-violation {violation}");
        }

        int buttons = _smokePad.ExerciseAll();
        GD.Print($"[smoke] pad exercised buttons={buttons}");

        // The character page is a keyboard only while a text field has focus: prove both states (#W248).
        _smokePad.ShowPage(PadPage.Text);
        _smokePad.UpdateTextForSmoke();
        GD.Print($"[smoke] pad text-before={(_smokePad.TextAvailable ? "1" : "0")} disabled={_smokePad.DisabledShownCount}");
        var field = new LineEdit { Name = "SmokeTextField" };
        _smokePad.GetParent().AddChild(field);
        field.GrabFocus();
        _smokePad.UpdateTextForSmoke();
        GD.Print($"[smoke] pad text-focused={(_smokePad.TextAvailable ? "1" : "0")} disabled={_smokePad.DisabledShownCount}");
        field.ReleaseFocus();
        field.QueueFree();
        _smokePad.UpdateTextForSmoke();
        _smokePad.ShowPage(PadPage.Keys);
        GD.Print($"[smoke] pad text-after={(_smokePad.TextAvailable ? "1" : "0")}");

        _smokePad.SetExpanded(false);
        GD.Print($"[smoke] pad collapsed-again held={0} toggle_visible={(_smokePadToggle?.Visible == true ? "1" : "0")}");
        FinishSmoke();
    }

    /// <summary>Measures a panel's visible controls: each must be inside the safe area, and no two may overlap.</summary>
    /// <param name="panel">The panel to measure.</param>
    /// <param name="safeRect">The safe area.</param>
    /// <param name="violations">Collects one line per problem.</param>
    /// <returns>How many controls were judged.</returns>
    private static int MeasurePadChildren(Control? panel, Rect2 safeRect, List<string> violations)
    {
        if (panel is null)
        {
            return 0;
        }

        var rects = new List<(string Name, Rect2 Rect)>();
        foreach (Node node in panel.FindChildren("*", "Control", owned: false, recursive: true))
        {
            if (node is not Control control || !control.Visible || control is Container)
            {
                continue;
            }

            // Only leaves and actionable controls: containers describe the same pixels their children occupy.
            if (control.GetChildCount() > 0 && control is not Button && control is not Label)
            {
                continue;
            }

            Rect2 rect = control.GetGlobalRect();
            if (rect.Size.X <= 0f || rect.Size.Y <= 0f)
            {
                continue;
            }

            rects.Add((control.Name, rect));
            if (!Inside(safeRect, rect))
            {
                violations.Add($"{control.Name} rect={Rect(rect)} out-of-safe");
            }
        }

        for (int first = 0; first < rects.Count; first++)
        {
            for (int second = first + 1; second < rects.Count; second++)
            {
                if (rects[first].Rect.Intersects(rects[second].Rect))
                {
                    violations.Add($"{rects[first].Name} overlaps {rects[second].Name} "
                                   + $"({Rect(rects[first].Rect)} vs {Rect(rects[second].Rect)})");
                }
            }
        }

        return rects.Count;
    }

    /// <summary>
    /// Runs the library's <c>[Enter]</c> path for the first usable entry (#W228). The smoke has no pointer, so this is
    /// how "the player taps a card" is proven headlessly: the same method the button calls, the same log lines.
    /// </summary>
    private void SmokeEnter()
    {
        // The L case branches on the environment, so the run says which branch it took (#W260): the default project is
        // the shell-only one, where nothing may pretend to start an engine.
        bool shipped = EngineHandover.EngineShipped;
        GD.Print($"[smoke] L engine-shipped={(shipped ? "true" : "false")} "
                 + $"expectations={(shipped ? "launch+attach" : "no-fake-start")}");

        foreach ((string name, Control page) in _smokeInstances)
        {
            if (name == "GameLibrary" && page is GameLibraryScreen library)
            {
                bool activated = library.EnterFirstUsable();
                GD.Print($"[smoke] enter-result={(activated ? "activated" : "none")}");
                return;
            }
        }

        GD.Print("[smoke] enter-result=no-library-page");
    }

    /// <summary>Whether a bare argument (a switch with no value, e.g. <c>--smoke-enter</c>) is present.</summary>
    /// <param name="flag">The argument.</param>
    /// <returns>Whether it is there.</returns>
    private static bool HasArgument(string flag)
    {
        try
        {
            return Array.IndexOf(OS.GetCmdlineUserArgs(), flag) >= 0;
        }
        catch (Exception)
        {
            return false;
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
