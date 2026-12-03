#!/usr/bin/env python3
"""Compiles the folder-picker bridge into the exported Xcode project (#W167).

Why by injection rather than a Godot iOS plugin: a plugin needs a prebuilt `.a` for device *and*
simulator, built against Godot's plugin headers, shipped as a `.gdip` next to the project. The bridge
is one `.mm` whose only external surface is `godot_plugin_init`/`godot_plugin_deinit`, and the exported
project already links `libgodot.a` and carries Godot's iOS headers; adding the file to the app target's
Sources phase is one text edit on a file this build already rewrites (DEVELOPMENT_TEAM is stripped from
the same file every run). The cost is that it must be re-injected on every export - which is exactly
what this script is called to do.

What it does, and then checks:
  1. copies `OpenMaidDocuments.{mm,h}` into the exported project;
  2. registers a file reference + build file and appends the source to the app target's Sources phase;
  3. adds the Godot iOS plugin header directory to HEADER_SEARCH_PATHS (the bridge includes
     `godot_plugin.h`, which lives with the export templates, not in the project);
  4. reads the project back and fails unless the reference, the build file and the Sources entry are
     all present exactly once.

Usage:
    inject_document_picker.py <src-dir> <xcodeproj-dir> <godot-templates-dir>
Exit code 0 only when the project contains the bridge after the edit.
"""
from __future__ import annotations

import glob
import os
import re
import shutil
import sys

BRIDGE_SOURCES = ("OpenMaidDocuments.mm", "OpenMaidDocuments.h")


def unique_id(existing: set[str], seed: str) -> str:
    """A 24-hex-character pbxproj identifier that the project does not use yet."""
    import hashlib
    base = hashlib.sha1(seed.encode()).hexdigest().upper()
    for salt in range(100):
        candidate = (base[:22] + f"{salt:02X}")[:24]
        if candidate not in existing:
            return candidate
    raise SystemExit("could not allocate a pbxproj id")


def main(argv: list[str]) -> int:
    if len(argv) != 4:
        print(__doc__.splitlines()[0])
        return 2
    src_dir = os.path.abspath(argv[0])
    xcodeproj = os.path.abspath(argv[1])
    templates = os.path.abspath(argv[2])
    target_name = argv[3]
    pbxproj = os.path.join(xcodeproj, "project.pbxproj")
    if not os.path.isfile(pbxproj):
        print(f"error: no project.pbxproj under {xcodeproj}", file=sys.stderr)
        return 1

    project_dir = os.path.dirname(pbxproj)
    # The sources belong beside the .xcodeproj (the project's source root), not inside the .xcodeproj
    # bundle: a file reference resolves against the group's path, and a file inside the bundle is not
    # part of the source tree (#W183, run 47003046777: right target, still never compiled).
    source_root = os.path.dirname(xcodeproj)
    for name in BRIDGE_SOURCES:
        source = os.path.join(src_dir, name)
        if not os.path.isfile(source):
            print(f"error: {source} missing", file=sys.stderr)
            return 1
        shutil.copyfile(source, os.path.join(source_root, name))
    print(f"copied {', '.join(BRIDGE_SOURCES)} into {source_root}")

    text = open(pbxproj, encoding="utf-8").read()
    if "OpenMaidDocuments.mm" in text:
        print("project.pbxproj: bridge already referenced")
        return 0

    used = set(re.findall(r"\b[0-9A-F]{24}\b", text))
    file_ref = unique_id(used, "OpenMaidDocuments.mm")
    used.add(file_ref)
    build_ref = unique_id(used, "OpenMaidDocuments.mm build")

    # 1. PBXFileReference
    anchor = re.search(r"(\n\t\t[0-9A-F]{24} /\* [^*]+ \*/ = \{isa = PBXFileReference;)", text)
    if not anchor:
        print("error: no PBXFileReference section to anchor on", file=sys.stderr)
        return 1
    ref_line = (f"\n\t\t{file_ref} /* OpenMaidDocuments.mm */ = {{isa = PBXFileReference; "
                f"lastKnownFileType = sourcecode.cpp.objcpp; path = OpenMaidDocuments.mm; sourceTree = \"<group>\"; }};")
    text = text[:anchor.start(1)] + text[anchor.start(1):].replace(anchor.group(1), anchor.group(1) + ref_line, 1)

    # 1b. Put the file reference into the project's main group. A PBXFileReference that no group lists
    #     is not part of Xcode's file tree, and the target then never compiles it even though the
    #     Sources phase names it (run 47003046777: appended to the right target, file never built).
    project_block = re.search(r"mainGroup = ([0-9A-F]{24});", text)
    if not project_block:
        print("error: no mainGroup in the PBXProject block", file=sys.stderr)
        return 1
    group_id = project_block.group(1)
    group_block = re.search(r"\n\t\t" + group_id + r"(?: /\* [^*]*\*/)? = \{\n\t\t\tisa = PBXGroup;(.*?)\n\t\t\};",
                            text, re.DOTALL)
    if not group_block:
        print(f"error: PBXGroup {group_id} not found", file=sys.stderr)
        return 1
    children = re.search(r"children = \(\n?", group_block.group(1))
    if not children:
        print(f"error: group {group_id} has no children list", file=sys.stderr)
        return 1
    insert_at = group_block.start(1) + children.end()
    text = text[:insert_at] + f"\t\t\t\t{file_ref} /* OpenMaidDocuments.mm */,\n" + text[insert_at:]
    print(f"project.pbxproj: file reference added to main group {group_id}")

    # 2. PBXBuildFile
    anchor = re.search(r"(\n\t\t[0-9A-F]{24} /\* [^*]+ \*/ = \{isa = PBXBuildFile;)", text)
    if not anchor:
        print("error: no PBXBuildFile section to anchor on", file=sys.stderr)
        return 1
    build_line = (f"\n\t\t{build_ref} /* OpenMaidDocuments.mm in Sources */ = {{isa = PBXBuildFile; "
                  f"fileRef = {file_ref} /* OpenMaidDocuments.mm */; }};")
    text = text[:anchor.start(1)] + text[anchor.start(1):].replace(anchor.group(1), anchor.group(1) + build_line, 1)

    # 3. Append to the app target's Sources phase. The project has several native targets (Godot's
    #    template ships more than the app), so the phase is found through the target, not by picking
    #    whichever list is longest - a file added to the wrong target is never compiled (measured in
    #    run 46999401950: xcodebuild's log contained no OpenMaidDocuments at all).
    targets = list(re.finditer(r"\n\t\t([0-9A-F]{24}) /\* ([^*]+) \*/ = \{\n\t\t\tisa = PBXNativeTarget;(.*?)\n\t\t\};",
                              text, re.DOTALL))
    if not targets:
        print("error: no PBXNativeTarget in the project", file=sys.stderr)
        return 1
    wanted = [t for t in targets if t.group(2).strip() == target_name]
    if not wanted:
        print(f"error: no native target named {target_name!r}; targets: "
              f"{[t.group(2).strip() for t in targets]}", file=sys.stderr)
        return 1
    target = wanted[0]
    phase_match = re.search(r"([0-9A-F]{24}) /\* Sources \*/,", target.group(3))
    if not phase_match:
        print(f"error: target {target_name!r} has no Sources build phase", file=sys.stderr)
        return 1
    phase_id = phase_match.group(1)
    phases = list(re.finditer(r"\n\t\t" + phase_id + r" /\* Sources \*/ = \{\n\t\t\tisa = PBXSourcesBuildPhase;(.*?)\n\t\t\};",
                              text, re.DOTALL))
    if not phases:
        print(f"error: PBXSourcesBuildPhase {phase_id} not found", file=sys.stderr)
        return 1
    phase = phases[0]
    entry = f"\n\t\t\t\t{build_ref} /* OpenMaidDocuments.mm in Sources */,"
    body = phase.group(1)
    if "files = (" in body:
        new_body = body.replace("files = (", "files = (" + entry, 1)
    else:
        new_body = body + "\n\t\t\tfiles = (" + entry + "\n\t\t\t);"
    text = text[:phase.start(1)] + new_body + text[phase.end(1):]
    print(f"project.pbxproj: appended to target {target_name!r} (phase {phase_id})")

    # 4. HEADER_SEARCH_PATHS: the bridge includes Godot's plugin header from the templates.
    header_dir = None
    for candidate in ("ios/plugin", "plugin", "godot/ios/plugin"):
        path = os.path.join(templates, candidate)
        if os.path.isdir(path):
            header_dir = path
            break
    if header_dir is None:
        print(f"warning: no Godot plugin header directory under {templates}", file=sys.stderr)
    else:
        text = re.sub(r"(HEADER_SEARCH_PATHS = \(\n)", r'\1\t\t\t\t"%s",\n' % header_dir.replace("\\", "/"), text, count=1)
        print(f"HEADER_SEARCH_PATHS += {header_dir}")

    open(pbxproj, "w", encoding="utf-8", newline="\n").write(text)

    # 5. Read it back: the bridge must be referenced, built, and compiled exactly once.
    check = open(pbxproj, encoding="utf-8").read()
    problems = []
    if check.count("OpenMaidDocuments.mm in Sources") != 2:      # build file + sources entry
        problems.append(f"Sources/build-file entries: {check.count('OpenMaidDocuments.mm in Sources')}")
    if "sourcecode.cpp.objcpp" not in check:
        problems.append("no objc++ file reference")
    if check.count("OpenMaidDocuments.mm") < 3:
        problems.append("too few references")
    if problems:
        print("error: " + "; ".join(problems), file=sys.stderr)
        return 1
    print("project.pbxproj: OpenMaidDocuments.mm is in the app target's Sources phase")
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
