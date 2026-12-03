#!/usr/bin/env python3
"""Headless smoke test for the iOS shell: Godot 4.7 ``--headless`` only, no window, no game exe, no image rendering.

Why this exists: a device must not be the first place a shell build is exercised. This runs the shell's real main scene
(``IosBoot.tscn``) so ``IosBoot._Ready`` executes for real, then has the page instantiate the other four scenes and print
their own ASCII self-check lines, and fails on any exception, ``ERROR:`` or ``SCRIPT ERROR:`` line.

Three cases, all with an empty Documents directory (so the app must stop on the import guidance, not crash):

  A. no bundled font, system font available      -> boot page, four pages, ``hint=ok``
  B. CJK unavailable (simulated by ``--font-none``) -> ``hint=font-missing-cjk``, ASCII guidance, still no exception
  C. an explicit font file (``--font-file=``)    -> ``font=<family>``, ``hint=ok``

Usage:
    py -3 tools/shell/smoke-shell.py                 # build + run all three cases
    py -3 tools/shell/smoke-shell.py --no-build      # run what is already built
    py -3 tools/shell/smoke-shell.py --case B        # one case
    py -3 tools/shell/smoke-shell.py --godot <exe>   # name the Godot 4.7 editor

Exit code 0 only when every assertion passes; the last line is ``smoke: PASS (n/m)`` (or ``FAIL``).
"""

from __future__ import annotations

import argparse
import os
import re
import shutil
import subprocess
import sys
import tempfile
from dataclasses import dataclass, field
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
SHELL = REPO / "overlay/godot/shell"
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

#: Fonts that cover the game's characters, used by case C; the first one that exists wins.
DEFAULT_FONTS = (
    Path(r"D:\Open-work\bots\build\overlay\godot\shell\Assets\fonts\NotoSansSC-Regular.otf"),
    REPO / "overlay/godot/shell/Assets/fonts/NotoSansSC-Regular.otf",
    REPO.parent / "artifacts/fonts/NotoSansSC-Regular.otf",
)

PAGES = ("boot", "library", "fonts", "preview", "settings", "status")


@dataclass
class Case:
    name: str
    arguments: list[str] = field(default_factory=list)
    expect_hint: str = "ok"
    expect_ascii_guidance: bool = False
    expect_font_family: bool = False
    expect_import: bool = False
    expect_fatal: str | None = None
    logical_size: str | None = None
    safe_area: str | None = None


CASES = {
    "A": Case("A: no data, system font"),
    "B": Case("B: no CJK available (simulated)", ["--font-none"], expect_hint="font-missing-cjk",
              expect_ascii_guidance=True),
    "C": Case("C: explicit font file", [], expect_hint="ok", expect_font_family=True),
    "D": Case("D: import entry refuses a folder that is not game data", [], expect_import=True),
    # The layout cases: a phone-shaped bottom inset (the Home indicator) at the project's logical size and on a short
    # screen. Every page's column and rows must be inside the safe area, and the boot page's bottom navigation must end
    # above the inset — the v0.2.3 device report (the nav row was cut off by the Home indicator).
    "E": Case("E: layout at 1280x720 with a 24-unit bottom inset", logical_size="1280x720", safe_area="0,0,0,24"),
    "F": Case("F: layout at 844x390 with a 24-unit bottom inset", logical_size="844x390", safe_area="0,0,0,24"),
    # The crash path: the ASCII error page must appear, the same facts and stack must reach the run log, and the log
    # path must be printed (the error page shows it).
    "G": Case("G: a triggered failure leaves a crash record", ["--smoke-fail=smoke.fail"], expect_fatal="smoke.fail"),
}

#: The pages the layout measurement covers (the boot scene plus its four pages).
LAYOUT_PAGES = ("IosBoot", "GameLibrary", "FontCoverage", "Preview", "Settings", "Status")


class Smoke:
    def __init__(self, godot: Path, documents: Path, frames: int, timeout: float) -> None:
        self.godot = godot
        self.documents = documents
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

    def check(self, name: str, ok: bool, evidence: str) -> None:
        self.results.append((name, bool(ok), evidence))

    def run_case(self, key: str) -> None:
        case = CASES[key]
        arguments = [str(self.godot), "--headless", "--path", str(SHELL), "--quit-after", str(self.frames), "--",
                     "--smoke", f"--documents={self.documents}", *case.arguments]
        if case.expect_font_family:
            font = Path(os.environ["OME_SMOKE_FONT"]) if os.environ.get("OME_SMOKE_FONT") else next(
                (candidate for candidate in DEFAULT_FONTS if candidate.is_file()), None)
            if font is None or not font.is_file():
                self.check(f"{key} font file present", False,
                           "no Noto Sans SC found; set OME_SMOKE_FONT")
                return
            arguments.append(f"--font-file={font}")
            self.check(f"{key} font file present", True, str(font))

        if case.expect_import:
            junk = Path(self.documents.parent) / f"ome-smoke-import-{key}"
            junk.mkdir(parents=True, exist_ok=True)
            (junk / "not-a-game.txt").write_text("not game data\n", encoding="utf-8")
            arguments.append(f"--import-source={junk}")

        if case.logical_size:
            arguments.append(f"--logical-size={case.logical_size}")
            # When the build injected the font, the layout cases run with it: its metrics are what pushed the nav past
            # the inset on the device, so the gate must measure that font when it is there (and still pass without it).
            available_font = next((candidate for candidate in DEFAULT_FONTS if candidate.is_file()), None)
            if available_font is not None:
                arguments.append(f"--font-file={available_font}")
        if case.safe_area:
            arguments.append(f"--safe-area={case.safe_area}")

        try:
            # Godot writes UTF-8; decoding with the host locale (GBK on a Chinese Windows) would lose the run's
            # Chinese messages — and with them the very lines this gate asserts on.
            completed = subprocess.run(arguments, cwd=str(SHELL), capture_output=True, text=True,
                                       encoding="utf-8", errors="replace", timeout=self.timeout)
        except subprocess.TimeoutExpired:
            self.check(f"{key} finished", False, f"timeout after {self.timeout}s")
            return

        output = (completed.stdout or "") + (completed.stderr or "")
        lines = [line for line in output.splitlines() if line.strip()]
        self.evidence = output

        # 1. No exception / engine error / script error, and a clean exit code. The generic ERROR check and the two
        # dedicated ones share one classification of this run, so the waived set is subtracted everywhere at once.
        verdict = judge_run(lines, self.probe_patterns)
        for name, group in verdict.waived.items():
            self.waived_counts[name] += len(group)
        failures = verdict.fatal + verdict.generic_errors
        self.check(f"{key} no exceptions or script errors", verdict.generic_ok,
                   failures[0][:180] if failures else "no SCRIPT ERROR / ERROR / unhandled exception")
        self.check(f"{key} exit code 0", completed.returncode == 0, f"exit {completed.returncode}")
        # A font that cannot load is an engine error line, and the shell must not create one: this is the failure the
        # v0.3.0 gate hit (SystemFont with an empty path), so it gets its own check rather than being filtered out.
        if verdict.unwaived_freetype:
            detail = verdict.unwaived_freetype[0][:180]
        elif verdict.waived["freetype-empty-path"]:
            detail = f"waived {len(verdict.waived['freetype-empty-path'])} empty-path line(s) (probe reproduced)"
        else:
            detail = "no FreeType lines"
        self.check(f"{key} no unwaived FreeType errors", not verdict.unwaived_freetype, detail)

        # The font-cache companion line is waived only with its cause in the same output and the probe's evidence.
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

        # 3. Four pages instantiated, each printing its own page marker.
        missing = [page for page in PAGES if not any(f"SHELL OK | page={page}" in line for line in selfcheck)]
        pages_line = next((line for line in lines if line.startswith("[smoke] pages=")), "no [smoke] pages line")
        self.check(f"{key} all four pages ran", not missing, pages_line if not missing else f"missing {missing}")
        # Every page must have completed; a failed page is named in this line, so a red run says which page and where.
        self.check(f"{key} every page completed (none failed)", "[smoke] pages=6/6 failed=none" in output, pages_line)

        # 4. Empty Documents stops on the import guidance.
        guidance = any("data=guidance" in line for line in selfcheck) or any("data=guidance" in line for line in lines)
        self.check(f"{key} empty data stops on guidance", guidance,
                   "data=guidance in the self-check" if guidance else "no data=guidance line")

        # 4b. The import entry is a visible button with an ASCII token.
        entry = "[smoke] import-entry=present" in output
        self.check(f"{key} import entry present", entry,
                   "import-entry=present" if entry else "no [Import] button found")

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

        # 6. The layout cases: every page inside the safe area, and the bottom navigation above the Home indicator.
        if case.logical_size:
            self.check_layout(key, output, lines, case)

        # 7. The status page's evidence: the summary shape, the log file on disk, and the field count.
        self.check_status(key, lines)

        # 8. The crash path: the ASCII error page, the log record, and the path printed for the page.
        if case.expect_fatal:
            self.check_fatal(key, lines, case.expect_fatal)

    def check_fatal(self, key: str, lines: list[str], where: str) -> None:
        """Asserts that a triggered failure produced the error page, a log record and the log path."""
        page_shown = any(line.startswith(f"[shell] BOOT FAILED at {where}") for line in lines) \
                     or f"[shell] BOOT FAILED at {where}" in "\n".join(lines)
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

    def check_layout(self, key: str, output: str, lines: list[str], case: Case) -> None:
        """Asserts the smoke's layout lines: all pages inside the safe area, the nav above the inset, at the asked size."""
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
        same line in a case stays a failure. The probe also prints what each family resolves to, which is the fact the
        shell's loader relies on.
        """
        probe = REPO / "tools/shell/font-probe"
        arguments = [str(self.godot), "--headless", "--path", str(probe), "--quit-after", "120"]
        try:
            completed = subprocess.run(arguments, cwd=str(probe), capture_output=True, text=True,
                                       encoding="utf-8", errors="replace", timeout=120)
        except subprocess.TimeoutExpired:
            self.check("probe finished", False, "timeout after 120s")
            return

        self.probe_run = True
        output = (completed.stdout or "") + (completed.stderr or "")
        lines = [line for line in output.splitlines() if line.strip()]
        self.evidence = output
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
            # The generic ERROR check itself: waived lines are subtracted from it, and it still fails without evidence.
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

        # The summary's waiver field, in the shapes it can take (the one with both counts is what a CI run with the
        # environment noise prints; it is computed here, not run).
        samples = Smoke(Path("godot"), Path("."), 0, 0)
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
        [dotnet, "build", str(SHELL / "IosShell.csproj"), "--nologo", "-v", "q"],
        capture_output=True, text=True)
    output = (completed.stdout or "") + (completed.stderr or "")
    return completed.returncode == 0, output.strip().splitlines()[-1] if output.strip() else "no output"


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("--godot", default=None, help="Godot 4.7 editor (default: OME_GODOT or D:\\Open-work\\tools\\godot)")
    parser.add_argument("--no-build", action="store_true", help="skip the dotnet build")
    parser.add_argument("--case", default="ABCDEFG", help="which cases to run, e.g. A or BC")
    parser.add_argument("--frames", type=int, default=600, help="--quit-after frame budget")
    parser.add_argument("--timeout", type=float, default=180.0)
    parser.add_argument("--no-probe", action="store_true",
                        help="skip the bare-project probe (no environment evidence, so no waiver is possible)")
    parser.add_argument("--self-test", action="store_true",
                        help="prove the FreeType waiver is conditional (synthetic runs, no Godot needed)")
    arguments = parser.parse_args()

    if arguments.self_test:
        # No Godot needed: this is the rule itself, so it can be shown anywhere.
        return Smoke(Path("godot"), Path("."), 0, 0).self_test()

    godot = find_godot(arguments.godot)
    if godot is None:
        print("smoke: FAIL (0/1)\nfailed: no Godot 4.7 editor found (--godot, OME_GODOT, D:\\Open-work\\tools\\godot)")
        return 1
    print(f"godot: {godot}")

    if not arguments.no_build:
        built, detail = build_shell()
        if not built:
            print(f"smoke: FAIL (0/1)\nfailed: dotnet build failed: {detail}")
            return 1
        print(f"build: {detail}")

    documents = Path(tempfile.mkdtemp(prefix="ome-smoke-docs-", dir=r"D:\Open-work\tmp" if Path(r"D:\Open-work\tmp").is_dir() else None))
    smoke = Smoke(godot, documents, arguments.frames, arguments.timeout)
    try:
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
    finally:
        shutil.rmtree(documents, ignore_errors=True)
    return smoke.report()


if __name__ == "__main__":
    raise SystemExit(main())
