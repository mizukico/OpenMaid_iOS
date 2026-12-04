# Shell headless smoke test

`tools/shell/smoke-shell.py` proves the iOS shell **boots and draws its UI** before a package is built, without a
device and without opening a window. It runs the shell's real main scene under Godot 4.7 `--headless`, so
`IosBoot._Ready` executes for real; the boot page then instantiates the other four scenes, and each one prints its own
ASCII self-check line.

**Gate rule: a shell or game package is not produced unless this script exits 0.** Run it after any font injection and
before exporting, and copy its last line (`smoke: PASS (n/m)`) into the build record.

## Run

```bash
# on a development host with the pinned toolchain (dotnet 10.0.404, Godot 4.7 mono)
py -3 tools/shell/smoke-shell.py                 # build + three cases
py -3 tools/shell/smoke-shell.py --no-build      # reuse the current build
py -3 tools/shell/smoke-shell.py --case B        # one case only
OME_GODOT=/path/to/Godot_v4.7-stable_mono_* py -3 tools/shell/smoke-shell.py
```

The editor is found through `--godot`, `OME_GODOT`, `D:\Open-work\tools\godot\**`, `REPO/tools/godot`, or `PATH`. The
Windows editor is `Godot_v4.7-stable_mono_win64_console.exe`; the version is pinned by `tools/ios/versions.lock.json`
(the macOS asset is the one CI uses, the Windows asset is verified against the same `SHA512-SUMS.txt`).

### Getting the editor on a development host

```bash
# release: https://github.com/godotengine/godot/releases/tag/4.7-stable
# 1. fetch SHA512-SUMS.txt and check it against versions.lock.json -> sumsSha256
#    (82cc4e8563f0e6edcbe1b79d1352afc441ce98e8b322b443c0e0d2717096c425)
# 2. fetch Godot_v4.7-stable_mono_win64.zip and check its sha512 against that file
#    (61b38d57e71ad03b43b71e47434f0ec141fd87e04a6021b50af31a03c28536d9c6bedbc7ec5ac14b6b4c73b44b3794093697d1e87dac9d87367ad258a56be932)
# 3. unzip to D:\Open-work\tools\godot\ (or anywhere), then:
Godot_v4.7-stable_mono_win64_console.exe --version   # 4.7.stable.mono.official.<hash>
```

## Cases

| case | command line | proves |
|------|--------------|--------|
| A | (default) | the boot page runs with whatever font the host has; empty `Documents` stops on the import guidance |
| B | `--font-none` | the "no CJK font at all" state: the ASCII guidance is shown, `hint=font-missing-cjk`, `sys=none`, nothing throws |
| C | `--font-file=<Noto Sans SC>` | an explicit font file resolves and is named in `font=` / `src=` |
| D | `--import-source=<not game data>` | the import entry exists and refuses a folder that is not game data (`[smoke] import=rejected message=…`) |
| E | `--logical-size=1280x720 --safe-area=0,0,0,24` | every page's column and rows are inside the safe area, and the bottom navigation ends above the 24-unit Home-indicator inset |
| F | `--logical-size=844x390 --safe-area=0,0,0,24` | the same on a short screen, where the settings page has to scroll instead of overflowing |
| G | `--smoke-fail=smoke.fail` | a triggered failure shows the ASCII error page, writes the facts and stack to the run log, and prints the log path |
| H | a pre-placed `Games/創刻のテスト/` folder | an arbitrarily named folder is counted by the scan (`games=1`, summary `Games: 1`), never skipped for its name |
| I | `--logical-size=1565x720 --safe-area=111,0,111,35.8` + one game in `Games/` | the phone's own geometry (iPhone 17 landscape through LiveContainer): the library card fills the content column, its wrapped title keeps the row's width, `[Enter]` intersects no text and no card label is clipped (`[smoke] card …`) |
| J | `Games/<package>/<game>/SYSTEM4.BIN` + `--smoke-handover=library` | a package copied one folder deeper: the shell hands over the **inner** layer (the one with the catalog), the engine's resolver answers `source=shell-arg` |
| K | `--smoke-handover=boot --game-root=<game>` | the boot route hands over the same root before the engine scene is attached (`[engine] launch root=… source=boot`) |
| L | `--smoke-enter` (branch follows the project) | `[Enter]` starts the engine **when the package carries one**: with the default shell-only project it asserts the opposite (nothing pretends to start an engine, the tap reports `NotAvailable`, nothing throws); with `--project` pointing at a single-package project it asserts `[engine] launch…` + `[engine] attach scene=res://Main.tscn` + `status=Started`. The run prints its branch: `[smoke] L engine-shipped=false|true expectations=…` |
| M | `--smoke-pad --logical-size=1565x720 --safe-area=111,0,111,35.8` | the control pad (#W248): the collapsed button is inside the safe area and out of the dialogue band, the expanded panel and its cells are inside and never overlap, all 55 buttons are exercised, and the character page is disabled until a text field has focus |
| N | `--smoke-pad --logical-size=844x390 --safe-area=0,0,0,24` | the same pad on a short screen, where the cells shrink instead of pushing a row outside the safe area |
| O | `--smoke-bar --logical-size=1565x720 --safe-area=111,0,111,35.8` | the floating control bar (#W257): snapping to the nearest edge, placement saved and reloaded, hide + downward swipe back, the four-item long-press menu, mouse mode's five gestures with the three saved cursor speeds, the exit question, and the bar outside the dialogue band |
| P | `--smoke-bar --logical-size=844x390 --safe-area=0,0,0,24` | the same bar on a short screen |

All cases run against an **empty, throwaway Documents directory** (`--documents=`), so the app must stop on the guidance
page instead of crashing.

## Control experiment (run automatically)

After the four cases the gate runs `tools/shell/font-probe`: a bare Godot project whose only UI is a `Label` using the
**default theme font**, with no font code of ours. It also prints `OS.GetSystemFontPath` for every family the shell
tries and what a freshly built `SystemFont` does with it.

* If the probe prints `FreeType: Error loading font`, the noise is **Godot's own** in this environment — the shell
  cannot fix it from inside, and that is the evidence for a decision about it.
* If the probe is clean (as it is on the development host), a FreeType line in a shell case means the shell's own font
  assembly created an unloadable font. That is how the v0.3.0 failure was traced: the shell used to construct a
  `SystemFont` for each candidate family; it now constructs none and reads the font file the platform names.

## The waived lines (and why they are conditional)

The gate runs on a macOS CI runner where Godot's own default theme initialises a font with an empty path, so **even the
bare probe** prints:

```
ERROR: FreeType: Error loading font: '' (face_index=0).
```

and the same load then makes the glyph cache complain:

```
ERROR: Condition "!_ensure_cache_for_size(fd, size, ffsd)" is true.
```

Neither can come from our code (the shell constructs no `SystemFont`, and every font it hands to FreeType comes from real
bytes), so the gate waives them — under four conditions, all checked in the same run:

1. **Only these two patterns** are waivable: the empty-path FreeType line and the `_ensure_cache_for_size` companion.
   The companion is matched **structurally** (the condition's function name), because Godot prints its arguments
   differently per call site and may append `Returning: false`. A FreeType line naming a file (`… font: 'Noto.ttf'`),
   or any other `ERROR:` line, is **always a failure**.
2. **The same run's probe must reproduce that pattern.** The probe runs *before* the cases and records each waivable
   pattern it printed; only those may be waived. If the probe is clean, the same case line stays a failure.
3. **The companion needs its cause in the same output**: a `_ensure_cache_for_size` line is waived only in a run that
   also printed an empty-path FreeType line — "same load" is evidence, not an assumption. A companion on its own fails.
4. **One waived set, shared by every check.** The run is classified once (`judge_run`), and the generic
   `no exceptions or script errors` check subtracts exactly the same set as the two dedicated checks — otherwise a
   waived line would pass its own check and still fail the generic one. Reported per pattern, never silent: the summary
   ends with `waived: freetype-empty-path=N, ensure-cache-for-size=M (probe reproduced: <patterns>)`; with nothing
   waived it says `…=0 … (probe clean)` or `(probe not run)` for `--no-probe`.

`--no-probe` exists to show the rule is conditional: with the probe disabled there is no evidence, so a waivable line in
a case fails. `--self-test` proves the rule without Godot:

```
PASS  empty path + probe reproduced -> waived
PASS  empty path + probe clean -> FAIL
PASS  named path + probe reproduced -> FAIL
PASS  no waivable line -> pass
PASS  companion + its cause + probe reproduced -> waived
PASS  companion + probe reproduced it, empty path clean -> FAIL
PASS  companion + probe did not reproduce it -> FAIL
self-test: PASS (7/7)
```

**When the exemption stops applying:** the day the probe no longer reproduces a pattern (a different runner, a Godot
version that fixes it), the same case line becomes a hard failure again and the gate says so — at which point the shell
is expected to be clean anyway.

## Screen adaptation (what the layout cases assert)

The shell lays out in **logical units** and the project scales them to the phone:
`window/size/viewport_width=1280`, `viewport_height=720`, `window/stretch/mode="canvas_items"`,
`window/stretch/aspect="expand"`, `window/handheld/orientation=0` (landscape, like the game).

`ShellSafeArea.Insets` reads `DisplayServer.GetDisplaySafeArea()` (device pixels) and converts it to logical units by the
ratio of the logical viewport to the screen; a platform that reports nothing yields zero insets and one log line. Every
page's column is inset by that (`ShellUi.AddLayout`), and the settings page scrolls inside it
(`ShellUi.AddScrollingLayout`) because its rows do not fit a 390-unit-tall screen.

The boot page's **navigation is pinned**: the detail and the import panel live in a `ScrollContainer` (`Content`), and
the `Navigation` row is the layout's last child — so its bottom is the layout's bottom (`viewport − margin − inset`)
whatever the content height or font metrics are. Before this split, a slightly taller content (the bundled Noto Sans SC's
metrics) pushed the row 3 units past the inset at 844×390; the gate caught it, and the split removes the whole class of
failure instead of tuning a number.

The smoke instantiates the boot scene and the four pages inside a `SubViewport` of the requested logical size (the
headless window has no size of its own), lets the containers settle, and prints one line per page:

```
[smoke] layout page=IosBoot viewport=844x390 ... safe=0,0,0,24 nav_bottom=354 nav_limit=366 judged=7 violations=0 first=none ok=true
```

**Which controls are judged.** Fixed chrome must be inside the safe area: the page's outermost column (or its scroll
container), every non-scrolling direct child of the page and of the column (title, self-check, status, bars, buttons), and
the boot page's bottom navigation (`nav_bottom <= nav_limit`). Content **inside a `ScrollContainer` is not judged
vertically** — a row that only becomes visible after scrolling is not a defect — but it is judged for **width**, because no
scroll makes a row wider than the screen reachable. Any violation is printed as
`[smoke] layout-violation page=<page> <path> in_scroll=<0|1> rect=(x,y,w,h) <reason>`, so a red run names the control and
whether a scroll wraps it.

The gate requires `ok=true` for all six pages, `layout_ok=true`, `nav_bottom <= nav_limit`, and no violation line.
`--safe-area` is a smoke-only override (logical units); on a device the real safe area is read.

**Build side (Info.plist):** `UISupportedInterfaceOrientations` and `UISupportedInterfaceOrientations~ipad` must list
only `UIInterfaceOrientationLandscapeLeft` and `UIInterfaceOrientationLandscapeRight` — no portrait entries — so iOS never
rotates the shell into a layout the gate has not measured. `UIRequiresFullScreen` may stay `true` to keep the orientation
lock on iPad.

## The status page and the run log (#W188)

The shell writes its own log to Documents/OpenMaidLogs/shell-<yyyyMMdd-HHmmss>.log (UTF-8, one line per event: startup,
page changes, exceptions) and shows the path and size on the **status page** (Status.tscn, opened from 设置/调试 →
[Status]). That page prints, and asserts on:

* one copyable summary: 0.3.0 shell | iOS 27.2.1 | 1280x720 | Games: 0 | font=Noto Sans SC/ok | pages: 4/4 ok
  (shape fixed by ShellReport.Summary, unit-tested);
* the labelled fields — version, OS, logical/pixel size, safe area, bundle id, Documents, Games (and its entries), the
  font in use with its source and glyph probe, the pages state, the log path with its size;
* the last 40 log lines, selectable;
* [Copy summary], [Copy log path], [Share log], [Refresh].

Case G triggers a failure through `ShellUi.ShowFatal`: the ASCII error page must appear, the log must contain
`[fatal] at=<where>` plus the facts and the stack, and the log path must be printed (the error page shows
`log: <path>`), so a black screen still leaves a screenshottable trail.

**Determinism (why G cannot be flaky):** the status page prints `[status] ready fields=N`, the summary and the log path
*after* gathering the facts and *before* building any UI, so the evidence does not depend on the page's chrome; the
fact-gather is guarded per call (a failed viewport read becomes `0x0`, a failed log creation falls back from
`Documents/OpenMaidLogs` to `user://OpenMaidLogs` with one warning); and every case asserts
`[smoke] pages=6/6 failed=none`, so a failing page is named in the log instead of surfacing as missing lines.

## Isolation and concurrency

Two smoke runs must be able to execute at the same time, and one run must give the same answer twice. So every
invocation gets a private work tree under `D:\Open-work\tmp\ome-smoke-<run-id>-…/`:

* `shell/` — a copy of the shell project, with **its own** `.godot` cache and its own `user://` directory
  (`config/use_custom_user_dir` + a per-run directory name in the copy's `project.godot`);
* `probe/` — a copy of the bare font probe project, likewise;
* `documents-<case>/` — a throwaway Documents directory per case;
* `logs/<case>.log` — each Godot run's raw output.

The one step two runs cannot do at once is `dotnet build` of the source project (same `obj`/`bin`); a cross-process lock
file (`ome-smoke-build.lock` in the system temp) serialises it, waits for the holder (600 s) and takes over a lock left by
a crashed holder (900 s). Everything that runs Godot is private, so the runs themselves are genuinely concurrent.

A failing run prints `[smoke] run-dir=<path>` and, for each failed case, the last 20 lines of its output with the path of
its log file; the work tree is kept on failure (and on `--keep`) for forensics, and removed on success.

Verified: two runs started at the same moment (E at 1280×720, F at 844×390) both pass, and five consecutive full runs
all print `smoke: PASS (127/127)` with the same E/F numbers.

## Assertions (159 in the current run)

1. No `SCRIPT ERROR:`, no `ERROR:`, no unhandled exception; process exit code 0; `[shell] boot ok` printed.
2. The ASCII self-check line is printed (`SHELL OK | page=…`), and never in its `selfcheck-failed` form.
3. All four pages ran: `SHELL OK | page=library|fonts|preview|settings` plus `[smoke] pages=4/4`.
4. Empty data stops on the guidance: `data=guidance` in the self-check; in case B the ASCII guidance text is printed
   (`[smoke] guidance=ascii text=NO CJK FONT …`).
5. Font state matches the case: `hint=ok` (A, C) or `hint=font-missing-cjk` (B); in case C `font=` names the family and
   `src=` names the file.
6. No `FreeType` line anywhere: a font that cannot load is an engine error, and the shell must not create one. Case B
   additionally asserts `sys=none`, i.e. no `SystemFont` object was built at all when no family resolves — the exact
   state the CI runner was in when the v0.3.0 gate failed with `ERROR: FreeType: Error loading font: ''`. The shell now
   constructs **no** `SystemFont` at all: a system font is used only by reading the file `OS.GetSystemFontPath` names
   (`File.Exists` + `FontFile.Data`), so an empty path can never be handed to FreeType.

## What is stubbed (and what is not)

Only three command-line switches exist for the smoke, and none of them changes what a device does:

* `--documents=<dir>` — points the Documents directory at a throwaway path so the run never scans a real library;
* `--font-file=<path>` — names a font directly (case C);
* `--font-none` — forces the "no CJK" decision (case B), because a desktop host's system font always has hanzi.

`OME_SMOKE_FONT=<path>` is the same override from outside: it picks the face for case C **and** for the two layout cases
(E/F), so the same gate can be re-measured with a font of different metrics without touching the repository. A face is
used only when it can draw the shell's own labels (`创`, `的`); anything else is rejected and the run reports
`src=system`, which is how the bundled `NotoSansJP-Regular.otf` shows up — it has no `创` (U+521B).

Nothing else is stubbed: the pages, the theme, the self-check and the guards all run their production code. **What this
does not prove:** iOS-only behaviour — the real `Documents` path inside the app sandbox, the iOS system-font lookup, the
LiveContainer layout, and anything visual (glyph shapes, layout on a phone screen). One real device run stays necessary
for those; this test only guarantees the shell cannot arrive on a phone with a black screen and no explanation.

## Example

```
--- B: no CJK available (simulated) ---
[shell] boot begin
[selfcheck] SHELL OK | page=boot | font=Noto Sans SC | src=none (simulated by --font-none) | glyphs=6/6 | theme=applied | sys=Noto Sans SC glyphs=6/6 | hint=font-missing-cjk
[smoke] guidance=ascii text=NO CJK FONT (see SHELL OK line) - ASCII guidance: No game data yet. …
[smoke] page=GameLibrary ok
…
[smoke] pages=4/4
smoke: PASS (28/28)
```
