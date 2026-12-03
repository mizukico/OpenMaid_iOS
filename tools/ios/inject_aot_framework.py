#!/usr/bin/env python3
"""Wedges a self-published NativeAOT library into an exported Godot iOS project (#W214).

Why: Godot's own publish inside `--export-release` reports "Failed to build project" for the engine
while the *same* `dotnet publish`, run by this build with identical arguments, succeeds (runs 47024221525,
47036946720, 47044770126). The product is fine; the exporter's invocation is not. So this build does that
step itself: create `OME_aot.xcframework` from `OME.dylib`, then register it in the project.

Layout facts from the real export (tools/ios/tests/pbxproj/OpenMaid.xcodeproj/project.pbxproj, Godot 4.7):
  * line endings LF, object headers with TWO tabs, fields with FOUR tabs
  * the app target already has a `PBXCopyFilesBuildPhase` named "Embed Frameworks" with
    `dstSubfolderSpec = 10`, and a `PBXFrameworksBuildPhase`
  * every regex here is indentation-agnostic (`\\t+`) because that shape is Godot's, not ours

Usage:
    inject_aot_framework.py <xcodeproj-dir> <publish-dir> <target-name>
Exit code 0 only when the framework is created, injected and verified; running it twice is a no-op.
"""
from __future__ import annotations

import hashlib
import os
import re
import subprocess
import sys

FRAMEWORK = "OME_aot.xcframework"
LIBRARY = "OME.dylib"
NAME = "OME"                     # the framework/binary name inside the xcframework, as Godot's own build

FRAMEWORK_INFO_PLIST = """<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
	<key>CFBundleDevelopmentRegion</key><string>en</string>
	<key>CFBundleExecutable</key><string>%s</string>
	<key>CFBundleIdentifier</key><string>org.openmaid.ome.OME</string>
	<key>CFBundleInfoDictionaryVersion</key><string>6.0</string>
	<key>CFBundleName</key><string>%s</string>
	<key>CFBundlePackageType</key><string>FMWK</string>
	<key>CFBundleShortVersionString</key><string>0.3.0</string>
	<key>CFBundleVersion</key><string>1</string>
	<key>MinimumOSVersion</key><string>27.0</string>
</dict>
</plist>
"""

OBJECT_HEADER = r"\n\t+([0-9A-F]{24})(?: /\* [^*]*\*/)? = \{"
PHASE_BLOCK = r"\n\t+%s(?: /\* [^*]*\*/)? = \{\n\t+isa = PBX[A-Za-z]+;(.*?)\n\t+\};"


def unique_id(existing: set[str], seed: str) -> str:
    base = hashlib.sha1(seed.encode()).hexdigest().upper()
    for salt in range(100):
        candidate = (base[:22] + f"{salt:02X}")[:24]
        if candidate not in existing:
            return candidate
    raise SystemExit("could not allocate a pbxproj id")


def find_phase_body(text: str, phase_id: str) -> str | None:
    match = re.search(PHASE_BLOCK % phase_id, text, re.DOTALL)
    return match.group(1) if match else None


def append_to_phase(text: str, phase_id: str, entry: str) -> str:
    """Adds one files entry to the phase's `files = ( … )` list, keeping the file's own style."""
    body = find_phase_body(text, phase_id)
    if body is None:
        raise SystemExit(f"phase {phase_id} not found")
    files = re.search(r"files = \(\n?", body)
    if not files:
        raise SystemExit(f"phase {phase_id} has no files list")
    phase_match = re.search(PHASE_BLOCK % phase_id, text, re.DOTALL)
    at = phase_match.start(1) + files.end()
    return text[:at] + entry + text[at:]


def main(argv: list[str]) -> int:
    if len(argv) != 3:
        print(__doc__.splitlines()[0])
        return 2
    xcodeproj = os.path.abspath(argv[0])
    publish_dir = os.path.abspath(argv[1])
    target_name = argv[2]
    pbxproj = os.path.join(xcodeproj, "project.pbxproj")
    source_root = os.path.dirname(xcodeproj)
    if not os.path.isfile(pbxproj):
        print(f"error: no project.pbxproj under {xcodeproj}", file=sys.stderr)
        return 1

    text = open(pbxproj, encoding="utf-8").read()
    if FRAMEWORK in text:
        print(f"project.pbxproj: {FRAMEWORK} already referenced (idempotent no-op)")
        return 0

    library = os.path.join(publish_dir, LIBRARY)
    if not os.path.isfile(library):
        print(f"error: {library} missing; run the publish first", file=sys.stderr)
        return 1
    xcframework = os.path.join(source_root, FRAMEWORK)
    if not os.path.isdir(xcframework):
        # The slice must be a *framework*, not a bare dylib: `-create-xcframework -library` produces a
        # library slice, and Xcode then links it but never copies it into the bundle (run 47049478071:
        # the app came out with no Frameworks directory at all). Godot's own aot xcframework holds
        # OME.framework/OME, so the same shape is built here.
        framework_dir = os.path.join(os.path.dirname(publish_dir), "OME.framework")
        os.makedirs(os.path.join(framework_dir, "Headers"), exist_ok=True)
        executable = os.path.join(framework_dir, NAME)
        with open(library, "rb") as src, open(executable, "wb") as dst:
            dst.write(src.read())
        os.chmod(executable, 0o755)
        installed = subprocess.run(["install_name_tool", "-id", f"@rpath/{NAME}.framework/{NAME}", executable],
                                   capture_output=True, text=True)
        if installed.returncode != 0:
            print(installed.stderr.strip(), file=sys.stderr)
            print("warning: install_name_tool could not set the framework id", file=sys.stderr)
        with open(os.path.join(framework_dir, "Info.plist"), "w", encoding="utf-8", newline="\n") as plist:
            plist.write(FRAMEWORK_INFO_PLIST % (NAME, NAME))
        result = subprocess.run(["xcodebuild", "-create-xcframework", "-framework", framework_dir,
                                 "-output", xcframework], capture_output=True, text=True)
        print((result.stdout or result.stderr).strip())
        if result.returncode != 0:
            print(f"error: xcodebuild -create-xcframework exited {result.returncode}", file=sys.stderr)
            return 1
    slices = sorted(os.listdir(xcframework))
    print(f"xcframework: {xcframework} ({slices})")
    device_slice = os.path.join(xcframework, "ios-arm64", f"{NAME}.framework")
    if not os.path.isdir(device_slice):
        print(f"error: {xcframework} has no ios-arm64/{NAME}.framework slice: "
              f"{os.listdir(os.path.join(xcframework, 'ios-arm64')) if os.path.isdir(os.path.join(xcframework, 'ios-arm64')) else 'none'}",
              file=sys.stderr)
        return 1
    print(f"device slice: {device_slice} ({sorted(os.listdir(device_slice))})")

    # --- the app target: its name, its Frameworks phase and its Embed Frameworks copy phase ----------
    targets = []
    for match in re.finditer(r"\n\t+([0-9A-F]{24})(?: /\* ([^*]*)\*/)? = \{\n\t+isa = PBXNativeTarget;(.*?)\n\t+\};",
                             text, re.DOTALL):
        name = (match.group(2) or "").strip()
        if not name:
            name = (re.search(r"name = \"?([A-Za-z0-9_]+)\"?;", match.group(3)) or [None, ""])[1]
        targets.append((name, match.group(1), match.group(3)))
    if not targets:
        print("error: no PBXNativeTarget in the project", file=sys.stderr)
        return 1
    print("native targets: " + ", ".join(f"{name}({tid})" for name, tid, _ in targets))
    app = [t for t in targets if t[0] == target_name]
    if not app:
        print(f"error: no native target named {target_name!r}", file=sys.stderr)
        return 1
    _, target_id, target_body = app[0]
    print(f"target {target_name}: {target_id}")
    phases = re.findall(r"([0-9A-F]{24}) /\* ([^*]+) \*/,", target_body)
    print("build phases: " + ", ".join(f"{name}({pid})" for pid, name in phases))
    frameworks_phase = next((pid for pid, name in phases if name.strip() == "Frameworks"), None)
    embed_phase = next((pid for pid, name in phases if name.strip() == "Embed Frameworks"), None)
    if frameworks_phase is None:
        print("error: the target has no Frameworks build phase", file=sys.stderr)
        return 1
    if embed_phase is None:
        # Create one: a copy-files phase into the bundle's Frameworks/ directory (#W214).
        embed_phase = unique_id(set(re.findall(r"\b[0-9A-F]{24}\b", text)), "Embed Frameworks phase")
        phase_block = (f"\n\t\t{embed_phase} /* Embed Frameworks */ = {{\n"
                       f"\t\t\tisa = PBXCopyFilesBuildPhase;\n"
                       f"\t\t\tbuildActionMask = 2147483647;\n"
                       f"\t\t\tdstPath = \"\";\n"
                       f"\t\t\tdstSubfolderSpec = 10;\n"
                       f"\t\t\tfiles = (\n\t\t\t);\n"
                       f"\t\t\tname = \"Embed Frameworks\";\n"
                       f"\t\t\trunOnlyForDeploymentPostprocessing = 0;\n\t\t}};")
        marker = "\n/* Begin PBXCopyFilesBuildPhase section */"
        if marker in text:
            text = text.replace(marker, marker + phase_block, 1)
        else:
            text = text.replace("\n/* Begin PBXFileReference section */",
                                phase_block + "\n/* Begin PBXFileReference section */", 1)
        text = text.replace(f"\t\t\t\t{phases[-1][0]} /* {phases[-1][1].strip()} */,",
                            f"\t\t\t\t{phases[-1][0]} /* {phases[-1][1].strip()} */,\n"
                            f"\t\t\t\t{embed_phase} /* Embed Frameworks */,", 1)
        print(f"created Embed Frameworks phase {embed_phase}")

    used = set(re.findall(r"\b[0-9A-F]{24}\b", text))
    file_ref = unique_id(used, FRAMEWORK + " ref")
    used.add(file_ref)
    link_build = unique_id(used, FRAMEWORK + " link")
    used.add(link_build)
    embed_build = unique_id(used, FRAMEWORK + " embed")

    # --- file reference -----------------------------------------------------------------------------
    anchor = re.search(r"(\n\t+[0-9A-F]{24}(?: /\* [^*]*\*/)? = \{isa = PBXFileReference;)", text)
    if not anchor:
        print("error: no PBXFileReference section", file=sys.stderr)
        return 1
    ref_line = (f"\n\t\t{file_ref} /* {FRAMEWORK} */ = {{isa = PBXFileReference; "
                f"lastKnownFileType = wrapper.xcframework; path = {FRAMEWORK}; sourceTree = \"<group>\"; }};")
    text = text[:anchor.start(1)] + text[anchor.start(1):].replace(anchor.group(1), anchor.group(1) + ref_line, 1)

    # --- build files --------------------------------------------------------------------------------
    anchor = re.search(r"(\n\t+[0-9A-F]{24}(?: /\* [^*]*\*/)? = \{isa = PBXBuildFile;)", text)
    if not anchor:
        print("error: no PBXBuildFile section", file=sys.stderr)
        return 1
    build_lines = (f"\n\t\t{link_build} /* {FRAMEWORK} in Frameworks */ = {{isa = PBXBuildFile; "
                   f"fileRef = {file_ref} /* {FRAMEWORK} */; }};"
                   f"\n\t\t{embed_build} /* {FRAMEWORK} in Embed Frameworks */ = {{isa = PBXBuildFile; "
                   f"fileRef = {file_ref} /* {FRAMEWORK} */; settings = {{ATTRIBUTES = (RemoveHeadersOnCopy, ); }}; }};")
    text = text[:anchor.start(1)] + text[anchor.start(1):].replace(anchor.group(1), anchor.group(1) + build_lines, 1)

    # --- group membership ---------------------------------------------------------------------------
    project_block = re.search(r"mainGroup = ([0-9A-F]{24});", text)
    if not project_block:
        print("error: no mainGroup", file=sys.stderr)
        return 1
    group_id = project_block.group(1)
    group = re.search(PHASE_BLOCK % group_id, text, re.DOTALL)
    if not group:
        print(f"error: PBXGroup {group_id} not found", file=sys.stderr)
        return 1
    children = re.search(r"children = \(\n?", group.group(1))
    if not children:
        print("error: main group has no children", file=sys.stderr)
        return 1
    at = group.start(1) + children.end()
    text = text[:at] + f"\t\t\t\t{file_ref} /* {FRAMEWORK} */,\n" + text[at:]

    # --- both phases ---------------------------------------------------------------------------------
    text = append_to_phase(text, frameworks_phase, f"\t\t\t\t\t{link_build} /* {FRAMEWORK} in Frameworks */,\n")
    text = append_to_phase(text, embed_phase, f"\t\t\t\t\t{embed_build} /* {FRAMEWORK} in Embed Frameworks */,\n")
    open(pbxproj, "w", encoding="utf-8", newline="\n").write(text)

    # --- read back ------------------------------------------------------------------------------------
    check = open(pbxproj, encoding="utf-8").read()
    problems = []
    if check.count(f"{FRAMEWORK} in Frameworks") < 2:
        problems.append("framework link entry")
    if check.count(f"{FRAMEWORK} in Embed Frameworks") < 2:
        problems.append("framework embed entry")
    if "wrapper.xcframework" not in check:
        problems.append("xcframework file reference")
    if f"{FRAMEWORK} */," not in check:
        problems.append("group membership")
    if problems:
        print("error: " + ", ".join(problems), file=sys.stderr)
        return 1
    print(f"project.pbxproj: {FRAMEWORK} linked and embedded in target {target_name!r}")
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
