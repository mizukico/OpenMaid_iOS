#!/usr/bin/env python3
"""Offline test for the single-package stage (#W229).

A device log from `app-v0.3.5` showed `screen 2622x1206 logical / 2622x1206 px` and a safe area in
physical pixels: the single package was running the *engine* project's display settings, so the shell's
`viewport 1280x720 + canvas_items + expand + landscape` never applied and every layout constant was
scaled wrong. It also printed `version=dev`, which made a screenshot impossible to attribute.

This test stages a single package without compiling anything and asserts the three things the build now
depends on. It skips (exit 0 with a note) when the engine sources are not checked out.
"""
from __future__ import annotations

import os
import shutil
import subprocess
import sys
import tempfile

HERE = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.dirname(os.path.dirname(os.path.dirname(HERE)))
STAGE = os.path.join(ROOT, "tools", "ios", "stage_engine.sh")
UPSTREAM = os.path.join(ROOT, "upstream", "godot", "project.godot")

WANT = (
    'window/size/viewport_width=1280',
    'window/size/viewport_height=720',
    'window/stretch/mode="canvas_items"',
    'window/stretch/aspect="expand"',
    'window/handheld/orientation=0',
)


def main() -> int:
    if not os.path.isfile(UPSTREAM):
        print(f"skip: {UPSTREAM} is not checked out (engine sources live in the upstream submodule)")
        return 0
    if not os.access("/bin/bash", os.X_OK) and shutil.which("bash") is None:
        print("skip: bash is not available")
        return 0

    problems: list[str] = []

    def check(ok: bool, message: str) -> None:
        print(("PASS  " if ok else "FAIL  ") + message)
        if not ok:
            problems.append(message)

    work = tempfile.mkdtemp(prefix="ome-stage-single-")
    stage_dir = os.path.join(work, "stage")
    env = dict(os.environ)
    env.update({
        "OME_STAGE_WITH_SHELL": "1",
        "OME_APP_VERSION": "app-v0.3.6-selftest",
        "OME_BUILD_TAG": "app-v0.3.6",
        "OME_BUILD_COMMIT": "0123456789abcdef",
        "OME_SHORT_VERSION": "0.3.6",
        "OME_BUILD_NUMBER": "4717999999",
    })
    result = subprocess.run(["bash", STAGE, stage_dir], cwd=ROOT, env=env,
                            capture_output=True, text=True)
    if result.returncode != 0:
        print(result.stdout[-2000:])
        print(result.stderr[-2000:])
        print("RESULT: FAIL (the stage itself failed)")
        return 1

    project = os.path.join(stage_dir, "upstream", "godot", "project.godot")
    text = open(project, encoding="utf-8").read()
    for line in WANT:
        check(any(l.strip() == line for l in text.splitlines()), f"project.godot carries {line}")
    check('run/main_scene="res://IosBoot.tscn"' in text, "the app starts on the shell (run/main_scene)")
    check('config/version="app-v0.3.6-selftest"' in text, "config/version carries the injected version")
    check('config/name="OpenMaid"' in text, "the app is named OpenMaid")

    stamp_path = os.path.join(stage_dir, "upstream", "godot", "build-stamp.txt")
    check(os.path.isfile(stamp_path), "build-stamp.txt exists")
    if os.path.isfile(stamp_path):
        stamp = open(stamp_path, encoding="utf-8").read()
        for key in ("tag=app-v0.3.6", "version=app-v0.3.6-selftest", "commit=0123456789abcdef"):
            check(key in stamp, f"build-stamp.txt carries {key}")

    # #W244: the number a user reads in iOS Settings comes from the export preset, and it was the
    # template's 0.2.0 in every package up to app-v0.3.8.
    presets = open(os.path.join(stage_dir, "upstream", "godot", "export_presets.cfg"), encoding="utf-8").read()
    check('application/short_version="0.3.6"' in presets,
          "the exported preset carries the injected CFBundleShortVersionString")
    check('application/short_version="0.2.0"' not in presets,
          "the preset no longer carries the template default 0.2.0")
    check('application/version="4717999999"' in presets,
          "the exported preset carries the injected CFBundleVersion")

    shutil.rmtree(work, ignore_errors=True)
    print()
    if problems:
        print(f"RESULT: FAIL ({len(problems)} problem(s))")
        return 1
    print("RESULT: PASS")
    return 0


if __name__ == "__main__":
    sys.exit(main())
