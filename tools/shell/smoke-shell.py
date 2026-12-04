#!/usr/bin/env python3
"""Headless smoke test for the iOS shell: Godot 4.7 ``--headless`` only, no window, no game exe, no image rendering.

Runs the shell's real main scene (``IosBoot.tscn``) so ``IosBoot._Ready`` executes for real, has the boot page instantiate
every other page (each prints its own ASCII self-check line), and fails on any exception, ``ERROR:`` or ``SCRIPT ERROR:``.

**Every run is isolated.** Two runs must be able to execute at the same time — and a run must give the same answer twice —
so each invocation gets its own work tree under the system temp directory:

* ``<run>/shell``   — a copy of the shell project (with its own ``.godot`` cache and its own ``user://`` directory);
* ``<run>/probe``   — a copy of the bare font probe project, likewise;
* ``<run>/documents-<case>`` — a throwaway Documents directory per case;
* ``<run>/logs/<case>.log``  — the raw output of each Godot run.

The shared ``dotnet build`` of the source project is the one step that cannot be parallel (two builds would write the same
``obj``/``bin``), so it is guarded by a cross-process lock file and waited on; everything that runs Godot is private.

Cases:

  A. no bundled font, system font available      -> boot page, every page, ``hint=ok``
  B. CJK unavailable (simulated by ``--font-none``) -> ``hint=font-missing-cjk``, ASCII guidance, still no exception
  C. an explicit font file (``--font-file=``)    -> ``font=<family>``, ``hint=ok``
  D. a folder that is not game data              -> the import entry refuses it
  E. layout at 1280x720 with a 24-unit bottom inset
  F. layout at 844x390 with a 24-unit bottom inset
  G. a triggered failure leaves a crash record
  H. an arbitrary folder name in Games/ is listed (never skipped for its name)
  I. the phone's geometry (1565x720, insets 111/111/35.8) with one usable entry: the card fills its column,
     the wrapped title keeps the row's width, [Enter] intersects no label, nothing is clipped
  J. a package nested one folder deeper: the shell hands the engine the inner root (source=shell-arg)
  K. the boot route (--game-root): the same hand-off, before the engine scene is attached
  L. the single package: res://Main.tscn inside the app, no bridge yet, [Enter] starts it in-process
  M. the control pad at the phone geometry: collapsed out of the dialogue band, expanded inside the safe area,
     every button exercised, the character page disabled until a text field has focus
  N. the same pad on a short screen (844x390)
  O. the floating control bar at the phone geometry: snap, persistence, hide + swipe back, the four-item menu,
     mouse mode's five gestures and three saved speeds, the exit question, and the bar out of the dialogue band
  P. the same bar on a short screen (844x390)

Usage:
    py -3 tools/shell/smoke-shell.py                 # build + every case
    py -3 tools/shell/smoke-shell.py --no-build      # reuse the current build
    py -3 tools/shell/smoke-shell.py --case B        # one case
    py -3 tools/shell/smoke-shell.py --keep          # keep the run tree (forensics)
    py -3 tools/shell/smoke-shell.py --godot <exe>   # name the Godot 4.7 editor
    py -3 tools/shell/smoke-shell.py --self-test     # prove the FreeType waiver rule (no Godot needed)

Exit code 0 only when every assertion passes; the last line is ``smoke: PASS (n/m)`` (or ``FAIL``), with the run's private
directory printed when anything failed.
"""

from __future__ import annotations

import argparse
import json
import os
import re
import shutil
import subprocess
import sys
import tempfile
import time
import uuid
from dataclasses import dataclass, field
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
SHELL_SRC = REPO / "overlay/godot/shell"
PROBE_SRC = REPO / "tools/shell/font-probe"
PRESET = "res://IosBoot.tscn"

#: Lines that make a run a failure regardless of what else it printed.
FATAL = ("SCRIPT ERROR:", "Unhandled exception", "System.InvalidOperationException")

#: Godot prints engine errors with this prefix; the shell must produce none.
ERROR_PREFIX = "ERROR:"

#: The lines the gate may waive — each only when the same run's probe reproduced **that** pattern. Both are symptoms of
#: the same thing on a runner with no usable font: Godot's default theme starts with an empty font path, the font fails
#: to load, and the glyph cache then complains. Patterns are structural, not literal: the cache condition prints its
#: arguments differently per call site (`fd, size, ffsd`, or other values) and may append `Returning: false`, so the
#: function name is what identifies it. A FreeType error naming a real file, or any other ERROR line, is never waivable.
WAIVABLE = {
    "freetype-empty-path": re.compile(r"FreeType: Error loading font: ''"),
    "ensure-cache-for-size": re.compile(r'Condition "!_ensure_cache_for_size\('),
}

#: The companion's identifying pattern, for its own check.
COMPANION = WAIVABLE["ensure-cache-for-size"]


def classify(line: str) -> str | None:
    """The waivable kind a line belongs to, or None."""
    return next((name for name, pattern in WAIVABLE.items() if pattern.search(line)), None)


def judge_waivable(lines: list[str], reproduced: set[str], require_freetype_sibling: bool = True) -> tuple[list[str], dict[str, list[str]]]:
    """Splits waivable-pattern lines into (unwaived, waived-by-pattern).

    A line is waived only when the probe reproduced that same pattern in this run. The font-cache companion line is
    additionally required to sit in a run that also printed an empty-path FreeType line (its cause) — "same source" is
    evidence, not an assumption.

    Args:
        lines: the run's output lines.
        reproduced: the pattern names the probe printed in this run.
        require_freetype_sibling: whether the companion needs an empty-path line in the same output.
    """
    waived: dict[str, list[str]] = {name: [] for name in WAIVABLE}
    unwaived: list[str] = []
    has_empty_path_sibling = any(WAIVABLE["freetype-empty-path"].search(line) for line in lines)

    for line in lines:
        kind = classify(line)
        if kind is None:
            # Any other font error (a real path, a different message) is never waivable, and must not slip through just
            # because it does not match a waivable pattern.
            if "FreeType" in line:
                unwaived.append(line)
            continue

        if kind not in reproduced:
            unwaived.append(line)
            continue

        if kind == "ensure-cache-for-size" and require_freetype_sibling and not has_empty_path_sibling:
            unwaived.append(line)          # the companion without its cause: not the same load, so not waived
            continue

        waived[kind].append(line)

    return unwaived, waived


@dataclass
class Verdict:
    """One run's judgement: the generic ERROR check and the two dedicated ones share one waived set."""

    fatal: list[str]
    generic_errors: list[str]
    unwaived_freetype: list[str]
    unwaived_companion: list[str]
    waived: dict[str, list[str]]
    waived_lines: set[str]

    @property
    def generic_ok(self) -> bool:
        return not self.fatal and not self.generic_errors


def judge_run(lines: list[str], reproduced: set[str]) -> Verdict:
    """Classifies a run once, so every check — including the generic `ERROR:` one — subtracts the same waived set."""
    _unwaived, waived = judge_waivable(lines, reproduced)
    waived_lines = {line for group in waived.values() for line in group}
    fatal = [line for line in lines if any(token in line for token in FATAL)]
    # The generic check is "every ERROR line except the waived ones": the same set the dedicated checks use.
    generic_errors = [line for line in lines
                      if line.lstrip().startswith(ERROR_PREFIX) and line not in waived_lines]
    unwaived_freetype = [line for line in lines if "FreeType" in line and line not in waived_lines]
    companion_lines = [line for line in lines if COMPANION.search(line)]
    unwaived_companion = [line for line in companion_lines if line not in waived_lines]
    return Verdict(fatal, generic_errors, unwaived_freetype, unwaived_companion, waived, waived_lines)


#: Fonts that cover the game's characters, used by case C; the first one that exists wins. Read-only, shared safely.
DEFAULT_FONTS = (
    Path(r"D:\Open-work\bots\build\overlay\godot\shell\Assets\fonts\NotoSansSC-Regular.otf"),
    REPO / "overlay/godot/shell/Assets/fonts/NotoSansSC-Regular.otf",
    REPO.parent / "artifacts/fonts/NotoSansSC-Regular.otf",
)

PAGES = ("boot", "library", "fonts", "preview", "settings", "status")

#: The pages the layout measurement covers (the boot scene plus its five pages).
LAYOUT_PAGES = ("IosBoot", "GameLibrary", "FontCoverage", "Preview", "Settings", "Status")


@dataclass
class Case:
    name: str
    arguments: list[str] = field(default_factory=list)
    expect_hint: str = "ok"
    expect_ascii_guidance: bool = False
    expect_font_family: bool = False
    expect_import: bool = False
    expect_fatal: str | None = None
    expect_unknown_folder: bool = False
    expect_guidance: bool = True
    logical_size: str | None = None
    safe_area: str | None = None
    card_geometry: bool = False
    #: How deep the game root sits under Games/ (0 = Games/<name>, 1 = Games/<package>/<name>).
    game_link_depth: int = 0
    #: Which route the case exercises for the shell → engine root hand-off (#W225): "library", "boot" or None.
    handover: str | None = None
    #: Whether the run triggers the library's [Enter] path (headless has no pointer).
    enter: bool = False
    #: Whether the run measures and exercises the on-screen control pad (#W248).
    pad: bool = False
    #: Whether the run exercises the floating control bar (#W257).
    bar: bool = False


CASES = {
    "A": Case("A: no data, system font"),
    "B": Case("B: no CJK available (simulated)", ["--font-none"], expect_hint="font-missing-cjk",
              expect_ascii_guidance=True),
    "C": Case("C: explicit font file", [], expect_hint="ok", expect_font_family=True),
    "D": Case("D: import entry refuses a folder that is not game data", [], expect_import=True),
    # The layout cases: a phone-shaped bottom inset (the Home indicator) at the project's logical size and on a short
    # screen. Fixed chrome must be inside the safe area and the boot navigation must end above the inset.
    "E": Case("E: layout at 1280x720 with a 24-unit bottom inset", logical_size="1280x720", safe_area="0,0,0,24"),
    "F": Case("F: layout at 844x390 with a 24-unit bottom inset", logical_size="844x390", safe_area="0,0,0,24"),
    # The crash path: the ASCII error page must appear, the facts and stack must reach the run log, and the path shown.
    "G": Case("G: a triggered failure leaves a crash record", ["--smoke-fail=smoke.fail"], expect_fatal="smoke.fail"),
    # An arbitrarily named game folder already in Games/ (no header inside): the scan must count it, not skip it, and
    # its root must never be handed to the engine.
    "H": Case("H: an arbitrary folder name in Games/ is listed", expect_unknown_folder=True, expect_guidance=False,
              handover="library"),
    # The device geometry (#W213): iPhone 17 in landscape through LiveContainer — 1565x720 logical, notch and Home
    # indicator insets — with one usable entry in Games/, which is where the library card collapsed on the phone.
    "I": Case("I: device geometry 1565x720, one usable library card", logical_size="1565x720",
              safe_area="111,0,111,35.8", expect_guidance=False, card_geometry=True, handover="library"),
    # The nested package form (#W225): Games/<any name>/<game>/SYSTEM4.BIN — the shell must hand the engine the *inner*
    # layer (the one with the catalog), not the folder the player copied.
    "J": Case("J: a package nested one level down hands over the inner root", expect_guidance=False,
              card_geometry=True, game_link_depth=1, handover="library"),
    # The boot route (#W225): the app is started with --game-root and goes straight to the engine.
    "K": Case("K: the boot route hands over the same root", logical_size="1565x720", safe_area="111,0,111,35.8",
              expect_guidance=False, card_geometry=True, handover="boot"),
    # The single package (#W228): res://Main.tscn is inside the app, no launcher bridge exists yet, and the tap on
    # [Enter] must start the engine in-process. app-v0.3.5 showed "引擎：未接入" and a tap that did nothing.
    # L branches on the environment (#W260): in the default shell-only project the engine is absent and nothing may
    # pretend to start it; with --project pointing at a single-package project the full launch/attach path is asserted.
    "L": Case("L: [Enter] starts the engine when the package carries one", expect_guidance=False, card_geometry=True,
              enter=True),
    # The on-screen control pad (#W248): the phone's own geometry and a short screen; the collapsed button must stay out
    # of the dialogue band, the expanded panel and every button must sit inside the safe area and not overlap.
    "M": Case("M: control pad at the phone geometry", logical_size="1565x720", safe_area="111,0,111,35.8",
              expect_guidance=False, pad=True),
    "N": Case("N: control pad on a short screen", logical_size="844x390", safe_area="0,0,0,24",
              expect_guidance=False, pad=True),
    # The floating control bar (#W257): snapping, persistence, hide + swipe back, the four-item menu, mouse mode with
    # its five gestures, the exit question, and the phone's own geometry.
    "O": Case("O: control bar at the phone geometry", logical_size="1565x720", safe_area="111,0,111,35.8",
              expect_guidance=False, bar=True),
    "P": Case("P: control bar on a short screen", logical_size="844x390", safe_area="0,0,0,24",
              expect_guidance=False, bar=True),
}


class BuildLock:
    """A cross-process lock file around the shared ``dotnet build`` (the one step two runs cannot do at once)."""

    def __init__(self, path: Path, timeout: float = 600.0, stale: float = 900.0) -> None:
        self.path = path
        self.timeout = timeout
        self.stale = stale

    def __enter__(self) -> "BuildLock":
        deadline = time.monotonic() + self.timeout
        while True:
            try:
                handle = os.open(self.path, os.O_CREAT | os.O_EXCL | os.O_WRONLY)
                os.write(handle, str(os.getpid()).encode("ascii"))
                os.close(handle)
                return self
            except FileExistsError:
                try:
                    if time.time() - self.path.stat().st_mtime > self.stale:
                        self.path.unlink(missing_ok=True)      # a crashed holder must not block forever
                        continue
                except FileNotFoundError:
                    continue
                if time.monotonic() > deadline:
                    raise TimeoutError(f"the build lock was held for {self.timeout:.0f}s: {self.path}")
                time.sleep(0.5)

    def __exit__(self, *_exc) -> None:
        try:
            self.path.unlink()
        except FileNotFoundError:
            pass


class RunPaths:
    """One run's private work tree: project copies, per-case Documents, per-case logs."""

    def __init__(self, root: Path, run_id: str) -> None:
        self.root = root
        self.run_id = run_id
        self.shell = root / "shell"
        self.probe = root / "probe"
        self.logs = root / "logs"

    def documents(self, case: str) -> Path:
        return self.root / f"documents-{case}"

    def junk(self, case: str) -> Path:
        return self.root / f"import-junk-{case}"

    def case_log(self, case: str) -> Path:
        return self.logs / f"{case}.log"


def copy_project(source: Path, target: Path, run_id: str, project_name: str) -> None:
    """Copies a project into the run tree and gives it a private ``user://`` directory.

    The copy is what makes two concurrent runs safe: each gets its own ``.godot`` cache and its own ``user://``, while the
    old build's ``obj`` directory (rebuild noise) is skipped. The user directory is renamed because Godot derives
    ``user://`` from the project name, which would otherwise be shared by every run of the same project.
    """
    if target.exists():
        shutil.rmtree(target)
    shutil.copytree(source, target, ignore=shutil.ignore_patterns("obj"))
    project = target / "project.godot"
    text = project.read_text(encoding="utf-8")
    marker = f'config/name="{project_name}"'
    if marker not in text:
        raise RuntimeError(f"{project} does not name the project '{project_name}'")
    text = text.replace(marker, marker + "\nconfig/use_custom_user_dir=true\n"
                                       + f'config/custom_user_dir_name="ome-smoke-{run_id}"')
    project.write_text(text, encoding="utf-8")


class Smoke:
    def __init__(self, godot: Path, run: RunPaths, frames: int, timeout: float) -> None:
        self.godot = godot
        self.run = run
        self.frames = frames
        self.timeout = timeout
        self.results: list[tuple[str, bool, str]] = []
        self.evidence = ""
        #: Which waivable patterns the bare-project probe reproduced in this run (the waiver's evidence, per pattern).
        self.probe_patterns: set[str] = set()
        #: Whether the probe was run at all (`--no-probe` disables it, and with it any waiver).
        self.probe_run = False
        #: How many lines the waiver covered, per pattern.
        self.waived_counts: dict[str, int] = {name: 0 for name in WAIVABLE}
        #: The raw output of each case, for the failure diagnostics.
        self.case_outputs: dict[str, list[str]] = {}
        #: What the card case put in Games/, printed with the run's evidence.
        self.card_fixture = ""
        #: The game root the card case linked (None when this host has no game data).
        self.card_fixture_root: Path | None = None
        #: Whether the fixture is a real, usable install.
        self.card_fixture_usable = False

    def check(self, name: str, ok: bool, evidence: str) -> None:
        self.results.append((name, bool(ok), evidence))

    def prepare_card_fixture(self, documents: Path, depth: int = 0) -> None:
        """Puts one game under ``Games/`` for the card and hand-off cases (#W213, #W225).

        The real data directory is linked, not copied and not modified (read-only usage, exactly as a device would read
        it), so the entry is a *usable* one with the real fingerprint. ``depth=1`` builds the nested package form
        (``Games/<package>/<game>/SYSTEM4.BIN``), which is what the hand-off must resolve to the inner layer. Without the
        data on this host the case still runs: an arbitrary folder builds a card too, and the hand-off then has nothing
        usable to hand over — which the case asserts as well.
        """
        games = documents / "Games"
        games.mkdir(parents=True, exist_ok=True)
        link = games / "真机几何" if depth == 0 else games / "我的包" / "創刻の脉动"
        link.parent.mkdir(parents=True, exist_ok=True)
        source = Path(os.environ.get("OME_GAME_DATA", r"F:\download\CKDDM"))
        made = False
        if source.is_dir():
            try:
                if os.name == "nt":
                    completed = subprocess.run(
                        ["cmd", "/c", "mklink", "/J", str(link), str(source)],
                        capture_output=True, text=True, encoding="utf-8", errors="replace")
                    made = completed.returncode == 0 and link.exists()
                else:
                    os.symlink(source, link, target_is_directory=True)
                    made = True
            except OSError:
                made = False

        if not made:
            link.mkdir(parents=True, exist_ok=True)
            (link / "foo.exe").write_text("not a game header", encoding="utf-8")

        self.card_fixture_root = link if made else None
        self.card_fixture_usable = made
        self.card_fixture = f"{link} -> {source if made else 'synthetic (no game data on this host)'}"
        print(f"  card fixture: {self.card_fixture}")

    def check_handover(self, key: str, lines: list[str], case: Case) -> None:
        """Asserts the shell hands the engine the resolved root, and the engine's resolver takes it (#W225)."""
        planned = next((line for line in lines if line.startswith("[smoke] handover route=")), "")
        decision = next((line for line in lines if line.startswith("[smoke] handover decision")), "")
        launch = next((line for line in lines if line.startswith("[engine] launch root=")), "")

        def field(line: str, name: str) -> str:
            match = re.search(rf"{name}=(\S+)", line)
            return match.group(1) if match else ""

        if self.card_fixture_usable and self.card_fixture_root is not None:
            root = str(self.card_fixture_root)
            self.check(f"{key} the shell logs the root it hands over",
                       bool(launch) and field(launch, "root").lower() == root.lower()
                       and field(launch, "source") == case.handover,
                       launch or "no [engine] launch line")
            self.check(f"{key} the engine's resolver takes the shell's root",
                       field(decision, "chosen").lower() == root.lower()
                       and field(decision, "source") == "shell-arg" and "can-start=yes" in decision,
                       decision or "no handover decision line")
        else:
            # No real data on this host: the fixture has no catalog, so nothing may be handed over and the engine
            # stays on its guidance screen instead of starting on a folder it cannot use.
            self.check(f"{key} an unusable folder is never handed over",
                       "planned=no" in planned and not launch and "can-start=no" in decision,
                       planned or "no handover line")

    def run_case(self, key: str) -> None:
        case = CASES[key]
        documents = self.run.documents(key)
        documents.mkdir(parents=True, exist_ok=True)
        arguments = [str(self.godot), "--headless", "--path", str(self.run.shell), "--quit-after", str(self.frames),
                     "--", "--smoke", f"--documents={documents}", *case.arguments]
        if case.expect_font_family:
            font = Path(os.environ["OME_SMOKE_FONT"]) if os.environ.get("OME_SMOKE_FONT") else next(
                (candidate for candidate in DEFAULT_FONTS if candidate.is_file()), None)
            if font is None or not font.is_file():
                self.check(f"{key} font file present", False, "no Noto Sans SC found; set OME_SMOKE_FONT")
                return
            arguments.append(f"--font-file={font}")
            self.check(f"{key} font file present", True, str(font))

        if case.expect_unknown_folder:
            # An arbitrarily named folder (Japanese, no header) already in Games/: the scan must count it and keep it.
            unknown = documents / 'Games' / '創刻のテスト'
            unknown.mkdir(parents=True, exist_ok=True)
            (unknown / 'foo.exe').write_text('not a game header', encoding='utf-8')

        if case.card_geometry:
            self.prepare_card_fixture(documents, case.game_link_depth)

        if case.handover:
            arguments.append(f"--smoke-handover={case.handover}")
            if case.handover == "boot" and self.card_fixture_root is not None:
                # The boot route starts from the argument the build hands the app, so the case gives the same one.
                arguments.append(f"--game-root={self.card_fixture_root}")

        if case.enter:
            arguments.append("--smoke-enter")

        if case.pad:
            arguments.append("--smoke-pad")

        if case.bar:
            arguments.append("--smoke-bar")


        if case.expect_import:
            junk = self.run.junk(key)
            junk.mkdir(parents=True, exist_ok=True)
            (junk / "not-a-game.txt").write_text("not game data\n", encoding="utf-8")
            arguments.append(f"--import-source={junk}")

        if case.logical_size:
            arguments.append(f"--logical-size={case.logical_size}")
            # When the build injected the font, the layout cases run with it: its metrics are what pushed the nav past
            # the inset on the device, so the gate must measure that font when it is there (and still pass without it).
            # ``OME_SMOKE_FONT`` wins, so the same gate can be re-measured with another face (e.g. Noto Sans JP) without
            # touching the repository: the metrics question must be answered, not assumed.
            chosen = Path(os.environ["OME_SMOKE_FONT"]) if os.environ.get("OME_SMOKE_FONT") else None
            available_font = chosen if chosen is not None and chosen.is_file() else next(
                (candidate for candidate in DEFAULT_FONTS if candidate.is_file()), None)
            if available_font is not None:
                arguments.append(f"--font-file={available_font}")
        if case.safe_area:
            arguments.append(f"--safe-area={case.safe_area}")

        try:
            # Godot writes UTF-8; decoding with the host locale (GBK on a Chinese Windows) would lose the run's
            # Chinese messages — and with them the very lines this gate asserts on.
            completed = subprocess.run(arguments, cwd=str(self.run.shell), capture_output=True, text=True,
                                       encoding="utf-8", errors="replace", timeout=self.timeout)
        except subprocess.TimeoutExpired:
            self.check(f"{key} finished", False, f"timeout after {self.timeout}s")
            return


        output = (completed.stdout or "") + (completed.stderr or "")
        lines = [line for line in output.splitlines() if line.strip()]
        self.evidence = output
        self.case_outputs[key] = lines
        try:
            self.run.case_log(key).write_text(output, encoding="utf-8")
        except OSError:
            pass

        # 1. No exception / engine error / script error, and a clean exit code. The generic ERROR check and the two
        # dedicated ones share one classification of this run, so the waived set is subtracted everywhere at once.
        verdict = judge_run(lines, self.probe_patterns)
        for name, group in verdict.waived.items():
            self.waived_counts[name] += len(group)
        failures = verdict.fatal + verdict.generic_errors
        self.check(f"{key} no exceptions or script errors", verdict.generic_ok,
                   failures[0][:180] if failures else "no SCRIPT ERROR / ERROR / unhandled exception")
        self.check(f"{key} exit code 0", completed.returncode == 0, f"exit {completed.returncode}")
        if verdict.unwaived_freetype:
            detail = verdict.unwaived_freetype[0][:180]
        elif verdict.waived["freetype-empty-path"]:
            detail = f"waived {len(verdict.waived['freetype-empty-path'])} empty-path line(s) (probe reproduced)"
        else:
            detail = "no FreeType lines"
        self.check(f"{key} no unwaived FreeType errors", not verdict.unwaived_freetype, detail)

        if verdict.unwaived_companion:
            detail = verdict.unwaived_companion[0][:180]
        elif verdict.waived["ensure-cache-for-size"]:
            detail = (f"waived {len(verdict.waived['ensure-cache-for-size'])} companion line(s) "
                      "(same load as the empty-path line, probe reproduced)")
        else:
            detail = "no font-cache lines"
        self.check(f"{key} no unwaived font-cache errors", not verdict.unwaived_companion, detail)
        self.check(f"{key} boot completed", "[shell] boot ok" in output,
                   "found '[shell] boot ok'" if "[shell] boot ok" in output else "no boot ok marker")

        # 2. The ASCII self-check line is printed for the boot page and every page.
        selfcheck = [line for line in lines if "SHELL OK" in line]
        self.check(f"{key} self-check printed", bool(selfcheck), f"{len(selfcheck)} SHELL OK line(s)")
        self.check(f"{key} self-check has no selfcheck-failed", "selfcheck-failed" not in output,
                   "selfcheck-failed absent" if "selfcheck-failed" not in output else "self-check itself failed")

        # 3. Every page instantiated, and no page failed.
        missing = [page for page in PAGES if not any(f"SHELL OK | page={page}" in line for line in selfcheck)]
        pages_line = next((line for line in lines if line.startswith("[smoke] pages=")), "no [smoke] pages line")
        self.check(f"{key} all four pages ran", not missing, pages_line if not missing else f"missing {missing}")
        self.check(f"{key} every page completed (none failed)", "[smoke] pages=6/6 failed=none" in output, pages_line)

        # 4. Empty Documents stops on the import guidance (a case that pre-places a folder goes to the library instead).
        if case.expect_guidance:
            guidance = any("data=guidance" in line for line in selfcheck) or any("data=guidance" in line for line in lines)
            self.check(f"{key} empty data stops on guidance", guidance,
                       "data=guidance in the self-check" if guidance else "no data=guidance line")

        # 4b. No import panel in the UI (the player copies a whole package in); the boot page offers [Rescan] instead.
        self.check(f"{key} no import panel in the UI", "[smoke] import-entry=absent" in output,
                   "import-entry=absent" if "[smoke] import-entry=absent" in output else "an [Import] button was found")
        self.check(f"{key} rescan entry present", "[smoke] rescan-entry=present" in output,
                   "rescan-entry=present" if "[smoke] rescan-entry=present" in output else "no [Rescan] button")

        # 4c. The Games folder exists at startup (created when missing), so the player has somewhere to copy into.
        games_line = next((line for line in lines if line.startswith("[shell] games-folder=")), "")
        match = re.match(r"\[shell\] games-folder=(.+?) (created|exists)$", games_line)
        if match is None:
            self.check(f"{key} Games folder exists at startup", False, "no [shell] games-folder line")
        else:
            games_path = Path(match.group(1))
            self.check(f"{key} Games folder exists at startup", games_path.is_dir(),
                       f"{games_path.name} ({match.group(2)}) at {games_path}")

        # 4d. The Documents directory is the sandbox one, never the app bundle, and the guidance names the same path.
        documents_line = next((line for line in lines if line.startswith("[shell] documents=")), "")
        documents_match = re.match(r"\[shell\] documents=(.+?) source=([\w-]+)$", documents_line)
        guidance_documents = next(
            (line.split("=", 1)[1] for line in lines if line.startswith("[smoke] guidance-documents=")), "")
        if documents_match is None:
            self.check(f"{key} Documents is not the app bundle", False, "no [shell] documents= line")
        else:
            documents, source = documents_match.group(1), documents_match.group(2)
            in_bundle = re.search(r"[\\/][^\\/]*\.app([\\/]|$)", documents, re.IGNORECASE) is not None
            self.check(f"{key} Documents is not the app bundle", not in_bundle,
                       f"source={source} documents={documents}")
            self.check(f"{key} the guidance names the same Documents directory", guidance_documents == documents,
                       f"guidance-documents={guidance_documents or '<none>'}")

        # 4e. The preview page reads through the same resolution: its root is under Documents and never inside an .app
        # bundle (the preview page is the one screen that reads files by path, so it is the one that can leak the bug).
        preview_line = next((line for line in lines if line.startswith("[preview] root=")), "")
        preview_root = preview_line.split("root=", 1)[1].split(" file=", 1)[0] if " root=" in preview_line else ""
        preview_in_bundle = re.search(r"[\\/][^\\/]*\.app([\\/]|$)", preview_root, re.IGNORECASE) is not None
        preview_under_documents = documents_match is not None and preview_root.startswith(documents_match.group(1))
        self.check(f"{key} the preview reads from the resolved Documents root",
                   bool(preview_root) and not preview_in_bundle and preview_under_documents,
                   preview_line or "no [preview] root= line")

        if case.expect_import:
            rejected = "[smoke] import=rejected message=" in output
            message = next((line for line in lines if line.startswith("[smoke] import=rejected")), "no import result")
            self.check(f"{key} import refuses a non-game folder", rejected, message[:200])

        # 5. The font state the case asked for.
        hint_ok = any(f"hint={case.expect_hint}" in line for line in selfcheck)
        self.check(f"{key} hint={case.expect_hint}", hint_ok,
                   next((line for line in selfcheck if f"hint={case.expect_hint}" in line),
                        f"no hint={case.expect_hint}"))

        if case.expect_ascii_guidance:
            ascii_guidance = "[smoke] guidance=ascii" in output and "NO CJK FONT" in output
            self.check(f"{key} ASCII guidance printed", ascii_guidance,
                       "guidance=ascii + NO CJK FONT" if ascii_guidance else "no ASCII guidance line")
            # The CI runner has no font that resolves: the case must also prove no SystemFont object was created.
            no_system = "sys=none" in output
            self.check(f"{key} no SystemFont object exists", no_system,
                       "sys=none in the self-check" if no_system else "self-check still reports a system family")

        if case.expect_font_family:
            family = next((re.search(r"font=([^|]+)", line).group(1).strip()
                           for line in selfcheck if re.search(r"font=([^|]+)", line)), "")
            self.check(f"{key} font family resolved", bool(family) and family != "?",
                       f"font={family or '<none>'}")
            source = next((re.search(r"src=([^|]+)", line).group(1).strip()
                           for line in selfcheck if "src=" in line), "")
            self.check(f"{key} font source is the given file", "NotoSans" in source or ".otf" in source,
                       f"src={source or '<none>'}")

        # 6. The layout cases: fixed chrome inside the safe area, the nav above the Home indicator.
        if case.logical_size:
            self.check_layout(key, output, lines, case)

        # 6b. The library card at the device geometry (#W213).
        if case.card_geometry:
            self.check_cards(key, lines)

        # 6c. The shell hands the engine's startup the root it resolved (#W225).
        if case.handover:
            self.check_handover(key, lines, case)

        # 6d. Where the engine is, and the single package's [Enter] (#W228).
        self.check_enter(key, lines, case)

        # 6e. The on-screen control pad (#W248).
        if case.pad:
            self.check_pad(key, lines)

        # 6f. The floating control bar (#W257).
        if case.bar:
            self.check_bar(key, lines)

        # 7. The status page's evidence: the summary shape, the log file on disk, and the field count.
        self.check_status(key, lines)

        # 8. The crash path: the ASCII error page, the log record, and the path printed for the page.
        if case.expect_fatal:
            self.check_fatal(key, lines, case.expect_fatal)

        # 9. A folder the player named themselves is counted (never skipped for its name).
        if case.expect_unknown_folder:
            self.check(f"{key} an arbitrary folder name is counted", any("games=1" in line for line in selfcheck),
                       next((line for line in selfcheck if "games=" in line), "no games= count in the self-check"))
            summary = next((line for line in lines if line.startswith("[status] summary=")), "")
            self.check(f"{key} the status summary counts it", "Games: 1" in summary,
                       summary[:160] if summary else "no [status] summary line")

    def check_fatal(self, key: str, lines: list[str], where: str) -> None:
        """Asserts that a triggered failure produced the error page, a log record and the log path."""
        page_shown = any(line.startswith(f"[shell] BOOT FAILED at {where}") for line in lines)
        self.check(f"{key} the failure page appeared", page_shown, f"[shell] BOOT FAILED at {where}")

        log_line = next((line for line in lines if line.startswith("[shell] fatal log=")), "")
        log_path = Path(log_line.split("=", 1)[1]) if log_line else None
        if log_path is None or not log_path.is_file():
            self.check(f"{key} the crash reached the log", False, "no [shell] fatal log= line, or the file is missing")
            self.check(f"{key} the log path was printed", log_path is not None, log_line or "no fatal log line")
            return

        content = log_path.read_text(encoding="utf-8", errors="replace")
        self.check(f"{key} the crash reached the log", f"[fatal] at={where}" in content,
                   f"{log_path.name}: {'has [fatal] at=' + where if f'[fatal] at={where}' in content else 'no crash record'}")
        self.check(f"{key} the log path was printed", True, f"log={log_path.name}")

    def check_status(self, key: str, lines: list[str]) -> None:
        """Asserts the status page's three evidence lines and that the log it names really exists on disk."""
        shape = re.compile(
            r"^v?\S+ shell \| .+ \| \d+x\d+ \| Games: \d+ \| font=[^/|]+/(ok|missing-cjk) \| pages: \d+/\d+ (ok|missing)$")
        summary = next((line.split("=", 1)[1] for line in lines if line.startswith("[status] summary=")), "")
        self.check(f"{key} status summary has the fixed shape", bool(shape.match(summary)),
                   summary[:160] if summary else "no [status] summary line")

        log_line = next((line for line in lines if line.startswith("[status] log=")), "")
        match = re.match(r"\[status\] log=(.+?) bytes=(\d+)$", log_line)
        if match is None:
            self.check(f"{key} status log file exists and is not empty", False, "no [status] log line")
        else:
            path, reported = Path(match.group(1)), int(match.group(2))
            on_disk = path.stat().st_size if path.is_file() else 0
            self.check(f"{key} status log file exists and is not empty",
                       on_disk > 0 and reported > 0,
                       f"{path.name} {on_disk} bytes (reported {reported})")

        fields_line = next((line for line in lines if line.startswith("[status] ready fields=")), "")
        fields = int(fields_line.split("=", 1)[1]) if fields_line else 0
        self.check(f"{key} status page is ready and lists its fields", fields >= 10,
                   f"[status] ready fields={fields}" if fields_line else "no [status] ready line")

    def check_cards(self, key: str, lines: list[str]) -> None:
        """Asserts the library card's geometry (#W213): it fills the column, its text is not clipped, [Enter] is off it."""
        count_line = next((line for line in lines if line.startswith("[smoke] cards page=GameLibrary")), "")
        self.check(f"{key} the library shows one entry card", "count=1" in count_line,
                   count_line or "no [smoke] cards line")

        card = next((line for line in lines if line.startswith("[smoke] card page=GameLibrary")), "")
        if not card:
            for name in ("the card fills the content column", "[Enter] never covers the card's text",
                         "the card's text is not clipped"):
                self.check(f"{key} {name}", False, "no [smoke] card line")
            return

        def number(field: str) -> float:
            match = re.search(rf"{field}=(-?[\d.]+)", card)
            return float(match.group(1)) if match else -1.0

        ratio, title_ratio = number("width_ratio"), number("title_ratio")
        overlaps, clipped = number("overlaps"), number("clipped")
        self.check(f"{key} the card fills the content column", ratio >= 0.6, card[:220])
        # The wrapped title must be given the row's width: an HBox hands an autowrapped label its ~0 minimum width, and
        # the text then wraps one character per line while the button stretches beside it (the phone's report).
        self.check(f"{key} the card's title is given the row's width", title_ratio >= 0.5, card[:220])
        self.check(f"{key} [Enter] never covers the card's text", overlaps == 0, card[:220])
        self.check(f"{key} the card's text is not clipped", clipped == 0, card[:220])
        self.check(f"{key} the card stays inside the safe area", "inside=1" in card and "ok=true" in card, card[:220])

    def check_enter(self, key: str, lines: list[str], case: Case) -> None:
        """Asserts where the engine is, and — for the [Enter] case — what the tap does with it.

        Whether the engine is in the package is the environment's fact, not the case's (#W260): the default project is the
        shell-only one, where ``res://Main.tscn`` does not exist and nothing may pretend to start it; a single-package
        project passed with ``--project`` carries it, and then the full launch/attach assertion applies. Every case checks
        the availability line; only the [Enter] case also runs the tap.
        """
        availability = next((line for line in lines if line.startswith("[library] engine-availability=")), "")
        engine_shipped = "engine-availability=packaged" in availability
        expected = "packaged" if engine_shipped else "missing"
        self.check(f"{key} the library says where the engine is",
                   f"engine-availability={expected}" in availability,
                   availability or "no [library] engine-availability line")

        attached = [line for line in lines if line.startswith("[engine] attach scene=")]
        if not case.enter:
            # Every other case only says whether the package carries the engine; none of them may start one.
            self.check(f"{key} nothing starts an engine on a case that did not ask for one", not attached,
                       attached[0][:200] if attached else "no [engine] attach line")
            return

        shipped_line = next((line for line in lines if line.startswith("[smoke] L engine-shipped=")), "")
        self.check(f"{key} the run names its engine-shipped branch",
                   ("expectations=launch+attach" in shipped_line) if engine_shipped
                   else ("expectations=no-fake-start" in shipped_line),
                   shipped_line or "no [smoke] L engine-shipped= line")

        launched = next((line for line in lines
                         if line.startswith("[engine] launch root=") and "source=library" in line), "")
        entered = "[smoke] enter-result=activated" in "\n".join(lines)

        if not engine_shipped:
            # Reverse: a shell-only project must not pretend it can start an engine, and the tap must not fail either.
            not_available = any(line.startswith("[library] launch") and "status=NotAvailable" in line for line in lines)
            self.check(f"{key} nothing pretends to start an engine this package does not carry",
                       not launched and not attached and entered and not_available,
                       f"launch={bool(launched)} attach={bool(attached)} enter={entered} not-available={not_available}")
            return

        started = any(line.startswith("[library] launch") and "status=Started" in line for line in lines)
        self.check(f"{key} [Enter] hands the root over and attaches the engine scene",
                   bool(launched) and bool(attached) and entered and started,
                   (launched or "no launch line") + " | " + (attached[0] if attached else "no attach line")
                   + f" | enter={entered} started={started}")

    def check_pad(self, key: str, lines: list[str]) -> None:
        """Asserts the control pad's geometry and that every button produced its input sequence (#W248)."""
        joined = "\n".join(lines)
        collapsed = next((line for line in lines if line.startswith("[smoke] pad collapsed toggle=")), "")
        expanded = next((line for line in lines if line.startswith("[smoke] pad expanded panel=")), "")
        exercised = next((line for line in lines if line.startswith("[smoke] pad exercised")), "")

        def field(line: str, name: str) -> str:
            match = re.search(rf"{name}=(\S+)", line)
            return match.group(1) if match else ""

        self.check(f"{key} the collapsed pad button is inside the safe area and out of the dialogue band",
                   "inside=1" in collapsed and "band=0" in collapsed,
                   collapsed or "no collapsed line")
        self.check(f"{key} the expanded panel and its buttons stay inside the safe area without overlapping",
                   "ok=true" in expanded and "violations=0" in expanded and int(field(expanded, "judged") or 0) > 0,
                   expanded or "no expanded line")
        self.check(f"{key} every button of both pages was exercised",
                   "buttons=60" in exercised, exercised or "no exercised line")

        presses = [line for line in lines if line.startswith("[pad] press ")]
        releases = [line for line in lines if line.startswith("[pad] release ")]
        # 17 keys + 43 characters; the two wheel notches are one event each and legitimately have no release.
        self.check(f"{key} each press injected one event and each tap or hold its release",
                   len(presses) == 60 and len(releases) == 58,
                   f"press={len(presses)} release={len(releases)} (wheel notches have no release)")

        # A phone keyboard must not pretend: the character page is inert until a text field has focus.
        before = next((line for line in lines if line.startswith("[smoke] pad text-before=")), "")
        focused = next((line for line in lines if line.startswith("[smoke] pad text-focused=")), "")
        after = next((line for line in lines if line.startswith("[smoke] pad text-after=")), "")
        self.check(f"{key} the character page is disabled without a focused text field",
                   "text-before=0" in before and "disabled=43" in before,
                   before or "no text-before line")
        self.check(f"{key} it enables while a text field has focus",
                   "text-focused=1" in focused and "disabled=0" in focused,
                   focused or "no text-focused line")
        self.check(f"{key} it disables again when focus leaves", "text-after=0" in after,
                   after or "no text-after line")

        # A tap is down-then-up at once; a held key's up comes only when the finger lifts (here: at the end of the pass).
        escape = "[pad] press kind=Key code=Escape\n[pad] release kind=Key code=Escape"
        self.check(f"{key} a tap is one down and one up in that order", escape in joined,
                   "Escape: press then release" if escape in joined else "Escape sequence missing or out of order")
        hold = "[pad] press kind=Key code=Ctrl"
        if hold in joined:
            press_at = joined.index(hold)
            release_at = joined.index("[pad] release kind=Key code=Ctrl")
            self.check(f"{key} a held key stays down until its release", release_at > press_at,
                       f"Ctrl press at {press_at}, release at {release_at}")
        else:
            self.check(f"{key} a held key stays down until its release", False, "no Ctrl press line")

    def check_bar(self, key: str, lines: list[str]) -> None:
        """Asserts the control bar's promises, all through the lines the bar itself printed (#W257)."""
        joined = "\n".join(lines)

        def line(prefix: str) -> str:
            return next((candidate for candidate in lines if candidate.startswith(prefix)), "")

        self.check(f"{key} the bar reports where it is docked", "[smoke] bar placement=edge=" in joined,
                   line("[smoke] bar placement=") or "no placement line")
        self.check(f"{key} a drag to an edge snaps to that edge",
                   "snap-right=edge=Right" in joined and "snap-bottom=edge=Bottom" in joined,
                   f"{line('[smoke] bar snap-right=')} | {line('[smoke] bar snap-bottom=')}")
        self.check(f"{key} the placement survives a save and a reload", "persisted=1" in joined,
                   line("[smoke] bar persisted=") or "no persistence line")
        self.check(f"{key} hiding works and a downward swipe restores the controls",
                   "bar hidden=1" in joined and "bar restored=1" in joined,
                   f"{line('[smoke] bar hidden=')} | {line('[smoke] bar restored=')}")
        self.check(f"{key} the long-press menu has the four named items",
                   "menu items=4 labels=隐藏控制/退出游戏/鼠标模式/键盘" in joined,
                   line("[smoke] bar menu items=") or "no menu line")

        gestures = [candidate for candidate in lines if candidate.startswith("[smoke] bar gesture ")]
        wanted = {"Tap": "LeftClick", "Drag": "LeftDrag", "LongPress": "LeftDrag",
                  "TwoFingerTap": "RightClick", "TwoFingerDrag": "Scroll"}
        resolved = {g.split()[0]: g for g in (candidate.split(" ", 4)[3] for candidate in gestures) if g}
        ok = len(gestures) == 5
        for name, action in wanted.items():
            ok = ok and f"{name} action={action}" in joined
        self.check(f"{key} mouse mode maps the five gestures", ok,
                   " | ".join(gestures) if gestures else "no gesture lines")

        speed_line = line("[smoke] bar speed=")
        speed_ok = False
        speed_match = re.search(r"speed=(\w+) scale=([\d.]+) persisted=(\w+)", speed_line)
        if speed_match is not None:
            scales = {"Slow": "0.6", "Normal": "1.0", "Fast": "1.6"}
            speed_ok = (scales.get(speed_match.group(1)) == speed_match.group(2)
                        and speed_match.group(3) == speed_match.group(1))
        self.check(f"{key} the three cursor speeds exist and the choice is saved", speed_ok,
                   speed_line or "no speed line")
        self.check(f"{key} mouse mode turns on and off", "mouse-mode=on" in joined and "mouse-mode=off" in joined,
                   f"{line('[smoke] bar mouse-mode=on')} | {line('[smoke] bar mouse-mode=off')}")
        self.check(f"{key} exit asks first (and cancelling keeps the game), then answers",
                   "exit confirm=1 cancelled=1" in joined and "bar exit answered=1" in joined,
                   f"{line('[smoke] bar exit confirm=1 cancelled=1')} | {line('[smoke] bar exit answered=')}")
        self.check(f"{key} the keyboard opens from the bar", "bar keyboard=open" in joined,
                   line("[smoke] bar keyboard=") or "no keyboard line")
        self.check(f"{key} the bar stays inside the safe area and out of the dialogue band",
                   "bar geometry" in joined and "inside=1" in line("[smoke] bar geometry") and "band=0" in line("[smoke] bar geometry"),
                   line("[smoke] bar geometry") or "no bar geometry line")
        expanded = line("[smoke] bar keyboard-panel")
        self.check(f"{key} the key panel the bar opened fits the safe area without overlapping",
                   "ok=true" in expanded and "violations=0" in expanded,
                   expanded or "no keyboard-panel line")

    def check_layout(self, key: str, output: str, lines: list[str], case: Case) -> None:
        """Asserts the smoke's layout lines: fixed chrome inside the safe area, the nav above the inset."""
        pattern = re.compile(
            r"\[smoke\] layout page=(\S+) viewport=(\d+)x(\d+).*?safe=(\S+) nav_bottom=([-\d.]+) nav_limit=([-\d.]+)")
        layouts = {match.group(1): (match, line)
                   for line in lines for match in [pattern.search(line)] if match}

        missing = [page for page in LAYOUT_PAGES if page not in layouts]
        all_ok = not missing and all("ok=true" in layouts[page][1] for page in LAYOUT_PAGES)
        self.check(f"{key} every page's layout is inside the safe area", all_ok,
                   f"pages={len(layouts)}/{len(LAYOUT_PAGES)}" if not missing else f"missing {missing}")

        boot = layouts.get("IosBoot")
        if boot is None:
            self.check(f"{key} bottom navigation ends above the inset", False, "no IosBoot layout line")
        else:
            match = boot[0]
            viewport_width, viewport_height = int(match.group(2)), int(match.group(3))
            nav_bottom, nav_limit = float(match.group(5)), float(match.group(6))
            self.check(f"{key} bottom navigation ends above the inset", nav_bottom <= nav_limit + 0.5,
                       f"nav_bottom={nav_bottom:g} nav_limit={nav_limit:g} "
                       f"(viewport {viewport_width}x{viewport_height}, safe={match.group(4)})")
            want_width, want_height = (int(value) for value in case.logical_size.split("x"))
            self.check(f"{key} viewport is the requested logical size",
                       (viewport_width, viewport_height) == (want_width, want_height),
                       f"viewport={viewport_width}x{viewport_height} requested={case.logical_size}")

        summary = "[smoke] done pages=6/6 layout_ok=true"
        self.check(f"{key} layout summary ok", summary in output,
                   summary if summary in output else next(
                       (line for line in lines if line.startswith("[smoke] done")), "no [smoke] done line"))

        # The evidence lines: any violating control is named with its rect and whether a scroll wraps it.
        violations = [line for line in lines if line.startswith("[smoke] layout-violation")]
        self.check(f"{key} no layout violations", not violations,
                   violations[0][:200] if violations else "none")

    def run_probe(self) -> None:
        """The control experiment: a bare Godot project, default theme font, no font code of ours.

        Its job in the gate is to decide whether the empty-path FreeType line is this environment's own: if the probe
        reproduces it, a case's identical line may be waived (and the summary says how many); if the probe is clean, the
        same line in a case stays a failure. It runs in its own copy of the probe project, so a concurrent smoke run
        cannot share its ``.godot`` cache or ``user://`` directory.
        """
        arguments = [str(self.godot), "--headless", "--path", str(self.run.probe), "--quit-after", "120"]
        try:
            completed = subprocess.run(arguments, cwd=str(self.run.probe), capture_output=True, text=True,
                                       encoding="utf-8", errors="replace", timeout=120)
        except subprocess.TimeoutExpired:
            self.check("probe finished", False, "timeout after 120s")
            return

        self.probe_run = True
        output = (completed.stdout or "") + (completed.stderr or "")
        lines = [line for line in output.splitlines() if line.strip()]
        self.evidence = output
        self.case_outputs["probe"] = lines
        try:
            self.run.case_log("probe").write_text(output, encoding="utf-8")
        except OSError:
            pass

        # Per pattern, not one flag: a waiver of the font-cache companion needs the probe to have shown *that* line.
        self.probe_patterns = {name for name, pattern in WAIVABLE.items() if pattern.search(output)}
        self.check("probe exit code 0", completed.returncode == 0, f"exit {completed.returncode}")
        self.check("probe: system font paths printed",
                   any(line.startswith("path '") for line in lines),
                   next((line for line in lines if line.startswith("path '")), "no path lines"))
        self.check("probe: waivable patterns recorded", True,
                   ", ".join(sorted(self.probe_patterns)) if self.probe_patterns
                   else "clean: neither waivable pattern appeared")

    def waiver_line(self) -> str:
        """The summary's waiver field: how many lines were waived per pattern and what proved each waiver legitimate."""
        counts = ", ".join(f"{name}={self.waived_counts[name]}" for name in WAIVABLE)
        if not self.probe_run:
            return f"waived: {counts} (probe not run)"
        if any(self.waived_counts.values()):
            proved = ", ".join(sorted(name for name in WAIVABLE if self.waived_counts[name]))
            return f"waived: {counts} (probe reproduced: {proved})"
        if self.probe_patterns:
            return f"waived: {counts} (probe reproduced: {', '.join(sorted(self.probe_patterns))}; none in the cases)"
        return f"waived: {counts} (probe clean)"

    def report(self) -> int:
        passed = sum(1 for _, ok, _ in self.results if ok)
        for name, ok, evidence in self.results:
            print(f"{'PASS' if ok else 'FAIL'}  {name}  [{evidence}]")
        verdict = "PASS" if passed == len(self.results) else "FAIL"
        print(f"\nsmoke: {verdict} ({passed}/{len(self.results)}) {self.waiver_line()}")

        if verdict == "FAIL":
            # Diagnostics for a red run: which case, what its process printed, and where this run's files are.
            failed_cases = sorted({name.split(" ", 1)[0] for name, ok, _ in self.results if not ok and " " in name})
            print(f"\n[smoke] run-dir={self.run.root}")
            for case in failed_cases:
                tail = self.case_outputs.get(case, [])
                print(f"\n--- {case} last {min(20, len(tail))} output line(s) ({self.run.case_log(case)}) ---")
                for line in tail[-20:]:
                    print(line)
        return 0 if verdict == "PASS" else 1

    def self_test(self) -> int:
        """Proves the waiver is conditional and per pattern, not a standing allow-list — including that the generic
        `ERROR:` check shares the same waived set (a waived line passes it, and the same line fails without a waiver)."""
        empty = "ERROR: FreeType: Error loading font: '' (face_index=0)."
        named = "ERROR: FreeType: Error loading font: 'Noto.ttf' (face_index=0)."
        # The CI's companion: the arguments and the trailing sentence differ from the first sighting, which is exactly
        # why the pattern is structural (the function name) rather than a literal line.
        companion = 'ERROR: Condition "!_ensure_cache_for_size(fd, 0, 0)" is true. Returning: false'
        both = {"freetype-empty-path", "ensure-cache-for-size"}
        empty_only = {"freetype-empty-path"}

        cases = [
            ("empty path + probe reproduced -> waived", [empty], empty_only, True, True),
            ("empty path + probe clean -> FAIL", [empty], set(), False, False),
            ("named path + probe reproduced -> FAIL", [named], both, False, False),
            ("no waivable line -> pass", [], set(), True, True),
            ("companion + its cause + probe reproduced -> waived", [empty, companion], both, True, True),
            ("companion + probe reproduced it, empty path clean -> FAIL", [companion], both, False, False),
            ("companion + probe did not reproduce it -> FAIL", [empty, companion], empty_only, False, False),
            ("generic check passes when the waived set covers the lines", [empty, companion], both, True, True),
            ("generic check fails when the waived set is empty", [empty, companion], set(), False, False),
        ]

        passed = 0
        for name, lines, reproduced, expected_clean, expected_generic in cases:
            verdict = judge_run(lines, reproduced)
            ok = (not verdict.unwaived_freetype and not verdict.unwaived_companion) == expected_clean \
                and verdict.generic_ok == expected_generic
            passed += 1 if ok else 0
            waived_names = [kind for kind, group in verdict.waived.items() if group]
            detail = ("waived " + "+".join(waived_names)) if waived_names else "clean"
            if not verdict.generic_ok:
                detail += " / generic FAIL"
            print(f"{'PASS' if ok else 'FAIL'}  {name}  [{detail}]")

        samples = Smoke(Path("godot"), RunPaths(Path("."), "sample"), 0, 0)
        samples.probe_run = True
        samples.probe_patterns = both
        samples.waived_counts = {"freetype-empty-path": 129, "ensure-cache-for-size": 3}
        print(f"\nsample summary with both waivers: smoke: PASS (49/49) {samples.waiver_line()}")
        samples.waived_counts = {"freetype-empty-path": 0, "ensure-cache-for-size": 0}
        print(f"sample summary, probe reproduced but nothing waived: smoke: PASS (49/49) {samples.waiver_line()}")
        samples.probe_patterns = set()
        print(f"sample summary, probe clean: smoke: PASS (49/49) {samples.waiver_line()}")

        print(f"\nself-test: {'PASS' if passed == len(cases) else 'FAIL'} ({passed}/{len(cases)})")
        return 0 if passed == len(cases) else 1


def find_godot(explicit: str | None) -> Path | None:
    candidates: list[Path] = []
    if explicit:
        candidates.append(Path(explicit))
    if os.environ.get("OME_GODOT"):
        candidates.append(Path(os.environ["OME_GODOT"]))
    for root in (Path(r"D:\Open-work\tools\godot"), REPO / "tools/godot", Path.home() / "godot"):
        if root.is_dir():
            candidates.extend(root.rglob("*console.exe"))
            candidates.extend(root.rglob("Godot_v*_mono_*.exe"))
    found = next((path for path in candidates if path.is_file()), None)
    if found is not None:
        return found
    which = shutil.which("godot") or shutil.which("godot4")
    return Path(which) if which else None


def build_shell() -> tuple[bool, str]:
    dotnet = shutil.which("dotnet")
    if dotnet is None:
        return False, "dotnet not on PATH"
    completed = subprocess.run(
        [dotnet, "build", str(SHELL_SRC / "IosShell.csproj"), "--nologo", "-v", "q"],
        capture_output=True, text=True, encoding="utf-8", errors="replace")
    output = (completed.stdout or "") + (completed.stderr or "")
    return completed.returncode == 0, output.strip().splitlines()[-1] if output.strip() else "no output"


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("--godot", default=None, help="Godot 4.7 editor (default: OME_GODOT or D:\\Open-work\\tools\\godot)")
    parser.add_argument("--no-build", action="store_true", help="skip the dotnet build")
    parser.add_argument("--project", default=None,
                        help="the Godot project to run (default: the shell project); implies no dotnet build")
    parser.add_argument("--case", default="ABCDEFGHIJKLMNOP", help="which cases to run, e.g. A or BC")
    parser.add_argument("--frames", type=int, default=600, help="--quit-after frame budget")
    parser.add_argument("--timeout", type=float, default=180.0)
    parser.add_argument("--no-probe", action="store_true",
                        help="skip the bare-project probe (no environment evidence, so no waiver is possible)")
    parser.add_argument("--self-test", action="store_true",
                        help="prove the FreeType waiver is conditional (synthetic runs, no Godot needed)")
    parser.add_argument("--keep", action="store_true", help="keep the run's private work tree after the run")
    parser.add_argument("--run-id", default=None, help="name this run (default: a random id)")
    arguments = parser.parse_args()

    if arguments.self_test:
        # No Godot needed: this is the rule itself, so it can be shown anywhere.
        return Smoke(Path("godot"), RunPaths(Path("."), "self-test"), 0, 0).self_test()

    godot = find_godot(arguments.godot)
    if godot is None:
        print("smoke: FAIL (0/1)\nfailed: no Godot 4.7 editor found (--godot, OME_GODOT, D:\\Open-work\\tools\\godot)")
        return 1
    print(f"godot: {godot}")

    run_id = arguments.run_id or uuid.uuid4().hex[:8]
    # Under D:\Open-work\tmp when it exists (the machine keeps its work on D:), else the system temp.
    work_parent = Path(r"D:\Open-work\tmp")
    run_root = Path(tempfile.mkdtemp(prefix=f"ome-smoke-{run_id}-",
                                     dir=str(work_parent) if work_parent.is_dir() else None))
    run = RunPaths(run_root, run_id)
    run.logs.mkdir(parents=True, exist_ok=True)
    print(f"run: id={run_id} dir={run_root}")

    # The project the gate runs (#W260): the shell-only project by default; a single-package project (one that carries
    # res://Main.tscn) can be named with --project, so the launch/attach path is still covered instead of being skipped.
    shell_src = Path(arguments.project).resolve() if arguments.project else SHELL_SRC
    print(f"project: {shell_src}")

    try:
        if arguments.project is None and not arguments.no_build:
            # The build writes the source project's obj/bin, the one shared directory: a lock, not luck.
            lock = Path(tempfile.gettempdir()) / "ome-smoke-build.lock"
            try:
                with BuildLock(lock):
                    built, detail = build_shell()
            except TimeoutError as error:
                print(f"smoke: FAIL (0/1)\nfailed: {error}")
                return 1
            if not built:
                print(f"smoke: FAIL (0/1)\nfailed: dotnet build failed: {detail}")
                return 1
            print(f"build: {detail}")

        # Copies, after the build: each run gets its own .godot cache and its own user:// directory.
        copy_project(shell_src, run.shell, run_id, "Open Maid iOS Shell")
        copy_project(PROBE_SRC, run.probe, run_id, "FontProbe")

        smoke = Smoke(godot, run, arguments.frames, arguments.timeout)
        # The probe runs first: its result is what may waive a case's empty-path FreeType line, so it must be this
        # run's evidence and must exist before the cases are judged.
        if not arguments.no_probe:
            print("\n--- probe: bare project, default theme font, no font code ---")
            smoke.run_probe()
            print(smoke.evidence.rstrip())
            smoke.evidence = ""
        else:
            print("\n--- probe skipped (--no-probe): no waiver is possible ---")

        for key in arguments.case:
            if key.upper() in CASES:
                print(f"\n--- {CASES[key.upper()].name} ---")
                smoke.run_case(key.upper())
                print(smoke.evidence.rstrip())
                smoke.evidence = ""

        code = smoke.report()
        if code == 0 and not arguments.keep:
            shutil.rmtree(run_root, ignore_errors=True)
        else:
            print(f"\n[smoke] kept: {run_root}")
        return code
    finally:
        # A crashed run keeps its tree (the except above never removed it), which is what forensics needs.
        pass


if __name__ == "__main__":
    raise SystemExit(main())
