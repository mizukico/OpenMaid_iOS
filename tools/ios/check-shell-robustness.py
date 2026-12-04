#!/usr/bin/env python3
"""Static robustness checks for the iOS shell's boot path (writable source only, no GUI, no game data).

The shell has to draw something on a device with no font files, no game data and a broken scene. These checks assert
the properties that make that true, by reading the shell sources: the boot page is guarded, it builds its own UI (so a
scene edit cannot remove a node it expects), the font resolution catches everything and always returns an object, and
the ASCII self-check and style boxes exist. They are deliberately source-level: a Godot scene cannot be instantiated
outside the engine, so the throw-safety of Godot calls can only be reviewed, not unit-tested.

Usage:
    py -3 tools/ios/check-shell-robustness.py [--repo <path>] [--json]
"""

from __future__ import annotations

import argparse
import json
import re
import sys
from pathlib import Path

SHELL = Path("overlay/godot/shell")


class Checker:
    def __init__(self, repo: Path) -> None:
        self.repo = repo
        self.results: list[dict[str, object]] = []

    def read(self, relative: str) -> str:
        path = self.repo / relative
        if not path.is_file():
            raise FileNotFoundError(relative)
        return path.read_text(encoding="utf-8")

    def check(self, name: str, condition: bool, evidence: str) -> None:
        self.results.append({"name": name, "ok": bool(condition), "evidence": evidence})

    def run(self) -> int:
        shell = SHELL / "Ios/Shell"
        try:
            boot = self.read(str(shell / "IosBoot.cs"))
            theme = self.read(str(shell / "ShellTheme.cs"))
            selfcheck = self.read(str(shell / "ShellSelfCheck.cs"))
            ui = self.read(str(shell / "ShellUi.cs"))
            scene = self.read(str(SHELL / "IosBoot.tscn"))
            pages = {
                name: self.read(str(shell / f"{name}.cs"))
                for name in ("GameLibraryScreen", "SettingsScreen", "PreviewScreen", "FontCoverageScreen")
            }
        except FileNotFoundError as error:
            self.check("shell sources present", False, f"missing {error}")
            return self.report()

        # 1. The boot page is guarded and prints a marker before doing anything.
        self.check(
            "IosBoot._Ready is guarded and shows an ASCII error page",
            "try" in boot and "catch (Exception" in boot and "ShellUi.ShowFatal" in boot,
            "IosBoot._Ready has try/catch and calls ShellUi.ShowFatal",
        )
        self.check(
            "IosBoot prints a boot marker so a device log says whether _Ready ran",
            'GD.Print("[shell] boot begin")' in boot and 'GD.Print("[shell] boot ok")' in boot,
            "boot begin / boot ok markers",
        )

        # 2. The boot page builds its own UI instead of reading nodes out of the scene.
        self.check(
            "IosBoot builds its layout in code (no GetNode on scene labels)",
            "ShellUi.AddLayout(this)" in boot and 'GetNode<Label>("Layout/Status")' not in boot,
            "layout/status/detail created in code",
        )
        self.check(
            "IosBoot.tscn is a bare Control with the script only",
            scene.count("[node ") == 1 and "SubResource(" not in scene and "IosBoot.cs" in scene,
            f"{scene.count('[node ')} node, no sub-resource",
        )

        # 3. Every page is guarded, so one failing page cannot leave a black screen.
        for name, source in pages.items():
            self.check(
                f"{name}._Ready is guarded",
                "ShellUi.Guard(this" in source,
                "ShellUi.Guard(this, ...) wraps the page setup",
            )

        # 4. Font resolution never throws and never returns nothing.
        catches = len(re.findall(r"catch \(Exception", theme))
        self.check(
            "ShellTheme catches every exception in the font chain",
            catches >= 6,
            f"{catches} catch (Exception) blocks",
        )
        self.check(
            "ShellTheme.Font falls back to the engine default object",
            re.search(r"get\s*\{\s*[\s\S]*?catch \(Exception[\s\S]*?_font = EngineDefaultFont\(\)", theme) is not None,
            "Font getter catches and assigns EngineDefaultFont()",
        )
        self.check(
            "No SystemFont is created unless the platform resolves a real family",
            "OS.GetSystemFontPath(" in theme and "File.Exists(path)" in theme
            and re.search(r"public static Font\? TrySystemFont\(out string family\)[\s\S]{0,1200}?return null;", theme) is not None,
            "TrySystemFont() checks GetSystemFontPath + File.Exists and returns null",
        )
        self.check(
            "The shell never constructs a SystemFont (the empty-path FreeType source)",
            "new SystemFont" not in theme and "new SystemFont" not in selfcheck,
            "no 'new SystemFont' in ShellTheme.cs or ShellSelfCheck.cs",
        )
        self.check(
            "The self-check probes the system font through the guarded lookup",
            "ShellTheme.TrySystemFont(out" in selfcheck and "new SystemFont" not in selfcheck,
            "shell self-check reads the guarded system font and constructs none",
        )
        self.check(
            "ShellTheme resolves through FontSourcePolicy and always has a default",
            "FontSourcePolicy.Decide" in theme and re.search(r"default:[\s\S]{0,600}?EngineDefaultFont\(\)", theme) is not None,
            "Decide(...) plus a default arm that keeps the engine font",
        )
        for member in ("HasCjk", "FamilyName", "GlyphCount", "Install"):
            self.check(
                f"ShellTheme.{member} is guarded",
                re.search(rf"{member}[\s\S]{{0,1200}}?catch \(Exception", theme) is not None,
                "catch (Exception) present",
            )
        self.check(
            "A font that cannot draw Latin never replaces the working default",
            "SafeCanDraw(font, 'A')" in theme and "if (!usable)" in theme and "Installed = false" in theme,
            "Install() keeps the engine default when the font draws no Latin",
        )
        self.check(
            "The self-check line reports whether the theme was applied",
            '" | theme="' in selfcheck and "ShellTheme.Installed" in selfcheck,
            "theme=applied|engine-default",
        )

        # 5. The self-check line is ASCII and cannot fail the page.
        self.check(
            "ShellSelfCheck.Line has an ASCII fallback of its own",
            "catch (Exception" in selfcheck and "selfcheck-failed" in selfcheck,
            "Line() catches and returns a shorter ASCII line",
        )
        self.check(
            "The self-check prefix and nav tokens are ASCII",
            all(ord(ch) < 128 for ch in "SHELL OK [Games] [Fonts] [Preview] [Settings]")
            and 'Prefix = "SHELL OK"' in selfcheck
            and "[Games]" in boot and "[Fonts]" in boot and "[Preview]" in boot and "[Settings]" in boot,
            "SHELL OK + four bracketed nav tokens",
        )

        # 6. Controls are visible without any glyph.
        self.check(
            "Buttons get an explicit fill and border",
            "StyleBoxFlat" in ui and "SetBorderWidthAll(1)" in ui and "ButtonFill" in ui,
            "StyleBoxFlat with a 1 px border and a fill colour",
        )
        self.check(
            "Every page draws a background colour block",
            ui.count("public static void AddBackground") == 1 and boot.count("ShellUi.AddBackground(this)") == 1
            and all("ShellUi.AddBackground(this)" in source for source in pages.values()),
            "AddBackground called by all five pages",
        )

        # 7. The error page is itself guarded and names the failure.
        self.check(
            "ShowFatal draws the exception type and guards its own drawing",
            "SHELL BOOT FAILED" in ui and ui.count("catch (Exception") >= 2 and "GetType().Name" in ui,
            "ASCII page with the type, message and 3 frames",
        )

        # 8. The headless smoke path exists and is fully disclosed (docs/SHELL-SMOKE.md lists every switch).
        self.check(
            "IosBoot has a --smoke mode that instantiates all pages, measures, and quits with a code",
            '--smoke' in boot and "RunSmoke" in boot and "MeasureSmokeLayout" in boot and "GetTree().Quit(" in boot,
            "RunSmoke + MeasureSmokeLayout + Quit(code)",
        )
        paths = self.read(str(shell / "ShellPaths.cs"))
        self.check(
            "The Documents directory can be redirected for a smoke run",
            "--documents=" in paths and "DocumentsFlag" in paths,
            "--documents=<dir> override",
        )
        self.check(
            "The font can be named or forced for a smoke run",
            "--font-file=" in theme and "--font-none" in theme,
            "--font-file= / --font-none switches",
        )
        try:
            doc = self.read("docs/SHELL-SMOKE.md")
            self.check(
                "docs/SHELL-SMOKE.md documents the gate and the stubs",
                "Gate rule" in doc and "--font-none" in doc and "--documents=" in doc
                and "--font-file=" in doc and "does not prove" in doc,
                "gate rule, three switches, and the device-only caveat",
            )
        except FileNotFoundError:
            self.check("docs/SHELL-SMOKE.md documents the gate and the stubs", False, "missing docs/SHELL-SMOKE.md")

        # 9. The in-app import: entry, picker fallback, staging copy, and the reference native bridge.
        panel = self.read(str(shell / "ImportPanel.cs"))
        self.check(
            "ImportPanel has an ASCII [Import] entry and a picker fallback",
            '"[Import]"' in panel and "[Use path]" in panel and "Engine.HasSingleton" in panel,
            "[Import] + [Use path] + Engine.HasSingleton check",
        )
        self.check(
            "The import runs off the render thread and is cancellable",
            "Task.Run(" in panel and "CancellationTokenSource" in panel and "CallDeferred" in panel,
            "worker copy + cancellation + deferred UI update",
        )
        importer = self.read("platform/ios/Ome.Platform.Ios/GameLibrary/GameImporter.cs")
        self.check(
            "The import stages, verifies, then renames (never a half install)",
            ".importing-" in self.read("platform/ios/Ome.Platform.Ios/GameLibrary/GameImport.cs")
            and "MoveDirectory" in importer and "verify(plan.Staging)" in importer,
            "staging dir + verification + rename",
        )
        bridge = self.read("platform/ios/native/DocumentPicker/README.md")
        self.check(
            "The native folder picker is documented as a build dependency",
            "UIDocumentPickerViewController" in bridge and "UIFileSharingEnabled" in bridge
            and "reference implementation" in bridge,
            "bridge contract, plist keys, and its status",
        )

        # 10. The font-noise control experiment is in the tree, so the gate can always answer "whose noise is it".
        try:
            probe = self.read("tools/shell/font-probe/probe.gd")
            self.check(
                "The font control probe exists (bare project, default theme font)",
                "Label.new()" in probe and "get_system_font_path" in probe and "quit(0)" in probe,
                "tools/shell/font-probe/probe.gd",
            )
        except FileNotFoundError:
            self.check("The font control probe exists (bare project, default theme font)", False,
                       "missing tools/shell/font-probe/probe.gd")

        # 11. The FreeType waiver is conditional: per pattern, empty path only, and only with this run's probe evidence.
        smoke = self.read("tools/shell/smoke-shell.py")
        self.check(
            "The FreeType waiver is conditional on the same run's probe, per pattern",
            "def judge_waivable(" in smoke
            and "for name, pattern in WAIVABLE.items()" in smoke
            and "if kind not in reproduced:" in smoke
            and "self.waived_counts" in smoke,
            "judge_waivable(reproduced patterns) + per-pattern waived counters",
        )
        self.check(
            "A FreeType line with a named path is never waived",
            re.search(r'if "FreeType" in line:\s*\n\s*unwaived\.append\(line\)', smoke) is not None,
            "every non-waivable FreeType line lands in unwaived",
        )
        self.check(
            "The font-cache companion needs its cause in the same output",
            "require_freetype_sibling" in smoke and "has_empty_path_sibling" in smoke,
            "companion waived only next to an empty-path line",
        )
        self.check(
            "The summary counts both waiver kinds",
            'f"{name}={self.waived_counts[name]}"' in smoke,
            "waived: freetype-empty-path=N, ensure-cache-for-size=M",
        )
        self.check(
            "The generic ERROR check subtracts the same waived set as the dedicated ones",
            "def judge_run(" in smoke and "verdict.generic_ok" in smoke
            and re.search(r"generic_errors = \[line for line in lines\s*\n\s*if line\.lstrip\(\)\.startswith\(ERROR_PREFIX\) and line not in waived_lines\]", smoke) is not None,
            "one Verdict, one waived set, used by all three checks",
        )

        # 12. Screen adaptation: logical units, a safe-area inset, and a gate that measures the layout.
        project = self.read("overlay/godot/shell/project.godot")
        self.check(
            "The shell project stretches a logical canvas and locks landscape",
            'window/stretch/mode="canvas_items"' in project
            and 'window/stretch/aspect="expand"' in project
            and "window/size/viewport_width=1280" in project
            and "window/size/viewport_height=720" in project
            and "window/handheld/orientation=0" in project,
            "canvas_items + expand + 1280x720 + landscape",
        )
        safe = self.read(str(shell / "ShellSafeArea.cs"))
        self.check(
            "The safe area is read once, with an empty-rect fallback and a logged reason",
            "GetDisplaySafeArea()" in safe and "Vector4.Zero" in safe and "safe-area source=" in safe,
            "Insets() converts device pixels and logs its source",
        )
        self.check(
            "Every page's column is inset by the safe area",
            self.read(str(shell / "ShellUi.cs")).count("ShellSafeArea.Insets(page)") == 2
            and all("ShellUi.AddLayout(this)" in source or "ShellUi.AddScrollingLayout(this)" in source
                    for source in [self.read(str(shell / f"{name}.cs"))
                                   for name in ("GameLibraryScreen", "SettingsScreen", "PreviewScreen",
                                                "FontCoverageScreen")]),
            "AddLayout / AddScrollingLayout used by all pages",
        )
        self.check(
            "The smoke measures the layout and asserts the bottom navigation",
            "MeasureSmokeLayout" in boot and "nav_bottom=" in boot and "nav_limit" in boot
            and "SubViewport" in boot,
            "MeasureSmokeLayout: rects, nav_bottom vs nav_limit, at the requested logical size",
        )
        self.check(
            "The layout rule judges fixed chrome and only the width of scroll content",
            "JudgeFixed(" in boot and "JudgeScroll(" in boot and "content-too-wide" in boot
            and "layout-violation" in boot,
            "fixed rows must be inside the safe area; scrolled rows are judged by width, and violations are named",
        )
        self.check(
            "The status page's action row wraps on a narrow screen",
            "HFlowContainer" in self.read(str(shell / "StatusScreen.cs")),
            "HFlowContainer for the five actions",
        )
        self.check(
            "The preview page scrolls as a whole (no nested scroll)",
            "ShellUi.AddScrollingLayout(this)" in self.read(str(shell / "PreviewScreen.cs"))
            and "new ScrollContainer" not in self.read(str(shell / "PreviewScreen.cs"))
            and "FitContent = true" in self.read(str(shell / "PreviewScreen.cs")),
            "PreviewScreen: AddScrollingLayout, the body label grows the column instead of owning a second scroll",
        )
        library_screen = self.read(str(shell / "GameLibraryScreen.cs"))
        self.check(
            "The library card fills its row and keeps [Enter] out of the text",
            'Name = "Card"' in library_screen
            and "title.SizeFlagsHorizontal = SizeFlags.ExpandFill;" in library_screen
            and "open.SizeFlagsHorizontal = SizeFlags.ShrinkEnd;" in library_screen
            and "open.SizeFlagsVertical = SizeFlags.ShrinkBegin;" in library_screen,
            "card + header expand; the wrapped title expands; the [Enter] button keeps its own size at the row top",
        )
        self.check(
            "The smoke measures the library card's geometry",
            "MeasureCards(" in boot and "title_ratio=" in boot and "overlaps=" in boot
            and "clipped=" in boot and 'card_geometry=True' in smoke,
            "[smoke] card page=… line: width vs column, title share, [Enter] intersections, clipped labels",
        )
        # 19. The on-screen control pad (#W248): one table, every press really injected, attached above the engine.
        pad = self.read(str(shell / "ControlPad.cs"))
        pad_table = self.read("platform/ios/Ome.Platform.Ios/ControlPad/ControlPadLayout.cs")
        self.check(
            "The control pad's buttons live in one table, not in the UI code",
            "PadButton(" in pad_table and "PadButton(" not in pad
            and "ControlPadLayout.Page(" in pad and "ControlPadLayout.Find(" not in pad
            and pad_table.count('new("') >= 50,
            f"{pad_table.count(chr(34) + 'new(' + chr(34))} buttons in ControlPadLayout; the panel only lays them out",
        )
        self.check(
            "Every pad press is injected through Godot's own input entry",
            "Input.ParseInputEvent(" in pad and "InputEventKey" in pad
            and "InputEventMouseButton" in pad and "MouseButton.WheelUp" in pad
            and "[pad] " in pad,
            "Input.ParseInputEvent: key (physical + unicode), mouse button and wheel, each logged as [pad]",
        )
        self.check(
            "The pad is added above the engine, and collapsing releases a held key",
            "page.AddChild(engine)" in self.read(str(shell / "EngineHandover.cs"))
            and self.read(str(shell / "EngineHandover.cs")).index("page.AddChild(engine)")
                < self.read(str(shell / "EngineHandover.cs")).index("new ControlBar()")
            and "_session.ReleaseAll()" in pad,
            "EngineHandover: engine first, pad after it; SetExpanded(false) sends the key-up of anything held",
        )
        self.check(
            "The gate measures the pad's two states and exercises every button",
            '"--smoke-pad"' in smoke and "def check_pad(" in smoke and "pad expanded panel=" in boot
            and "pad collapsed toggle=" in boot and "pad-violation" in boot,
            "cases M/N: collapsed inside the safe area and out of the dialogue band; expanded panel and cells inside, no overlap",
        )
        # 20. The floating control bar (#W257): one model, glass style, the four menu items, and the gate.
        bar = self.read(str(shell / "ControlBar.cs"))
        bar_model = self.read("platform/ios/Ome.Platform.Ios/ControlBar/ControlBarModel.cs")
        self.check(
            "The bar's rules live in the platform model, not in the scene",
            "ControlBarModel.Snap(" in bar and "ControlBarModel.Rect(" in bar
            and "ControlBarModel.LiftAboveBand(" in bar and "ControlBarModel.Resolve(" in bar
            and "public static BarPlacement Snap(" in bar_model,
            "snap / rect / band lift / gesture resolve come from ControlBarModel (unit-tested)",
        )
        self.check(
            "The bar keeps its placement and the cursor speed on disk",
            "user://control-bar.cfg" in bar and "ControlBarModel.Format(_placement)" in bar
            and "ControlBarModel.ParseSpeed(" in bar and "StoreString(" in bar,
            "user://control-bar.cfg: placement=… / speed=… / mouse-mode=…",
        )
        self.check(
            "The long-press menu offers exactly the four items",
            "ControlBarModel.Menu" in bar and "LongPressSeconds" in bar
            and "BarMenuItem.Hide" in bar and "BarMenuItem.Exit" in bar
            and 'BarMenuItem.Exit => "退出游戏"' in bar_model,
            "隐藏控制 / 退出游戏 / 鼠标模式 / 键盘, opened by a 0.5 s hold",
        )
        self.check(
            "Hiding can be undone by a downward swipe anywhere",
            "RestoreSwipePixels" in bar and "Restore()" in bar and "[bar] restored=1" in bar,
            "the bar's _Input watches a downward swipe while hidden: no button left to press",
        )
        self.check(
            "The glass style has a value document and no shader-only path",
            (self.repo / "docs" / "CONTROL-PAD-STYLE.md").is_file()
            and "GlassFill" in bar
            and "BackBufferCopy" in (self.repo / "docs" / "CONTROL-PAD-STYLE.md").read_text(encoding="utf-8")
            and "降级" in (self.repo / "docs" / "CONTROL-PAD-STYLE.md").read_text(encoding="utf-8"),
            "CONTROL-PAD-STYLE.md: colours, radii, borders, spacing, and the documented blur fallback",
        )
        self.check(
            "The gate proves snapping, persistence, hide/swipe, the menu, mouse mode and exit",
            '"--smoke-bar"' in smoke and "def check_bar(" in smoke and "bar persisted=" in bar
            and "bar snap-right=" in bar and "bar gesture " in bar and "bar exit confirm=" in bar,
            "cases O/P exercise the bar through the methods the screen uses",
        )

        self.check(
            "The [Enter] case branches on the project, and the project can be named",
            "[smoke] L engine-shipped=" in boot and "no-fake-start" in boot and "launch+attach" in boot
            and "expectations=launch+attach" in smoke and "expectations=no-fake-start" in smoke
            and '"--project"' in smoke and "shell_src = Path(arguments.project)" in smoke,
            "default: shell-only project → no fake start; --project <single package> → launch+attach",
        )

        self.check(
            "The gate runs the layout cases at two logical sizes",
            'logical_size="1280x720"' in smoke and 'logical_size="844x390"' in smoke
            and "def check_layout(" in smoke and "every page's layout is inside the safe area" in smoke,
            "cases E/F + check_layout",
        )

        # 12b. The smoke run is isolated (#W204): private project copies, private user://, a lock only around the build.
        self.check(
            "Each smoke run gets a private work tree and project copies",
            "def copy_project(" in smoke and "use_custom_user_dir" in smoke
            and 'root / "shell"' in smoke and 'root / "probe"' in smoke
            and "documents-{" in smoke,
            "copy_project + custom user dir + per-case Documents",
        )
        self.check(
            "Only the shared dotnet build is locked, and it waits",
            "class BuildLock" in smoke and "O_CREAT | os.O_EXCL" in smoke and "time.sleep(0.5)" in smoke,
            "BuildLock: exclusive create, wait, stale takeover",
        )
        self.check(
            "A failing run prints its work directory and the failing case's output tail",
            "run-dir=" in smoke and "output line(s)" in smoke,
            "report(): run-dir + last 20 lines per failed case",
        )

        # 13. The status page and the run log (#W188): readable on a screenshot, written to Documents, crash-traced.
        status = self.read(str(shell / "StatusScreen.cs"))
        self.check(
            "The status page prints the summary, the log path and its field count",
            "[status] summary=" in status and "[status] log=" in status and "[status] ready fields=" in status,
            "three evidence lines the gate asserts on",
        )
        self.check(
            "The status page can copy the summary (no copy-path button: the user vetoed it)",
            "ClipboardSet(" in status and "[Copy summary]" in status and "[Copy log path]" not in status,
            "copy summary only",
        )
        status_logic = self.read(str(shell / "ShellStatus.cs"))
        self.check(
            "The run log is opened at startup and crash records include the log path",
            "ShellLog.Create(" in status_logic and "RecordFailure(" in status_logic
            and "[fatal] log=" in status_logic,
            "Start() creates the log; RecordFailure() writes facts, stack and path",
        )
        bundle_path = self.read("platform/ios/Ome.Platform.Ios/AppBundlePath.cs")
        self.check(
            "The bundle id falls back to the .app name and says what was missing",
            "AppBundlePath.Resolve(" in status_logic and "AppBundlePath.Unknown" in status_logic
            and "FromBundleName" in bundle_path
            and "no Info.plist next to the executable" in bundle_path,
            "platform AppBundlePath: bundle root → plist → bundle name → an honest 'unknown (…)'",
        )

        # 16. The shell hands its resolved root to the engine's startup (#W225).
        handoff = self.read("platform/ios/Ome.Platform.Ios/GameLaunchHandoff.cs")
        host = self.read("platform/ios/Host/IosHost.cs")
        self.check(
            "The shell's root reaches the engine's startup resolution",
            "public static bool HandOver(" in handoff
            and "GameLaunchHandoff.HandOver(" in self.read(str(shell / "EngineHandover.cs"))
            and "GameLaunchHandoff.GameRoot" in host
            and host.index("GameLaunchHandoff.GameRoot") < host.index(
                "ArgumentValue(commandLine, IosLaunchPlan.GameRootOption)"),
            "host: shellRoot = GameLaunchHandoff.GameRoot ?? --game-root (the root the shell chose wins)",
        )
        self.check(
            "Both shell routes hand the root over, with one log line",
            "EngineHandover.Plan(gameRoot, GameLaunchSource.Boot" in boot
            and "EngineHandover.Launcher(this)" in self.read(str(shell / "GameLibraryScreen.cs"))
            and "GameLaunchSource.Library" in self.read(str(shell / "EngineHandover.cs"))
            and "[engine] launch root=" in self.read(str(shell / "EngineHandover.cs")),
            "boot page plans directly; [Enter] goes through EngineHandover.Launcher → Plan; one launch line",
        )
        # 17. "Can I play?" is a fact about the package, not about a bridge an already-running engine registered (#W228).
        library_page = self.read(str(shell / "GameLibraryScreen.cs"))
        settings_page = self.read(str(shell / "SettingsScreen.cs"))
        self.check(
            "The library judges the engine by what the package carries",
            "bool packaged = EngineHandover.EngineShipped;" in library_page
            and "引擎：已打进本包（进入时启动）" in library_page
            and "IEngineLauncher? launcher = EngineHandover.EngineShipped" in library_page,
            "availability = res://Main.tscn; the tap uses EngineHandover.Launcher, the bridge only as a fallback",
        )
        self.check(
            "The settings page uses the same judgement",
            "EngineHandover.EngineShipped" in settings_page and "已打进本包" in settings_page,
            "settings: 已打进本包（… 进入时启动）instead of 未接入",
        )
        self.check(
            "The gate proves both sides of the [Enter] case",
            '"--smoke-enter"' in smoke and "no-fake-start" in smoke and "launch+attach" in smoke
            and "[smoke] enter-result=" in boot and "status=NotAvailable" in smoke,
            "case L: activated headlessly; the branch follows the project (shell-only vs --project)",
        )
        # 18. The engine's own log gets the milestones (#W224): script, first opcode, first text.
        diagnostics = self.read("overlay/godot/Ios/Diagnostics/Main.Diagnostics.cs")
        prologue = self.read(str(shell / "PrologueWatch.cs"))
        self.check(
            "The engine log records the script, the first opcode and the first drawn sentence",
            "EnableIosTextMilestone(" in diagnostics and "RecordFirstText(" in diagnostics
            and "StringDrawn(" in diagnostics
            and "RecordScriptLoaded(" in prologue and "RecordOpcode(" in prologue
            and "RecordScriptLoaded" in host and "RecordFirstText" in host,
            "text listener reports the first draw; the prologue watcher reports the script and its first executed step",
        )
        self.check(
            "The gate proves the hand-off, the nested form and the refusal",
            'handover="library"' in smoke and 'handover="boot"' in smoke
            and "game_link_depth=1" in smoke and "def check_handover(" in smoke,
            "cases I/J/K + check_handover: source=shell-arg, the inner root, and nothing handed over when unusable",
        )
        self.check(
            "The fatal page shows the log path",
            "ShellStatus.RecordFailure(page" in ui and "[shell] fatal log=" in ui and "log: {logPath}" in ui,
            "error page carries 'log: <path>'",
        )
        self.check(
            "The settings page opens the status page",
            'res://Status.tscn' in self.read(str(shell / "SettingsScreen.cs")),
            "[Status] button in settings",
        )
        self.check(
            "The boot navigation is pinned outside the scrolling column",
            'Name = "Content"' in boot and "new ScrollContainer" in boot
            and re.search(r'column\.AddChild\(_detail\);\s*\n[\s\S]{0,600}?layout\.AddChild\(Navigation\(\)\);', boot) is not None,
            "detail + rescan scroll; the nav row is the last child of the layout",
        )
        self.check(
            "The boot page has no import panel and offers [Rescan] instead",
            'new ImportPanel(' not in boot and '"[Rescan]"' in boot,
            "no ImportPanel on the page; a [Rescan] button is present",
        )
        self.check(
            "The Games folder is created at startup",
            "GameLibrary.EnsureGamesRoot(" in boot and "games-folder=" in boot,
            "EnsureGamesFolder() in _Ready, one log line either way",
        )
        self.check(
            "A game folder may be any name: the scan resolves the header, two levels deep",
            "GameLibraryLayout.FindGameRoot(" in self.read("platform/ios/Ome.Platform.Ios/GameLibrary/GameLibrary.cs")
            and "MaxDepth = 2" in self.read("platform/ios/Ome.Platform.Ios/GameLibrary/GameLibraryLayout.cs"),
            "FindGameRoot(entry) with MaxDepth 2",
        )
        self.check(
            "The guidance never names a fixed game folder",
            "arterial" not in self.read("platform/ios/Ome.Platform.Ios/GameLibrary/GameLibraryFlow.cs").split("Guidance(")[-1],
            "Guidance() mentions the Games folder and the two magic values, not 'arterial'",
        )

        # 15. File names are matched case-insensitively on the read side only (#W207): exact first, real name opened.
        lookup = self.read("platform/ios/Ome.Platform.Ios/GameLibrary/GameFileLookup.cs")
        self.check(
            "A file name is resolved exactly first, then by a unique lowercase match",
            "if (_files.FileExists(exact))" in lookup and "ToLowerInvariant()" in lookup
            and "names.Count > 1" in lookup,
            "exact probe -> lowercase index -> ambiguity (never a choice)",
        )
        self.check(
            "The fallback opens the real name, never the constructed one, and never changes anything",
            "match.UsedFallback" in lookup or "UsedFallback: true" in lookup,
            "GameFileMatch carries the disk name; the lookup only maps",
        )
        self.check(
            "The validator and the provider both go through the lookup",
            "GameFileLookup(root, files)" in self.read("platform/ios/Ome.Platform.Ios/GameLibrary/GameDataValidator.cs")
            and "GameFileLookup.FindIn(root, \"SYS4INI.BIN\")" in
                self.read("platform/ios/Ome.Platform.Ios/Assets/ResourceProvider.cs"),
            "validator + provider resolve names through GameFileLookup",
        )

        # 14. The status evidence must not depend on the page's chrome or on a writable Documents (#W200 determinism).
        self.check(
            "The status evidence is printed before the page's UI is built",
            re.search(r"Report\(facts\);\s*\n\s*ShellUi\.Guard\(this, \"Status\._Ready\"", status) is not None,
            "Report(facts) runs first; the UI build is guarded afterwards",
        )
        self.check(
            "The run log falls back to user:// when Documents cannot be written",
            "user://" in status_logic and "cannot write the log under" in status_logic,
            "Start() tries Documents, then user://, and logs the failure",
        )
        self.check(
            "The smoke's page line names which page failed",
            'failed=' in boot and "_smokeFailures" in boot,
            "[smoke] pages=N/6 failed=none|<page>(where)",
        )

        # 15. The Documents directory is the sandbox one (#W209): user:// only on iOS, never the .app bundle.
        paths = self.read(str(shell / "ShellPaths.cs"))
        self.check(
            "The Documents directory never comes from GetSystemDir on iOS",
            "OS.GetUserDataDir" in paths
            and re.search(r'"iOS", StringComparison\.OrdinalIgnoreCase\)\s*\n?\s*\? null', paths) is not None,
            "iOS: user-data only; the platform answer is skipped",
        )
        policy = self.read("platform/ios/Ome.Platform.Ios/DocumentsPathPolicy.cs")
        self.check(
            "A path inside an .app bundle is refused by segment",
            "DocumentsPathPolicy.Resolve(" in paths and "IsInsideAppBundle" in policy and 'EndsWith(".app"' in policy,
            "DocumentsPathPolicy refuses any *.app segment",
        )
        self.check(
            "Startup prints the resolved Documents path and its source",
            "[shell] documents=" in paths and "source=" in paths,
            "[shell] documents=<path> source=override|user-data|fallback",
        )

        return self.report()

    def report(self) -> int:
        failed = [entry for entry in self.results if not entry["ok"]]
        if "--json" in sys.argv:
            print(json.dumps({"checks": self.results, "failed": len(failed)}, indent=2))
        else:
            for entry in self.results:
                print(f"{'PASS' if entry['ok'] else 'FAIL'}  {entry['name']}  [{entry['evidence']}]")
            print(f"\n{len(self.results) - len(failed)}/{len(self.results)} checks passed")
        return 1 if failed else 0


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("--repo", default=str(Path(__file__).resolve().parents[2]))
    parser.add_argument("--json", action="store_true")
    arguments = parser.parse_args()
    return Checker(Path(arguments.repo)).run()


if __name__ == "__main__":
    raise SystemExit(main())
