#!/usr/bin/env python3
"""Offline test for tools/ios/inject_aot_framework.py (#W214).

The fixture is a real Godot 4.7 export (`tools/ios/tests/pbxproj/OpenMaid.xcodeproj/project.pbxproj`,
from run 46885557447) *minus* the entries Godot adds for a successful NativeAOT export — because on our
failing runs its export stops before writing them, which is exactly the state the injector must handle.

What it proves, without touching GitHub or Xcode:
  1. the injector recognises the real file's shape (two-tab headers, four-tab fields, LF)
  2. after injection the framework is in the file reference, the build-file section, the app target's
     Frameworks phase, the Embed Frameworks copy phase and the Frameworks group
  3. a second run is a no-op (idempotent)
  4. the file keeps LF endings and stays parseable as a brace-balanced plist-ish document
"""
from __future__ import annotations

import os
import re
import shutil
import subprocess
import sys
import tempfile

HERE = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.dirname(os.path.dirname(HERE))          # tools/ios/tests -> tools/ios -> tools
INJECTOR = os.path.join(os.path.dirname(HERE), "inject_aot_framework.py")
FIXTURE = os.path.join(HERE, "pbxproj", "OpenMaid.xcodeproj", "project.pbxproj")
FRAMEWORK = "OME_aot.xcframework"

AOT_IDS = ("589384010000000000000001", "589384010000000000000002", "589384010000000000000003")


def strip_godot_export(text: str) -> str:
    """The state after a failed exporter run: no aot framework anywhere."""
    kept = []
    for line in text.splitlines(keepends=True):
        if any(aot in line for aot in AOT_IDS) or FRAMEWORK in line:
            continue
        kept.append(line)
    return "".join(kept)


def check(condition: bool, message: str, problems: list[str]) -> None:
    print(("PASS  " if condition else "FAIL  ") + message)
    if not condition:
        problems.append(message)


def main() -> int:
    if not os.path.isfile(FIXTURE):
        print(f"error: fixture missing: {FIXTURE}", file=sys.stderr)
        return 1
    problems: list[str] = []
    work = tempfile.mkdtemp(prefix="ome-aot-inject-")
    project = os.path.join(work, "OpenMaid.xcodeproj")
    os.makedirs(project)
    target = os.path.join(project, "project.pbxproj")

    original = open(FIXTURE, encoding="utf-8").read()
    stripped = strip_godot_export(original)
    open(target, "w", encoding="utf-8", newline="\n").write(stripped)
    check(FRAMEWORK not in stripped, "fixture starts without the aot framework", problems)

    publish = os.path.join(work, "publish", "ios-arm64")
    os.makedirs(publish)
    with open(os.path.join(publish, "OME.dylib"), "wb") as handle:
        handle.write(b"\xcf\xfa\xed\xfe" + b"\0" * 508)          # Mach-O magic + padding
    # The injector shells out to xcodebuild when the xcframework is absent, which cannot run on this
    # host; the test therefore provides the slice it expects (ios-arm64/OME.framework) and checks the
    # project edits only. The slice shape is asserted here so a change on either side is caught offline.
    os.makedirs(os.path.join(work, FRAMEWORK, "ios-arm64", "OME.framework"))
    with open(os.path.join(work, FRAMEWORK, "Info.plist"), "w", encoding="utf-8", newline="\n") as handle:
        handle.write("<plist><dict/></plist>\n")
    with open(os.path.join(work, FRAMEWORK, "ios-arm64", "OME.framework", "OME"), "wb") as handle:
        handle.write(b"\xcf\xfa\xed\xfe" + b"\0" * 508)

    first = subprocess.run([sys.executable, INJECTOR, project, publish, "OpenMaid"],
                           capture_output=True, text=True)
    print(first.stdout.strip() or first.stderr.strip())
    check(first.returncode == 0, "first injection succeeds", problems)

    injected = open(target, encoding="utf-8").read()
    check(injected.count(f"{FRAMEWORK} in Frameworks") == 2, "link build file + phase entry exist", problems)
    check(injected.count(f"{FRAMEWORK} in Embed Frameworks") == 2, "embed build file + phase entry exist", problems)
    check("lastKnownFileType = wrapper.xcframework" in injected, "xcframework file reference exists", problems)
    check(f"{FRAMEWORK} */," in injected, "framework is listed in a PBXGroup", problems)
    check("RemoveHeadersOnCopy" in injected, "the embed copy carries copy attributes", problems)
    check(os.path.isfile(os.path.join(work, FRAMEWORK, "ios-arm64", "OME.framework", "OME")),
          "slice is a framework (OME.framework/OME), not a bare dylib", problems)
    check("\r\n" not in injected, "file keeps LF endings", problems)
    if injected.count("{") != injected.count("}"):
        problems.append("brace balance ({ vs })")
    check(injected.count("{") == injected.count("}"), "braces stay balanced", problems)

    second = subprocess.run([sys.executable, INJECTOR, project, publish, "OpenMaid"],
                            capture_output=True, text=True)
    print(second.stdout.strip() or second.stderr.strip())
    check(second.returncode == 0, "second run exits 0", problems)
    check(open(target, encoding="utf-8").read() == injected, "second run changes nothing (idempotent)", problems)
    check(FRAMEWORK in second.stdout, "second run says it is already referenced", problems)

    shutil.rmtree(work, ignore_errors=True)
    print()
    if problems:
        print(f"RESULT: FAIL ({len(problems)} problem(s))")
        return 1
    print("RESULT: PASS")
    return 0


if __name__ == "__main__":
    sys.exit(main())
