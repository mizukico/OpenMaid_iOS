#!/usr/bin/env python3
"""Offline test for tools/ios/inject_aot_framework.py (#W220).

The fixture is a real Godot 4.7 export (tools/ios/tests/pbxproj/OpenMaid.xcodeproj/project.pbxproj, from
run 46885557447) *minus* the entries Godot writes for a successful NativeAOT export, which is exactly the
state our failing exports produce. Everything the injector does is text editing, so these checks run on
Windows: they are the same five things #W220 asks the build to prove before the archive.
"""
from __future__ import annotations

import os
import re
import shutil
import subprocess
import sys
import tempfile

HERE = os.path.dirname(os.path.abspath(__file__))
INJECTOR = os.path.join(os.path.dirname(HERE), "inject_aot_framework.py")
FIXTURE = os.path.join(HERE, "pbxproj", "OpenMaid.xcodeproj", "project.pbxproj")
FRAMEWORK = "OME.framework"
RUNTIME_SEARCH = "@executable_path/Frameworks"
GODOT_AOT_IDS = ("589384010000000000000001", "589384010000000000000002", "589384010000000000000003")


def strip_godot_export(text: str) -> str:
    kept = []
    for line in text.splitlines(keepends=True):
        if any(i in line for i in GODOT_AOT_IDS) or "OME_aot" in line or "OME.framework" in line:
            continue
        kept.append(line)
    return "".join(kept)


def check(ok: bool, message: str, problems: list[str]) -> None:
    print(("PASS  " if ok else "FAIL  ") + message)
    if not ok:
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
    stripped = strip_godot_export(open(FIXTURE, encoding="utf-8").read())
    open(target, "w", encoding="utf-8", newline="\n").write(stripped)
    check(FRAMEWORK not in stripped, "fixture starts without the engine framework", problems)

    publish = os.path.join(work, "publish", "ios-arm64")
    os.makedirs(publish)
    with open(os.path.join(publish, "OME.dylib"), "wb") as handle:
        handle.write(b"\xcf\xfa\xed\xfe" + b"\0" * 508)
    # xcodebuild is not available here: provide the xcframework the injector would have created, so the
    # framework copy path (slice -> <project>/OME.framework) is what gets exercised.
    slice_dir = os.path.join(work, "OME_aot.xcframework", "ios-arm64", FRAMEWORK)
    os.makedirs(slice_dir)
    with open(os.path.join(slice_dir, "OME"), "wb") as handle:
        handle.write(b"\xcf\xfa\xed\xfe" + b"\0" * 508)
    with open(os.path.join(slice_dir, "Info.plist"), "w", encoding="utf-8", newline="\n") as handle:
        handle.write("<plist><dict/></plist>\n")

    first = subprocess.run([sys.executable, INJECTOR, project, publish, "OpenMaid"], capture_output=True, text=True)
    print(first.stdout.strip() or first.stderr.strip())
    check(first.returncode == 0, "first injection succeeds", problems)

    injected = open(target, encoding="utf-8").read()
    app = re.search(r"\n\t+(D0BCFE3318AEBDA2004A7AAE)(?: /\* [^*]*\*/)? = \{\n\t+isa = PBXNativeTarget;(.*?)\n\t+\};",
                    injected, re.DOTALL)
    check(app is not None, "the app target is still parseable", problems)
    app_body = app.group(2) if app else ""
    embed_ids = re.findall(r"([0-9A-F]{24}) /\* Embed Frameworks \*/,", app_body)
    check(len(embed_ids) == 1, "the app target lists exactly one Embed Frameworks phase", problems)
    embed_body = ""
    if embed_ids:
        block = re.search(r"\n\t+" + embed_ids[0] + r"(?: /\* [^*]*\*/)? = \{\n\t+isa = PBXCopyFilesBuildPhase;(.*?)\n\t+\};",
                          injected, re.DOTALL)
        embed_body = block.group(1) if block else ""
        check("dstSubfolderSpec = 10" in embed_body, "the embed phase copies into the bundle's Frameworks/", problems)
    files = re.search(r"files = \((.*?)\);", embed_body, re.DOTALL)
    check(bool(files and files.group(1).strip()), "the embed phase's files list is not empty", problems)
    check(f"{FRAMEWORK} in Embed Frameworks" in injected, "an embed build file references the framework", problems)
    check("fileRef = " in injected and f"{FRAMEWORK} */ = {{isa = PBXFileReference; lastKnownFileType = wrapper.framework"
          in injected, "the framework has a file reference", problems)
    check(f"{FRAMEWORK} in Frameworks" in injected, "the Frameworks link phase references the framework", problems)
    check(RUNTIME_SEARCH in injected, f"LD_RUNPATH_SEARCH_PATHS names {RUNTIME_SEARCH}", problems)
    check('FRAMEWORK_SEARCH_PATHS = (' in injected and '"$(SRCROOT)"' in injected,
          "FRAMEWORK_SEARCH_PATHS includes $(SRCROOT) so -framework OME resolves", problems)
    check("-Wl,-u,_godotsharp_game_main_init" in injected,
          "OTHER_LDFLAGS marks the engine entry point undefined (forces the link into the app)", problems)
    check('"-framework",' in injected and '"OME",' in injected,
          "OTHER_LDFLAGS passes -framework OME (the phase entry alone never reached the linker)", problems)
    check(os.path.isfile(os.path.join(work, FRAMEWORK, "OME")), "the framework was materialised next to the project", problems)
    check("\r\n" not in injected, "the project keeps LF endings", problems)
    check(injected.count("{") == injected.count("}"), "braces stay balanced", problems)

    second = subprocess.run([sys.executable, INJECTOR, project, publish, "OpenMaid"], capture_output=True, text=True)
    print(second.stdout.strip() or second.stderr.strip())
    check(second.returncode == 0, "second run exits 0", problems)
    check(open(target, encoding="utf-8").read() == injected, "second run changes nothing (idempotent)", problems)

    shutil.rmtree(work, ignore_errors=True)
    print()
    if problems:
        print(f"RESULT: FAIL ({len(problems)} problem(s))")
        return 1
    print(f"RESULT: PASS ({16} checks)")
    return 0


if __name__ == "__main__":
    sys.exit(main())
