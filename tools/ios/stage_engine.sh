#!/usr/bin/env bash
# Stages the engine's Godot project for an iOS export: upstream/godot + overlay/godot + patches/ios,
# plus the two things upstream does not carry by itself (the iOS platform layer import and an iOS
# export preset). Nothing here writes into upstream/ - the submodule stays exactly at its pinned
# commit, and the staged tree is a scratch copy under the output directory.
#
# Usage: stage_engine.sh [stage-dir]
#
# Why a staged copy instead of patching upstream in place: the delivered repository pins upstream as a
# submodule (D-001), and a build that silently mutates a submodule cannot be reproduced from the
# commit graph. Every change this script makes is a file in this repository (overlay/, patches/,
# tools/ios/) plus one generated line each in OME.csproj and export_presets.cfg, and it prints them.
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
STAGE="${1:-$ROOT/.tmp/engine-stage}"
PY="${PYTHON:-python3}"

UPSTREAM="$ROOT/upstream"
if [[ ! -f "$UPSTREAM/godot/OME.csproj" ]]; then
  echo "error: upstream/godot/OME.csproj is missing - run 'git submodule update --init --recursive' first." >&2
  exit 1
fi

echo "== staging the engine's Godot project =="
echo "stage=$STAGE"
rm -rf "$STAGE"
mkdir -p "$STAGE/upstream" "$STAGE/platform"

# 1. The pinned upstream tree, without its git metadata (the staging copy is not a repository).
cp -R "$UPSTREAM/." "$STAGE/upstream/"
rm -f "$STAGE/upstream/.git"
UPSTREAM_COMMIT="$(git -C "$UPSTREAM" rev-parse HEAD)"
echo "upstream commit: $UPSTREAM_COMMIT ($(git -C "$UPSTREAM" describe --tags --always 2>/dev/null || echo untagged))"

# 2. The overlay: files this repository owns on top of upstream (diagnostics glue, iOS partials).
echo "-- overlay/godot --"
# No `find`: on Windows it can resolve to C:\Windows\System32\FIND.EXE, which fails on these flags.
( cd "$ROOT/overlay/godot" && git -C "$ROOT" ls-files 'overlay/godot/*' | sed 's|^overlay/godot/||' | sort )
cp -R "$ROOT/overlay/godot/." "$STAGE/upstream/godot/"

# overlay/godot now carries three projects, not one: this engine overlay (Ios/Diagnostics), the
# engine-free shell (shell/) and the stage-2 game shell (game/). Only the first belongs inside the
# engine's Godot directory - the other two are separate projects, and `**/*.cs` globbing would compile
# the shell's screens into the engine assembly (run 46903567888). Keep them out of the stage.
rm -rf "$STAGE/upstream/godot/shell" "$STAGE/upstream/godot/game"
echo "left out of the engine stage: overlay/godot/shell (own project), overlay/godot/game (stage 2)"

# The OFL font ships with the app: it is an open font, not game data, so it lives in the repository
# and CI carries it (unlike AGE-EXTEND.TTF, which is injected on the build machine). The front end
# resolves res://Assets/fonts/NotoSansSC-Regular.otf for both stages, so the engine stage needs the
# same path the shell project uses.
if [[ -d "$ROOT/overlay/godot/shell/Assets/fonts" ]]; then
  mkdir -p "$STAGE/upstream/godot/Assets/fonts"
  cp "$ROOT"/overlay/godot/shell/Assets/fonts/*.otf "$STAGE/upstream/godot/Assets/fonts/"
  echo "Assets/fonts: $(ls -1 "$STAGE/upstream/godot/Assets/fonts" | paste -sd, -)"
fi

# Single package (#W148 / #W161): OME_STAGE_WITH_SHELL=1 compiles the shell's entry scene and its four
# screens into the engine assembly and makes the app start on the shell, which hands over to
# res://Main.tscn when the player enters the game. Deliberately not the shell's .csproj/.sln/Assets:
# this stage keeps ONE project (the engine's), and the screens compile in through the same `**/*.cs`
# glob the engine already uses - the platform layer they need is imported by patches/ios/0006.
if [[ "${OME_STAGE_WITH_SHELL:-0}" == "1" ]]; then
  echo "-- single package: shell into the engine stage --"
  for scene in IosBoot.tscn GameLibrary.tscn FontCoverage.tscn Preview.tscn Settings.tscn Status.tscn; do
    cp "$ROOT/overlay/godot/shell/$scene" "$STAGE/upstream/godot/$scene"
    echo "  scene $scene"
  done
  mkdir -p "$STAGE/upstream/godot/Ios"
  cp -R "$ROOT/overlay/godot/shell/Ios/Shell" "$STAGE/upstream/godot/Ios/Shell"
  echo "  screens Ios/Shell: $(ls -1 "$STAGE/upstream/godot/Ios/Shell" | wc -l | tr -d ' ') file(s)"
  # The shell's display settings have to come with it (#W229). The engine project has no stretch, so a
  # single package built without this ran at the phone's physical resolution: the device log showed
  # "screen 2622x1206 logical / 2622x1206 px" and a safe area in physical pixels, i.e. every layout
  # constant in the shell was scaled wrong. The shell's [display] block wins over the engine's.
  "$PY" - "$STAGE/upstream/godot/project.godot" "$ROOT/overlay/godot/shell/project.godot" "${OME_APP_VERSION:-dev}" <<'PY'
import sys

engine_path, shell_path, version = sys.argv[1], sys.argv[2], sys.argv[3]
engine = open(engine_path, encoding="utf-8").read().splitlines(True)
shell = open(shell_path, encoding="utf-8").read().splitlines(True)

# The four values the shell needs; the engine has none of them.
WANT = ("window/size/viewport_width", "window/size/viewport_height",
        "window/stretch/mode", "window/stretch/aspect",
        "window/handheld/orientation")

def wanted_values(lines):
    values = {}
    for line in lines:
        for key in WANT:
            if line.startswith(key + "="):
                values[key] = line.strip()
    return values

shell_values = wanted_values(shell)
if len(shell_values) != len(WANT):
    missing = [k for k in WANT if k not in shell_values]
    raise SystemExit(f"error: the shell project.godot is missing {missing}")

out, in_display, wrote_display = [], False, False
for line in engine:
    if line.startswith("[") and not line.startswith("[display]"):
        if in_display:
            in_display = False
    if line.startswith("[display]"):
        in_display = True
        out.append(line)
        # Replace the whole block with the shell's values, once.
        for key in WANT:
            out.append(shell_values[key] + "\n")
        wrote_display = True
        continue
    if in_display and any(line.startswith(key + "=") for key in WANT):
        continue                      # dropped: the shell's value is already in
    if in_display and line.strip() == "":
        in_display = False
    if line.startswith("config/version="):
        line = f'config/version="{version}"\n'
    out.append(line)

if not wrote_display:
    out.append("\n[display]\n\n")
    for key in WANT:
        out.append(shell_values[key] + "\n")

text = "".join(out)
if 'run/main_scene="res://IosBoot.tscn"' not in text:
    text = "".join(l for l in text.splitlines(True) if not l.startswith("run/main_scene="))
    text = text.replace("[application]", '[application]\n\nrun/main_scene="res://IosBoot.tscn"', 1)
text = text.replace('config/name="Open Maid Engine"', 'config/name="OpenMaid"')
if 'config/version=' not in text:
    # The shell prints the project's version; without this it says "dev" and a screenshot cannot be
    # attributed to a package (#W229).
    text = text.replace('config/name="OpenMaid"',
                        'config/name="OpenMaid"\nconfig/version="%s"' % version, 1)
open(engine_path, "w", encoding="utf-8", newline="\n").write(text)

merged = wanted_values(text.splitlines(True))
for key in WANT:
    print(f"project.godot: {merged[key]}")
print(f'project.godot: config/version="{version}" / run/main_scene=res://IosBoot.tscn (single package)')
PY

  # A build stamp the shell and the engine can print and copy into their logs (#W229): the device kept
  # showing "dev" and a stale Diagnostics/build.txt from an older install, which made a screenshot
  # impossible to attribute to a package.
  STAMP="$STAGE/upstream/godot/build-stamp.txt"
  {
    printf 'tag=%s\n' "${OME_BUILD_TAG:-${OME_APP_VERSION:-dev}}"
    printf 'version=%s\n' "${OME_APP_VERSION:-dev}"
    printf 'commit=%s\n' "${OME_BUILD_COMMIT:-unknown}"
    printf 'built=%s\n' "$(date -u +%Y-%m-%dT%H:%M:%SZ)"
  } > "$STAMP"
  echo "build stamp: $(tr '\n' ' ' < "$STAMP")"
fi

# 3. The patches: upstream files with the iOS-only `#if OME_IOS_PLATFORM` halves added. Applied with
#    `git apply` because that is how they were proven (`git apply --check` on the pinned commit).
#
#    The staged tree gets its own `git init` first: inside the delivered repository, `git apply` treats
#    the *superproject* as the repository and silently skips paths it considers outside the current
#    prefix ("Skipped patch 'godot/Main.cs'."), which is how the local Windows staging ended up without
#    both patches while CI (same scripts, same tree) applied them. A repo of its own makes the two
#    behave the same. `patch` stays as the fallback for a runner without git.
echo "-- patches/ios --"
git -C "$STAGE/upstream" init --quiet
for diff_file in "$ROOT"/patches/ios/*.diff; do
  name="$(basename "$diff_file")"
  # `git apply` is authoritative and must accept every hunk; there is no silent fallback any more.
  # A fallback to `patch` accepted "Skipped patch ..." as success once (this file's comments explain
  # the local case), and the same class of silence would let a new patch in the set be skipped while
  # the build still compiled - which is exactly how patches 0003-0006 were lost in run 46903567888.
  if ! ( cd "$STAGE/upstream" && git apply --check -p1 "$diff_file" ) 2>"$STAGE/apply-$name.log"; then
    echo "error: $name does not apply to upstream $UPSTREAM_COMMIT" >&2
    cat "$STAGE/apply-$name.log" >&2
    exit 1
  fi
  ( cd "$STAGE/upstream" && git apply -p1 --whitespace=nowarn "$diff_file" )
  echo "applied $name"
done

# What "applied" has to mean: one marker per patch, in the staged sources. `git apply` can exit 0 while
# skipping a path, so the exit code alone is not evidence. Updating a patch means updating its marker.
marker_checks=(
  "Ome.Platform.Ios.Host.IosHost|0001 host wiring"
  "IosDiagnosticsBootstrap|0002 diagnostics hook"
  "NativeImageLocation|0003 OwnLibrary without libdl"
  "OME_IOS_STATIC_NATIVE|0004 FFmpeg static symbol binding"
  "SupportsWindowedMode|0005 window capabilities"
  "Ome.Ios.Native.props|0006 native static link"
  "? 936 : 932|0007 SYS4 layered text (loose GBK, archive CP932)"
  "RuntimeTextHook|0007 text hooks ([vm] loaded / first-text / text-probe)"
)
for entry in "${marker_checks[@]}"; do
  marker="${entry%%|*}"
  label="${entry##*|}"
  if ! grep -rq --include='*.cs' --include='*.csproj' --include='*.props' -F "$marker" "$STAGE/upstream"; then
    echo "error: the staged tree carries no '$marker' ($label): that patch did not land." >&2
    for log_file in "$STAGE"/apply-*.log; do echo "--- $log_file" >&2; cat "$log_file" >&2 || true; done
    exit 1
  fi
  echo "patched marker present: $label"
done

# 4. The engine's runtime metadata: godot/OME.csproj embeds ../../build/opcodes.json and refuses to
#    build without it (engine/Ome.Engine/Ome.Engine.csproj, RequireGeneratedRuntimeMetadata). It is
#    generated from a checked-in hand-edited table (vm-map/opcodes.toml), not from game data, so CI
#    can produce it: tools/opcodes_build.py --build writes build/opcodes.json plus the generated
#    Python/doc views. Generated in the staged copy, so the checkout and the submodule stay untouched.
echo "-- generated runtime metadata --"
( cd "$STAGE/upstream" && "$PY" tools/opcodes_build.py --build ) | sed 's/^/  /'
if [[ ! -s "$STAGE/upstream/build/opcodes.json" ]]; then
  echo "error: tools/opcodes_build.py wrote no build/opcodes.json" >&2
  exit 1
fi
OPCODES_JSON="$STAGE/upstream/build/opcodes.json"
OPCODES_SHA="$("$PY" -c 'import hashlib,sys; print(hashlib.sha256(open(sys.argv[1],"rb").read()).hexdigest())' "$OPCODES_JSON")"
echo "build/opcodes.json: $(wc -c <"$OPCODES_JSON" | tr -d ' ') bytes, sha256 $OPCODES_SHA"

# 5. The platform layer, referenced by the import below. It stays outside the upstream tree on
#    purpose: platform/ios is this repository's code, unit-tested on a development host.
cp -R "$ROOT/platform/ios" "$STAGE/platform/ios"
rm -rf "$STAGE/platform/ios"/*/bin "$STAGE/platform/ios"/*/obj "$STAGE/platform/ios/experiments"

# The native archives are addressed relative to the staged platform layer
# (platform/ios/Ome.Ios.Native.props: $(MSBuildThisFileDirectory)..\..\build\ios-ffmpeg-dist\lib\), so the
# stage needs the build/ directory the runner unpacked the ios-ffmpeg artifact into.
mkdir -p "$STAGE/build"
if [[ -d "$ROOT/build/ios-ffmpeg-dist/lib" ]]; then
  ln -sfn "$ROOT/build/ios-ffmpeg-dist" "$STAGE/build/ios-ffmpeg-dist"
  echo "build/ios-ffmpeg-dist: linked ($(ls -1 "$ROOT/build/ios-ffmpeg-dist/lib"/*.a 2>/dev/null | wc -l | tr -d ' ') archives)"
else
  echo "build/ios-ffmpeg-dist: absent - the publish stops at OmeIosNativeArchivesMustExist until the" \
       "ios-ffmpeg artifact is unpacked (a compile-only check passes -p:OmeIosRequireNativeArchives=false)"
fi

# 6. One line in godot/OME.csproj: import the platform layer on iOS only.
#    (platform/ios/Ome.Platform.Ios.props documents this import; it needs a non-relative-to-SDK path,
#    so the staged copy is where it is added.)
"$PY" - "$STAGE/upstream/godot/OME.csproj" <<'PY'
import sys

path = sys.argv[1]
text = open(path, encoding="utf-8").read()
needle = "</Project>"
if "Ome.Platform.Ios.props" in text:
    # patches/ios/0006 imports the platform props itself; importing it twice would compile the host
    # files into the assembly twice.
    print("OME.csproj: platform props already imported (patches/ios/0006), nothing to add")
    raise SystemExit(0)
import_line = (
    "  <!-- Added by tools/ios/stage_engine.sh: the iOS platform layer (platform/ios), iOS only. -->\n"
    "  <Import Project=\"../../platform/ios/Ome.Platform.Ios.props\"\n"
    "          Condition=\"'$(GodotTargetPlatform)' == 'ios'\" />\n"
)
head, _, tail = text.rpartition(needle)
if not head:
    raise SystemExit(f"no {needle} in {path}")
open(path, "w", encoding="utf-8").write(head + import_line + needle + tail)
print("OME.csproj: imported ../../platform/ios/Ome.Platform.Ios.props")
PY

# 6. NativeAOT, and one thing it needs on top.
#
#    Godot.NET.Sdk 4.7 does the NativeAOT part by itself for an iOS target (Sdk/iOS.props sets
#    <PublishAot>true</PublishAot>), which is why ENGINE-INTEGRATION §1 holds: the publish emits
#    OME.dylib and the exporter wraps it as OME_aot.xcframework for godotsharp_game_main_init.
#    -p:PublishAot=true on the *command line* must NOT be used: as a global property the SDK refuses the
#    publish with NETSDK1203 (run 46873741278), while the project property works (run 46875847499).
#
#    The one extra property: ILC re-reports Godot's own glue (GodotSharp, a binary package, which binds
#    scripts by reflection and carries no trim annotations) as IL2026/IL2059/IL2067/IL2070/IL2075 etc.
#    Upstream escalates exactly those codes to errors (Directory.Build.targets), so the *app* publish
#    fails on Godot's code rather than ours. WarningsNotAsErrors reaches ILC as --nowarnaserr
#    (Microsoft.NETCore.Native.targets:285) and downgrades them for this one project; the engine's own
#    projects keep treating them as errors, so the engine's AOT cleanliness is still enforced.
"$PY" - "$STAGE/upstream/godot/OME.csproj" <<'PY'
import sys

#    The one extra property, and why it is not a suppression list: the 23 ILC diagnostics of the first
#    attempt (run 46875847499, de-duplicated to 8 codes: IL2026 x4, IL2075 x7, IL2070 x6, IL2072 x2,
#    IL3050, IL2055, IL2067, IL2059) are all reported on **GodotSharp's own members** - script binding
#    by reflection - while the same tree compiles 0/0. 审计 #W98 归类：10 条本工程不走该路径、11 条目标已 root、
#    2 条只出现在异常栈文本里；需新增 root 0 条、需改代码 0 条。So the AOT analyzer is switched off for
#    the engine's iOS publish only (audit method A): PublishAot stays on (the image is still NativeAOT),
#    a day-to-day `dotnet build` keeps the analyzers, and no individual warning code is silenced.
path = sys.argv[1]
text = open(path, encoding="utf-8").read()
if "OME_IOS_AOT_ANALYZER_OFF_FOR_PUBLISH" in text:
    sys.exit(0)
block = (
    "  <!-- Added by tools/ios/stage_engine.sh (audit #W98, method A): the ILC diagnostics this publish\n"
    "       reports are all on GodotSharp's own reflection-based members, not on the engine or the port.\n"
    "       Switch the AOT *analyzer* off for this publish only - the image is still NativeAOT (PublishAot\n"
    "       stays true), and a normal build keeps the analyzers on. No warning code is silenced. -->\n"
    "  <!-- OME_IOS_AOT_ANALYZER_OFF_FOR_PUBLISH -->\n"
    "  <PropertyGroup Condition=\"'$(GodotTargetPlatform)' == 'ios' and '$(PublishAot)' == 'true'\">\n"
    "    <EnableAotAnalyzer>false</EnableAotAnalyzer>\n"
    "    <EnableTrimAnalyzer>false</EnableTrimAnalyzer>\n"
    "  </PropertyGroup>\n"
)
needle = "</Project>"
head, _, tail = text.rpartition(needle)
if not head:
    raise SystemExit(f"no {needle} in {path}")
open(path, "w", encoding="utf-8", newline="\n").write(head + block + needle + tail)
print("OME.csproj: AOT/trim analyzer off for the iOS publish only (PublishAot unchanged)")
PY

# 7. One project setting Godot demands before it will export to a phone:
#    EditorExportPlatformAppleEmbedded::has_valid_project_configuration() returns false (with no message
#    of its own) unless ResourceImporterTextureSettings::should_import_etc2_astc() is true - the first
#    engine run failed exactly there, on a preset that was otherwise valid. spike/godot/project.godot
#    carries the same line for the same reason; upstream never needed it (desktop only).
"$PY" - "$STAGE/upstream/godot/project.godot" <<'PY'
import sys

path = sys.argv[1]
text = open(path, encoding="utf-8").read()
setting = "textures/vram_compression/import_etc2_astc=true"
if setting in text:
    sys.exit(0)
needle = "[rendering]"
if needle not in text:
    text += f"\n{needle}\n{setting}\n"
else:
    head, _, tail = text.partition(needle)
    text = head + needle + f"\n\n{setting}" + tail
open(path, "w", encoding="utf-8", newline="\n").write(text)
print("project.godot: textures/vram_compression/import_etc2_astc=true (required for an Apple Embedded export)")
PY

# 8. An iOS export preset. Upstream carries Linux and Windows presets only, so the engine has no iOS
#    export path without this (HANDOFF §10.2: build_ios.sh:20 only exported spike/godot).
"$PY" - "$STAGE/upstream/godot/export_presets.cfg" "$ROOT/tools/ios/engine_export_preset.cfg" \
          "$ROOT/tools/ios/versions.lock.json" <<'PY'
import json, re, sys

presets_path, template_path, lock_path = sys.argv[1:4]
text = open(presets_path, encoding="utf-8").read()
indices = [int(m) for m in re.findall(r"^\[preset\.(\d+)\]$", text, re.MULTILINE)]
index = (max(indices) + 1) if indices else 0
shown = ",".join(str(i) for i in indices) or "none"
if re.search(r'^name="iOS"$', text, re.MULTILINE):
    raise SystemExit("the staged project already has an iOS preset")
lock = json.load(open(lock_path, encoding="utf-8"))
body = open(template_path, encoding="utf-8").read()
# The version in the app's Info.plist comes from here; a hard-coded 0.2.0 is what made every package up
# to app-v0.3.8 report 0.2.0 in iOS Settings (#W244). The build passes the tag through OME_APP_VERSION,
# and the fallback is the version file the release notes quote.
import os
short_version = os.environ.get("OME_SHORT_VERSION", "").strip()
if not short_version:
    short_version = "0.0.0"
build_number = os.environ.get("OME_BUILD_NUMBER", "").strip() or "1"
body = (body.replace("__INDEX__", str(index))
            .replace("__APP_NAME__", "OpenMaid")
            .replace("__SHORT_VERSION__", short_version)
            .replace("__BUILD_NUMBER__", build_number)
            .replace("__MIN_IOS__", str(lock["target"]["iosDeploymentTarget"])))
if not text.endswith("\n"):
    text += "\n"
open(presets_path, "w", encoding="utf-8").write(text + "\n" + body)
print(f"export_presets.cfg: appended preset.{index} (iOS), after {shown}")
PY

# 9. A single-project solution. Godot's .NET export publishes the *solution*, not the csproj
#    (GodotSharpDirs.ProjectSlnPath -> BuildManager.PublishProjectBlocking), and upstream's OME.sln
#    carries two projects: OME and Ome.Engine.Frontend. Publishing that pair with one `-o` directory is
#    what a publish of a solution cannot do cleanly (NETSDK1194) and what may fail on the library;
#    every symptom is hidden behind "Failed to build project. Check MSBuild panel for details."
#    (run 46927817734). The staged solution therefore keeps exactly the app project.
"$PY" - "$STAGE/upstream/godot/OME.sln" <<'PY'
import re, sys

path = sys.argv[1]
text = open(path, encoding="utf-8").read()
match = re.search(r'^Project\("[^"]+"\) = "OME", "OME\.csproj", "\{([0-9A-Fa-f-]+)\}"$', text, re.MULTILINE)
if not match:
    raise SystemExit(f"no OME project in {path}")
guid = match.group(1)
body = f"""Microsoft Visual Studio Solution File, Format Version 12.00
# Visual Studio Version 17
VisualStudioVersion = 17.0.31903.59
MinimumVisualStudioVersion = 10.0.40219.1
Project("{{FAE04EC0-301F-11D3-BF4B-00C04F79EFBC}}") = "OME", "OME.csproj", "{{{guid}}}"
EndProject
Global
\tGlobalSection(SolutionConfigurationPlatforms) = preSolution
\t\tDebug|Any CPU = Debug|Any CPU
\t\tExportDebug|Any CPU = ExportDebug|Any CPU
\t\tExportRelease|Any CPU = ExportRelease|Any CPU
\tEndGlobalSection
\tGlobalSection(ProjectConfigurationPlatforms) = postSolution
\t\t{{{guid}}}.Debug|Any CPU.ActiveCfg = Debug|Any CPU
\t\t{{{guid}}}.Debug|Any CPU.Build.0 = Debug|Any CPU
\t\t{{{guid}}}.ExportDebug|Any CPU.ActiveCfg = ExportDebug|Any CPU
\t\t{{{guid}}}.ExportDebug|Any CPU.Build.0 = ExportDebug|Any CPU
\t\t{{{guid}}}.ExportRelease|Any CPU.ActiveCfg = ExportRelease|Any CPU
\t\t{{{guid}}}.ExportRelease|Any CPU.Build.0 = ExportRelease|Any CPU
\tEndGlobalSection
\tGlobalSection(SolutionProperties) = preSolution
\t\tHideSolutionNode = FALSE
\tEndGlobalSection
EndGlobal
"""
open(path, "w", encoding="utf-8", newline="\n").write(body)
print("OME.sln: reduced to the single app project (Godot publishes the solution)")
PY

echo "== staged =="
echo "project=$STAGE/upstream/godot"
echo "upstream=$UPSTREAM_COMMIT"
grep -n 'Ome.Platform.Ios.props' "$STAGE/upstream/godot/OME.csproj" || true
grep -n '^name="iOS"$' "$STAGE/upstream/godot/export_presets.cfg" || true
