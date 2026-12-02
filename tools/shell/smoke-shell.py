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

#: Fonts that cover the game's characters, used by case C; the first one that exists wins.
DEFAULT_FONTS = (
    Path(r"D:\Open-work\bots\build\overlay\godot\shell\Assets\fonts\NotoSansSC-Regular.otf"),
    REPO / "overlay/godot/shell/Assets/fonts/NotoSansSC-Regular.otf",
    REPO.parent / "artifacts/fonts/NotoSansSC-Regular.otf",
)

PAGES = ("boot", "library", "fonts", "preview", "settings")


@dataclass
class Case:
    name: str
    arguments: list[str] = field(default_factory=list)
    expect_hint: str = "ok"
    expect_ascii_guidance: bool = False
    expect_font_family: bool = False
    expect_import: bool = False


CASES = {
    "A": Case("A: no data, system font"),
    "B": Case("B: no CJK available (simulated)", ["--font-none"], expect_hint="font-missing-cjk",
              expect_ascii_guidance=True),
    "C": Case("C: explicit font file", [], expect_hint="ok", expect_font_family=True),
    "D": Case("D: import entry refuses a folder that is not game data", [], expect_import=True),
}


class Smoke:
    def __init__(self, godot: Path, documents: Path, frames: int, timeout: float) -> None:
        self.godot = godot
        self.documents = documents
        self.frames = frames
        self.timeout = timeout
        self.results: list[tuple[str, bool, str]] = []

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

        # 1. No exception / engine error / script error, and a clean exit code.
        fatal = [line for line in lines if any(token in line for token in FATAL)]
        errors = [line for line in lines if line.lstrip().startswith(ERROR_PREFIX)]
        self.check(f"{key} no exceptions or script errors", not fatal and not errors,
                   (fatal + errors)[0][:180] if (fatal or errors) else "no SCRIPT ERROR / ERROR / unhandled exception")
        self.check(f"{key} exit code 0", completed.returncode == 0, f"exit {completed.returncode}")
        # A font that cannot load is an engine error line, and the shell must not create one: this is the failure the
        # v0.3.0 gate hit (SystemFont with an empty path), so it gets its own check rather than being filtered out.
        freetype = [line for line in lines if "FreeType" in line]
        self.check(f"{key} no FreeType font errors", not freetype,
                   freetype[0][:180] if freetype else "no FreeType lines")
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
                   next((line.strip() for line in selfcheck if f"hint={case.expect_hint}" in line), f"no hint={case.expect_hint}"))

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

    def run_probe(self) -> None:
        """The control experiment: a bare Godot project, default theme font, no font code of ours.

        If this prints a FreeType error, the noise is Godot's own in this environment; if it does not, a FreeType line in
        the shell run is the shell's doing. Kept in the gate so the answer is re-established on every run, on whatever
        runner the gate is on.
        """
        probe = REPO / "tools/shell/font-probe"
        arguments = [str(self.godot), "--headless", "--path", str(probe), "--quit-after", "120"]
        try:
            completed = subprocess.run(arguments, cwd=str(probe), capture_output=True, text=True,
                                       encoding="utf-8", errors="replace", timeout=120)
        except subprocess.TimeoutExpired:
            self.check("probe finished", False, "timeout after 120s")
            return

        output = (completed.stdout or "") + (completed.stderr or "")
        lines = [line for line in output.splitlines() if line.strip()]
        self.evidence = output
        freetype = [line for line in lines if "FreeType" in line]
        self.check("probe exit code 0", completed.returncode == 0, f"exit {completed.returncode}")
        self.check("probe: a bare project with no font code has no FreeType errors", not freetype,
                   freetype[0][:180] if freetype else "no FreeType lines")
        self.check("probe: system font paths printed",
                   any(line.startswith("path '") for line in lines),
                   next((line for line in lines if line.startswith("path '")), "no path lines"))

    def report(self) -> int:
        passed = sum(1 for _, ok, _ in self.results if ok)
        for name, ok, evidence in self.results:
            print(f"{'PASS' if ok else 'FAIL'}  {name}  [{evidence}]")
        verdict = "PASS" if passed == len(self.results) else "FAIL"
        print(f"\nsmoke: {verdict} ({passed}/{len(self.results)})")
        return 0 if verdict == "PASS" else 1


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
    parser.add_argument("--case", default="ABCD", help="which cases to run, e.g. A or BC")
    parser.add_argument("--frames", type=int, default=600, help="--quit-after frame budget")
    parser.add_argument("--timeout", type=float, default=180.0)
    arguments = parser.parse_args()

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
        for key in arguments.case:
            if key.upper() in CASES:
                print(f"\n--- {CASES[key.upper()].name} ---")
                smoke.run_case(key.upper())
                print(smoke.evidence.rstrip())
                smoke.evidence = ""
        print("\n--- probe: bare project, default theme font, no font code ---")
        smoke.run_probe()
        print(smoke.evidence.rstrip())
        smoke.evidence = ""
    finally:
        shutil.rmtree(documents, ignore_errors=True)
    return smoke.report()


if __name__ == "__main__":
    raise SystemExit(main())
