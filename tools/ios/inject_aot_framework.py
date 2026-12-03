#!/usr/bin/env python3
"""Embeds the self-published NativeAOT engine as a framework in an exported Godot iOS project (#W220).

Situation: Godot's own publish inside `--export-release` reports "Failed to build project" for the engine
while the *same* `dotnet publish`, run by this build with identical arguments, succeeds (runs 47024221525,
47036946720, 47057014227). The exporter's invocation is broken; its product is not. So this build does the
step itself:

  1. `xcodebuild -create-xcframework` around an `OME.framework` built from `OME.dylib`
     (keeps the "a *_aot.xcframework exists in the export" gate honest, and gives the device slice)
  2. copy the device slice `ios-arm64/OME.framework` next to the project and register **that framework**
     (not the xcframework) for linking and for the bundle's Frameworks/ directory
  3. make sure `LD_RUNPATH_SEARCH_PATHS` names `@executable_path/Frameworks`
  4. read the project back and fail unless: the app target lists the embed phase, that phase's `files`
     is non-empty and points at this framework, the Frameworks link phase references it, and the run path
     is set

Everything here is text editing on the real project file, so the same checks run on Windows
(tools/ios/tests/test_inject_aot_framework.py).
"""
from __future__ import annotations

import hashlib
import os
import re
import shutil
import subprocess
import sys

XC_FRAMEWORK = "OME_aot.xcframework"      # the gate looks for this
FRAMEWORK = "OME.framework"              # what is embedded and linked
NAME = "OME"
RUNTIME_SEARCH = "@executable_path/Frameworks"

PHASE_BLOCK = r"\n\t+%s(?: /\* [^*]*\*/)? = \{\n\t+isa = PBX[A-Za-z]+;(.*?)\n\t+\};"

FRAMEWORK_INFO_PLIST = """<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
	<key>CFBundleDevelopmentRegion</key><string>en</string>
	<key>CFBundleExecutable</key><string>%s</string>
	<key>CFBundleIdentifier</key><string>org.openmaid.ome.%s</string>
	<key>CFBundleInfoDictionaryVersion</key><string>6.0</string>
	<key>CFBundleName</key><string>%s</string>
	<key>CFBundlePackageType</key><string>FMWK</string>
	<key>CFBundleShortVersionString</key><string>0.3.0</string>
	<key>CFBundleVersion</key><string>1</string>
	<key>MinimumOSVersion</key><string>27.0</string>
</dict>
</plist>
"""


def unique_id(existing: set[str], seed: str) -> str:
    base = hashlib.sha1(seed.encode()).hexdigest().upper()
    for salt in range(100):
        candidate = (base[:22] + f"{salt:02X}")[:24]
        if candidate not in existing:
            return candidate
    raise SystemExit("could not allocate a pbxproj id")


def phase_body(text: str, phase_id: str) -> str | None:
    match = re.search(PHASE_BLOCK % phase_id, text, re.DOTALL)
    return match.group(1) if match else None


def append_to_phase(text: str, phase_id: str, entry: str) -> str:
    body = phase_body(text, phase_id)
    if body is None:
        raise SystemExit(f"phase {phase_id} not found")
    files = re.search(r"files = \(\n?", body)
    if not files:
        raise SystemExit(f"phase {phase_id} has no files list")
    match = re.search(PHASE_BLOCK % phase_id, text, re.DOTALL)
    at = match.start(1) + files.end()
    return text[:at] + entry + text[at:]


def build_framework(publish_dir: str, source_root: str, xcframework: str) -> str:
    """Produces <source_root>/OME.framework (device), and the xcframework around it."""
    library = os.path.join(publish_dir, "OME.dylib")
    if not os.path.isfile(library):
        raise SystemExit(f"error: {library} missing; run the publish first")
    staging = os.path.join(source_root, ".aot-staging", FRAMEWORK)
    os.makedirs(os.path.join(staging, "Headers"), exist_ok=True)
    executable = os.path.join(staging, NAME)
    shutil.copyfile(library, executable)
    os.chmod(executable, 0o755)
    if shutil.which("install_name_tool"):
        result = subprocess.run(["install_name_tool", "-id", f"@rpath/{FRAMEWORK}/{NAME}", executable],
                                capture_output=True, text=True)
        if result.returncode != 0:
            print(result.stderr.strip(), file=sys.stderr)
            raise SystemExit("error: install_name_tool could not set the framework id")
    else:
        # Windows: no Mach-O tooling, and the offline test only needs the text edits. The runner has it.
        print("install_name_tool not present - skipping the id rewrite (offline test host)")
    with open(os.path.join(staging, "Info.plist"), "w", encoding="utf-8", newline="\n") as handle:
        handle.write(FRAMEWORK_INFO_PLIST % (NAME, NAME, NAME))
    if not os.path.isdir(xcframework):
        result = subprocess.run(["xcodebuild", "-create-xcframework", "-framework", staging,
                                 "-output", xcframework], capture_output=True, text=True)
        print((result.stdout or result.stderr).strip())
        if result.returncode != 0:
            raise SystemExit(f"error: xcodebuild -create-xcframework exited {result.returncode}")
    slice_framework = os.path.join(xcframework, "ios-arm64", FRAMEWORK)
    if not os.path.isdir(slice_framework):
        raise SystemExit(f"error: {xcframework} has no ios-arm64/{FRAMEWORK} slice")
    embedded = os.path.join(source_root, FRAMEWORK)
    if os.path.isdir(embedded):
        shutil.rmtree(embedded)
    shutil.copytree(slice_framework, embedded)
    print(f"embedded framework source: {embedded} ({sorted(os.listdir(embedded))})")
    if not os.path.isfile(os.path.join(embedded, NAME)):
        raise SystemExit(f"error: {embedded} has no executable {NAME}")   # #W220 item 4: before archive
    return embedded


def ensure_framework_link_flag(text: str) -> str:
    """Puts `-framework OME` in OTHER_LDFLAGS as well as in the Frameworks phase.

    The phase entry alone did not reach the linker: run 47072384258 archived with no `-framework OME`
    in the clang++ line (only the -L paths), so the forced symbol stayed undefined. ldflags are
    unambiguous, so the flag is set there too; the phase entry still drives the embed copy."""
    if '"-framework",' in text and '"OME",' in text:
        return text
    marker = '"-Wl,-u,_godotsharp_game_main_init",'
    if marker in text:
        text = text.replace(marker, marker + '\n\t\t\t\t\t"-framework",\n\t\t\t\t\t"OME",', 1)
        print("project.pbxproj: OTHER_LDFLAGS adds -framework OME")
    return text


def ensure_force_link(text: str, symbol: str) -> str:
    """Marks the engine entry point as undefined so the linker must take it from OME.framework.

    A framework listed in the Frameworks phase is only loaded when something needs it. The host
    resolves godotsharp_game_main_init from the empty shim, so ld dropped OME.framework entirely and
    the app ended up with no @rpath/OME.framework/OME load command (run 47061670753). `-u` marks the
    symbol undefined, which forces the link against the framework.
    """
    if symbol in text:
        return text
    marker = "LD_RUNPATH_SEARCH_PATHS = ("
    flag = ('\n\t\t\t\tOTHER_LDFLAGS = (\n'
            '\t\t\t\t\t"-Wl,' + symbol + '",\n'
            '\t\t\t\t\t"-framework",\n'
            '\t\t\t\t\t"OME",\n'
            '\t\t\t\t);')
    positions = [m.start() for m in re.finditer(re.escape(marker), text)]
    for pos in reversed(positions):
        end = text.find(");", pos)
        if end == -1:
            continue
        text = text[:end + 2] + flag + text[end + 2:]
    print(f"project.pbxproj: OTHER_LDFLAGS marks {symbol} undefined, forcing the link from {FRAMEWORK}")
    return text


def ensure_framework_search(text: str) -> str:
    """Adds $(SRCROOT) to FRAMEWORK_SEARCH_PATHS so `-framework OME` can find OME.framework.

    The framework sits next to the .xcodeproj. Without this the linker reports the forced symbol
    `_godotsharp_game_main_init` as undefined from `<initial-undefines>` and never opens the
    framework (run 47066002703)."""
    if "FRAMEWORK_SEARCH_PATHS" in text and '"$(SRCROOT)"' in text:
        return text
    entry = '\n\t\t\t\tFRAMEWORK_SEARCH_PATHS = (\n\t\t\t\t\t"$(SRCROOT)",\n\t\t\t\t\t"$(inherited)",\n\t\t\t\t);'
    marker = "LD_RUNPATH_SEARCH_PATHS = ("
    positions = [m.start() for m in re.finditer(re.escape(marker), text)]
    for pos in reversed(positions):
        end = text.find(");", pos)
        if end == -1:
            continue
        text = text[:end + 2] + entry + text[end + 2:]
    print("project.pbxproj: FRAMEWORK_SEARCH_PATHS includes $(SRCROOT)")
    return text


def ensure_runpath(text: str, target_id: str, body: str) -> str:
    """Adds @executable_path/Frameworks to every build configuration of this target."""
    config_ids = re.findall(r"([0-9A-F]{24}) /\* (?:Debug|Release|ExportRelease|ExportDebug) \*/", text)
    defect = False
    for config_id in set(config_ids):
        block = re.search(PHASE_BLOCK % config_id, text, re.DOTALL)
        if not block:
            continue
        if f'"{RUNTIME_SEARCH}"' in block.group(1) or RUNTIME_SEARCH in block.group(1):
            continue
        if "LD_RUNPATH_SEARCH_PATHS = (" in block.group(1):
            new_body = block.group(1).replace("LD_RUNPATH_SEARCH_PATHS = (",
                                              f'LD_RUNPATH_SEARCH_PATHS = (\n\t\t\t\t"{RUNTIME_SEARCH}",', 1)
        else:
            new_body = block.group(1) + f'\n\t\t\t\tLD_RUNPATH_SEARCH_PATHS = (\n\t\t\t\t\t"{RUNTIME_SEARCH}",\n\t\t\t\t);'
        text = text[:block.start(1)] + new_body + text[block.end(1):]
        defect = True
    if defect:
        print(f"project.pbxproj: {RUNTIME_SEARCH} added to LD_RUNPATH_SEARCH_PATHS")
    return text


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

    embedded = build_framework(publish_dir, source_root, os.path.join(source_root, XC_FRAMEWORK))

    # --- the app target ------------------------------------------------------------------------------
    targets = []
    for match in re.finditer(r"\n\t+([0-9A-F]{24})(?: /\* ([^*]*)\*/)? = \{\n\t+isa = PBXNativeTarget;(.*?)\n\t+\};",
                             text, re.DOTALL):
        name = (match.group(2) or "").strip()
        if not name:
            found = re.search(r'name = "?([A-Za-z0-9_]+)"?;', match.group(3))
            name = found.group(1) if found else ""
        targets.append((name, match.group(1), match.group(3)))
    if not targets:
        print("error: no PBXNativeTarget in the project", file=sys.stderr)
        return 1
    print("native targets: " + ", ".join(f"{n}({i})" for n, i, _ in targets))
    app = [t for t in targets if t[0] == target_name]
    if not app:
        print(f"error: no native target named {target_name!r}", file=sys.stderr)
        return 1
    _, target_id, target_body = app[0]
    phases = re.findall(r"([0-9A-F]{24}) /\* ([^*]+) \*/,", target_body)
    print(f"target {target_name} ({target_id}) phases: " + ", ".join(f"{n}({i})" for i, n in phases))
    frameworks_phase = next((i for i, n in phases if n.strip() == "Frameworks"), None)
    embed_phase = next((i for i, n in phases if n.strip() == "Embed Frameworks"), None)
    if frameworks_phase is None:
        print("error: the target has no Frameworks build phase", file=sys.stderr)
        return 1
    text = ensure_runpath(text, target_id, target_body)
    text = ensure_force_link(text, "-u,_godotsharp_game_main_init")
    text = ensure_framework_link_flag(text)
    text = ensure_framework_search(text)

    used = set(re.findall(r"\b[0-9A-F]{24}\b", text))
    if embed_phase is None:
        embed_phase = unique_id(used, "Embed Frameworks phase")
        used.add(embed_phase)
        block = (f"\n\t\t{embed_phase} /* Embed Frameworks */ = {{\n"
                 f"\t\t\tisa = PBXCopyFilesBuildPhase;\n"
                 f"\t\t\tbuildActionMask = 2147483647;\n"
                 f"\t\t\tdstPath = \"\";\n"
                 f"\t\t\tdstSubfolderSpec = 10;\n"
                 f"\t\t\tfiles = (\n\t\t\t);\n"
                 f"\t\t\tname = \"Embed Frameworks\";\n"
                 f"\t\t\trunOnlyForDeploymentPostprocessing = 0;\n\t\t}};")
        marker = "\n/* Begin PBXCopyFilesBuildPhase section */"
        if marker in text:
            text = text.replace(marker, marker + block, 1)
        else:
            text = text.replace("\n/* Begin PBXFileReference section */", block + "\n/* Begin PBXFileReference section */", 1)
        last = phases[-1]
        text = text.replace(f"\t\t\t\t{last[0]} /* {last[1].strip()} */,",
                            f"\t\t\t\t{last[0]} /* {last[1].strip()} */,\n\t\t\t\t{embed_phase} /* Embed Frameworks */,", 1)
        print(f"created Embed Frameworks phase {embed_phase} and put it in the app target")

    file_ref = unique_id(used, FRAMEWORK + " ref")
    used.add(file_ref)
    link_build = unique_id(used, FRAMEWORK + " link")
    used.add(link_build)
    embed_build = unique_id(used, FRAMEWORK + " embed")

    anchor = re.search(r"(\n\t+[0-9A-F]{24}(?: /\* [^*]*\*/)? = \{isa = PBXFileReference;)", text)
    if not anchor:
        print("error: no PBXFileReference section", file=sys.stderr)
        return 1
    ref_line = (f"\n\t\t{file_ref} /* {FRAMEWORK} */ = {{isa = PBXFileReference; "
                f"lastKnownFileType = wrapper.framework; name = {FRAMEWORK}; path = {FRAMEWORK}; "
                f"sourceTree = \"<group>\"; }};")
    text = text[:anchor.start(1)] + text[anchor.start(1):].replace(anchor.group(1), anchor.group(1) + ref_line, 1)

    anchor = re.search(r"(\n\t+[0-9A-F]{24}(?: /\* [^*]*\*/)? = \{isa = PBXBuildFile;)", text)
    if not anchor:
        print("error: no PBXBuildFile section", file=sys.stderr)
        return 1
    builds = (f"\n\t\t{link_build} /* {FRAMEWORK} in Frameworks */ = {{isa = PBXBuildFile; "
              f"fileRef = {file_ref} /* {FRAMEWORK} */; }};"
              f"\n\t\t{embed_build} /* {FRAMEWORK} in Embed Frameworks */ = {{isa = PBXBuildFile; "
              f"fileRef = {file_ref} /* {FRAMEWORK} */; settings = {{ATTRIBUTES = (RemoveHeadersOnCopy, ); }}; }};")
    text = text[:anchor.start(1)] + text[anchor.start(1):].replace(anchor.group(1), anchor.group(1) + builds, 1)

    project_block = re.search(r"mainGroup = ([0-9A-F]{24});", text)
    if not project_block:
        print("error: no mainGroup", file=sys.stderr)
        return 1
    group = re.search(PHASE_BLOCK % project_block.group(1), text, re.DOTALL)
    if not group:
        print("error: main group not found", file=sys.stderr)
        return 1
    children = re.search(r"children = \(\n?", group.group(1))
    if not children:
        print("error: main group has no children", file=sys.stderr)
        return 1
    at = group.start(1) + children.end()
    text = text[:at] + f"\t\t\t\t{file_ref} /* {FRAMEWORK} */,\n" + text[at:]

    text = append_to_phase(text, frameworks_phase, f"\t\t\t\t\t{link_build} /* {FRAMEWORK} in Frameworks */,\n")
    text = append_to_phase(text, embed_phase, f"\t\t\t\t\t{embed_build} /* {FRAMEWORK} in Embed Frameworks */,\n")
    open(pbxproj, "w", encoding="utf-8", newline="\n").write(text)

    # --- read back: the five things #W220 asks for ----------------------------------------------------
    check = open(pbxproj, encoding="utf-8").read()
    problems = []
    app_body = re.search(r"\n\t+" + target_id + r"(?: /\* [^*]*\*/)? = \{\n\t+isa = PBXNativeTarget;(.*?)\n\t+\};",
                         check, re.DOTALL).group(1)
    if embed_phase not in app_body:
        problems.append("the app target's buildPhases does not list the embed phase")
    embed_body = phase_body(check, embed_phase) or ""
    if embed_build not in embed_body:
        problems.append("the embed phase's files list does not carry the framework")
    framework_body = phase_body(check, frameworks_phase) or ""
    if link_build not in framework_body:
        problems.append("the Frameworks link phase does not reference the framework")
    if embed_build not in check or file_ref not in check:
        problems.append("build file / file reference missing")
    if RUNTIME_SEARCH not in check:
        problems.append("LD_RUNPATH_SEARCH_PATHS lacks " + RUNTIME_SEARCH)
    if problems:
        print("error: " + "; ".join(problems), file=sys.stderr)
        return 1
    print(f"project.pbxproj: {FRAMEWORK} in the app target, its Frameworks phase, its Embed Frameworks phase,"
          f" and {RUNTIME_SEARCH} on the run path")
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
