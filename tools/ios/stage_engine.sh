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
( cd "$ROOT/overlay/godot" && find . -type f ! -name '.gitkeep' -print | sed 's|^\./||' | sort )
cp -R "$ROOT/overlay/godot/." "$STAGE/upstream/godot/"

# 3. The patches: upstream files with the iOS-only `#if OME_IOS_PLATFORM` halves added. Applied with
#    `git apply` because that is how they were proven (`git apply --check` on the pinned commit);
#    `patch` is the fallback for a tree without repository metadata.
echo "-- patches/ios --"
for diff_file in "$ROOT"/patches/ios/*.diff; do
  name="$(basename "$diff_file")"
  if ( cd "$STAGE/upstream" && git apply --verbose -p1 --whitespace=nowarn "$diff_file" ) 2>"$STAGE/apply-$name.log"; then
    echo "applied $name"
  elif ( cd "$STAGE/upstream" && patch -p1 --batch --forward <"$diff_file" ) >"$STAGE/apply-$name.log" 2>&1; then
    echo "applied $name (patch)"
  else
    echo "error: $name does not apply to upstream $UPSTREAM_COMMIT" >&2
    cat "$STAGE/apply-$name.log" >&2
    exit 1
  fi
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

# 6. One line in godot/OME.csproj: import the platform layer on iOS only.
#    (platform/ios/Ome.Platform.Ios.props documents this import; it needs a non-relative-to-SDK path,
#    so the staged copy is where it is added.)
"$PY" - "$STAGE/upstream/godot/OME.csproj" <<'PY'
import sys

path = sys.argv[1]
text = open(path, encoding="utf-8").read()
needle = "</Project>"
if "Ome.Platform.Ios.props" in text:
    sys.exit(0)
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

# 6. A release for iOS is NativeAOT. This has to be set before any project is evaluated, not inside
#    OME.csproj at the end: NativeLib and the TrimmerRootAssembly items there are conditional on
#    PublishAot, and MSBuild evaluates a property group where it stands in the document - an
#    appended PublishAot would leave both at their default, and the trimmer would then drop Godot's
#    entry points. Directory.Build.props is evaluated first, so every condition sees it.
cat > "$STAGE/upstream/Directory.Build.props" <<'XML'
<Project>
  <!-- Added by tools/ios/stage_engine.sh (see internal docs ENGINE-INTEGRATION.md §2): the iOS release is
       a NativeAOT library, OME.dylib, that Godot loads through godotsharp_game_main_init. Set here, before
       the projects are evaluated, so OME.csproj's own conditional NativeLib / TrimmerRootAssembly groups
       (evaluated in document order) see it. -->
  <PropertyGroup Condition="'$(GodotTargetPlatform)' == 'ios'">
    <PublishAot>true</PublishAot>
    <NativeLib>Shared</NativeLib>
  </PropertyGroup>
</Project>
XML
echo "upstream/Directory.Build.props: PublishAot=NativeLib=Shared for GodotTargetPlatform=ios"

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
body = (body.replace("__INDEX__", str(index))
            .replace("__APP_NAME__", "OpenMaid")
            .replace("__SHORT_VERSION__", "0.2.0")
            .replace("__MIN_IOS__", str(lock["target"]["iosDeploymentTarget"])))
if not text.endswith("\n"):
    text += "\n"
open(presets_path, "w", encoding="utf-8").write(text + "\n" + body)
print(f"export_presets.cfg: appended preset.{index} (iOS), after {shown}")
PY

echo "== staged =="
echo "project=$STAGE/upstream/godot"
echo "upstream=$UPSTREAM_COMMIT"
grep -n 'Ome.Platform.Ios.props' "$STAGE/upstream/godot/OME.csproj" || true
grep -n '^name="iOS"$' "$STAGE/upstream/godot/export_presets.cfg" || true
