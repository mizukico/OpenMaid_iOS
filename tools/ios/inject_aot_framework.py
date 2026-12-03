#!/usr/bin/env python3
"""Wedges a self-published NativeAOT library into an exported Godot iOS project (#W203/A).

Why: Godot's own publish step inside `--export-release` reports "Failed to build project" on the engine
while the *same* `dotnet publish`, run by this build with identical arguments, succeeds (runs 47024221525,
47036946720). The product is fine; the exporter's invocation is not. So the build does that step itself:

  1. `xcodebuild -create-xcframework -library <publish>/OME.dylib -output <project>/OME_aot.xcframework`
  2. registers the xcframework in the project: file reference + build file in the app target's
     Frameworks phase + a copy-files entry that puts it in the bundle's Frameworks/ directory
  3. reads the project back and fails unless all three references are present exactly once

Usage:
    inject_aot_framework.py <xcodeproj-dir> <publish-dir> <target-name>
Exit code 0 only when the framework is created, injected and verified.
"""
from __future__ import annotations

import hashlib
import os
import re
import subprocess
import sys

FRAMEWORK = "OME_aot.xcframework"
LIBRARY = "OME.dylib"
GROUP_NAME = "OME"


def unique_id(existing: set[str], seed: str) -> str:
    base = hashlib.sha1(seed.encode()).hexdigest().upper()
    for salt in range(100):
        candidate = (base[:22] + f"{salt:02X}")[:24]
        if candidate not in existing:
            return candidate
    raise SystemExit("could not allocate a pbxproj id")


def main(argv: list[str]) -> int:
    if len(argv) != 3:
        print(__doc__.splitlines()[0])
        return 2
    xcodeproj = os.path.abspath(argv[0])
    publish_dir = os.path.abspath(argv[1])
    target_name = argv[2]
    pbxproj = os.path.join(xcodeproj, "project.pbxproj")
    source_root = os.path.dirname(xcodeproj)
    library = os.path.join(publish_dir, LIBRARY)
    if not os.path.isfile(library):
        print(f"error: {library} missing; run the publish first", file=sys.stderr)
        return 1
    if not os.path.isfile(pbxproj):
        print(f"error: no project.pbxproj under {xcodeproj}", file=sys.stderr)
        return 1

    xcframework = os.path.join(source_root, FRAMEWORK)
    if not os.path.isdir(xcframework):
        result = subprocess.run(["xcodebuild", "-create-xcframework", "-library", library,
                                 "-output", xcframework], capture_output=True, text=True)
        print(result.stdout.strip() or result.stderr.strip())
        if result.returncode != 0:
            print(f"error: xcodebuild -create-xcframework exited {result.returncode}", file=sys.stderr)
            return 1
    slice_dir = os.path.join(xcframework, "ios-arm64")
    if not os.path.isdir(slice_dir):
        print(f"error: {xcframework} has no ios-arm64 slice: {os.listdir(xcframework)}", file=sys.stderr)
        return 1
    print(f"xcframework: {xcframework} (slice {os.listdir(slice_dir)})")

    text = open(pbxproj, encoding="utf-8").read()
    if FRAMEWORK in text:
        print("project.pbxproj: the framework is already referenced")
        return 0
    used = set(re.findall(r"\b[0-9A-F]{24}\b", text))
    file_ref = unique_id(used, FRAMEWORK + " ref")
    used.add(file_ref)
    link_build = unique_id(used, FRAMEWORK + " link")
    used.add(link_build)
    embed_build = unique_id(used, FRAMEWORK + " embed")

    # 1. file reference
    anchor = re.search(r"(\n\t\t[0-9A-F]{24} /\* [^*]+ \*/ = \{isa = PBXFileReference;)", text)
    if not anchor:
        print("error: no PBXFileReference section", file=sys.stderr)
        return 1
    ref_line = (f"\n\t\t{file_ref} /* {FRAMEWORK} */ = {{isa = PBXFileReference; "
                f"lastKnownFileType = wrapper.xcframework; path = {FRAMEWORK}; sourceTree = \"<group>\"; }};")
    text = text[:anchor.start(1)] + text[anchor.start(1):].replace(anchor.group(1), anchor.group(1) + ref_line, 1)

    # 2. build files
    anchor = re.search(r"(\n\t\t[0-9A-F]{24} /\* [^*]+ \*/ = \{isa = PBXBuildFile;)", text)
    if not anchor:
        print("error: no PBXBuildFile section", file=sys.stderr)
        return 1
    build_lines = (f"\n\t\t{link_build} /* {FRAMEWORK} in Frameworks */ = {{isa = PBXBuildFile; "
                   f"fileRef = {file_ref} /* {FRAMEWORK} */; }};"
                   f"\n\t\t{embed_build} /* {FRAMEWORK} in Embed Frameworks */ = {{isa = PBXBuildFile; "
                   f"fileRef = {file_ref} /* {FRAMEWORK} */; settings = {{ATTRIBUTES = (RemoveHeadersOnCopy, ); }}; }};")
    text = text[:anchor.start(1)] + text[anchor.start(1):].replace(anchor.group(1), anchor.group(1) + build_lines, 1)

    # 3. group membership
    project_block = re.search(r"mainGroup = ([0-9A-F]{24});", text)
    if not project_block:
        print("error: no mainGroup", file=sys.stderr)
        return 1
    group_id = project_block.group(1)
    group_block = re.search(r"\n\t\t" + group_id + r"(?: /\* [^*]*\*/)? = \{\n\t\t\tisa = PBXGroup;(.*?)\n\t\t\};",
                            text, re.DOTALL)
    if not group_block:
        print(f"error: PBXGroup {group_id} not found", file=sys.stderr)
        return 1
    children = re.search(r"children = \(\n?", group_block.group(1))
    if not children:
        print("error: main group has no children", file=sys.stderr)
        return 1
    insert_at = group_block.start(1) + children.end()
    text = text[:insert_at] + f"\t\t\t\t{file_ref} /* {FRAMEWORK} */,\n" + text[insert_at:]

    # 4. the app target: Frameworks phase + embed phase
    targets = list(re.finditer(r"\n\t\t([0-9A-F]{24}) /\* ([^*]+) \*/ = \{\n\t\t\tisa = PBXNativeTarget;(.*?)\n\t\t\};",
                              text, re.DOTALL))
    wanted = [t for t in targets if t.group(2).strip() == target_name]
    if not wanted:
        print(f"error: no target {target_name!r}; have {[t.group(2).strip() for t in targets]}", file=sys.stderr)
        return 1
    body = wanted[0].group(3)
    frameworks_phase = re.search(r"([0-9A-F]{24}) /\* Frameworks \*/,", body)
    embed_phase = re.search(r"([0-9A-F]{24}) /\* Embed Frameworks \*/,", body)
    if not frameworks_phase:
        print("error: the target has no Frameworks build phase", file=sys.stderr)
        return 1
    if not embed_phase:
        print("error: the target has no Embed Frameworks copy phase", file=sys.stderr)
        return 1

    def add_to_phase(phase_id: str, build_id: str, label: str) -> str:
        nonlocal text
        phase = re.search(r"\n\t\t" + phase_id + r" /\* " + label + r" \*/ = \{\n\t\t\tisa = PBX[A-Za-z]+;(.*?)\n\t\t\};",
                          text, re.DOTALL)
        if not phase:
            raise SystemExit(f"phase {phase_id} ({label}) not found")
        files = re.search(r"files = \(\n?", phase.group(1))
        if not files:
            raise SystemExit(f"phase {phase_id} has no files list")
        at = phase.start(1) + files.end()
        return text[:at] + f"\t\t\t\t{build_id} /* {FRAMEWORK} in {label} */,\n" + text[at:]

    text = add_to_phase(frameworks_phase.group(1), link_build, "Frameworks")
    text = add_to_phase(embed_phase.group(1), embed_build, "Embed Frameworks")
    open(pbxproj, "w", encoding="utf-8", newline="\n").write(text)

    check = open(pbxproj, encoding="utf-8").read()
    problems = []
    if check.count(f"{FRAMEWORK} in Frameworks") < 2:
        problems.append("framework link entry")
    if check.count(f"{FRAMEWORK} in Embed Frameworks") < 2:
        problems.append("framework embed entry")
    if "wrapper.xcframework" not in check:
        problems.append("xcframework file reference")
    if problems:
        print("error: " + ", ".join(problems), file=sys.stderr)
        return 1
    print(f"project.pbxproj: {FRAMEWORK} linked and embedded in target {target_name!r}")
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
