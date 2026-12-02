#!/usr/bin/env bash
# Stages the engine-free iOS shell as its own Godot project (GAME-SHELL.md §5, stage 1).
#
# The shell lives in overlay/godot/shell as a complete project: project.godot, IosShell.csproj, the four
# scenes and IosBoot.cs, with a ProjectReference to platform/ios/Ome.Platform.Ios. It references the
# engine nowhere, which is why it exports on its own - that is what makes a preview build possible
# before the engine is finished.
#
# This script copies that project to a scratch directory and adds the two things a phone export needs
# but the repository must not carry:
#   * textures/vram_compression/import_etc2_astc=true - without it Godot refuses an Apple Embedded
#     export and reports only an unrelated .NET warning (measured on the engine path, run 46872561426);
#   * a global.json pinning the locked .NET SDK, because the staged tree sits outside upstream/ and
#     would otherwise resolve whatever SDK the runner happens to ship.
# It also lets a staged Assets/hanzi-3656.txt through the export filter (stage_assets() below); the
# character list itself is game-derived data and is injected on the build machine, never committed.
#
# Usage: stage_shell.sh [stage-dir]
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
STAGE="${1:-$ROOT/.tmp/shell-stage}"
PY="${PYTHON:-python3}"
SRC="$ROOT/overlay/godot/shell"

for required in project.godot IosShell.csproj IosBoot.tscn; do
  if [[ ! -f "$SRC/$required" ]]; then
    echo "error: $SRC/$required is missing (the shell project is not where this script expects it)" >&2
    exit 1
  fi
done

echo "== staging the iOS shell (no engine) =="
echo "stage=$STAGE"
rm -rf "$STAGE"
mkdir -p "$STAGE/shell"
cp -R "$SRC/." "$STAGE/shell/"
find "$STAGE/shell" -type f | sed "s|$STAGE/||" | sort

# An app icon. Godot's iOS export refuses a project without one ("Export Icons: Invalid icon
# (icons/settings_58x58): ''", run 46893515258) because it derives every required size from the
# project icon. The shell carries none of its own, so it borrows the spike's - same product, and it
# keeps the shell package from being the only installable thing on the phone without an icon.
if [[ -f "$ROOT/spike/godot/icon.png" ]]; then
  cp "$ROOT/spike/godot/icon.png" "$STAGE/shell/icon.png"
  echo "icon.png: copied from spike/godot/icon.png ($(wc -c <"$STAGE/shell/icon.png" | tr -d ' ') bytes)"
else
  echo "error: spike/godot/icon.png is missing; the shell export needs an app icon" >&2
  exit 1
fi

# The pinned SDK, one level up: `dotnet --version` inside shell/ walks up and finds it.
"$PY" - "$ROOT/tools/ios/versions.lock.json" "$STAGE/global.json" <<'PY'
import json, sys

lock = json.load(open(sys.argv[1], encoding="utf-8"))
doc = {"sdk": {"version": lock["dotnet"]["sdk"],
               "rollForward": lock["dotnet"].get("sdkRollForward", "latestPatch"),
               "allowPrerelease": False}}
open(sys.argv[2], "w", encoding="utf-8", newline="\n").write(json.dumps(doc, indent=2) + "\n")
print(f"global.json: pins .NET SDK {lock['dotnet']['sdk']}")
PY

# The two project edits, both idempotent.
"$PY" - "$STAGE/shell/project.godot" "$STAGE/shell/export_presets.cfg" <<'PY'
import re, sys

project_path, preset_path = sys.argv[1], sys.argv[2]

text = open(project_path, encoding="utf-8").read()
setting = "textures/vram_compression/import_etc2_astc=true"
if setting not in text:
    if "[rendering]" in text:
        head, _, tail = text.partition("[rendering]")
        text = head + "[rendering]\n" + "\n" + setting + tail
    else:
        text += f"\n[rendering]\n\n{setting}\n"
    open(project_path, "w", encoding="utf-8", newline="\n").write(text)
print("project.godot: textures/vram_compression/import_etc2_astc=true (Godot refuses a phone export without it)")

# The app icon: Godot's iOS export derives every required size from it and refuses the export when it
# is empty (run 46893515258: "Export Icons: Invalid icon (icons/settings_58x58): ''").
text = open(project_path, encoding="utf-8").read()
if 'config/icon=' not in text:
    if "[application]" in text:
        head, _, tail = text.partition("[application]")
        text = head + "[application]\n\nconfig/icon=\"res://icon.png\"" + tail
    else:
        text += '\n[application]\n\nconfig/icon="res://icon.png"\n'
    open(project_path, "w", encoding="utf-8", newline="\n").write(text)
print("project.godot: config/icon=res://icon.png")

presets = open(preset_path, encoding="utf-8").read()
if "include_filter=" in presets and re.search(r'^include_filter="Assets/\*\.txt"$', presets, re.MULTILINE):
    print("export_presets.cfg: Assets/*.txt already included")
else:
    presets = re.sub(r'^include_filter="[^"]*"$', 'include_filter="Assets/*.txt,Assets/fonts/*.otf"', presets, count=1, flags=re.MULTILINE)
    open(preset_path, "w", encoding="utf-8", newline="\n").write(presets)
    print("export_presets.cfg: include_filter=Assets/*.txt,Assets/fonts/*.otf (lets an injected hanzi-3656.txt into the pck)")
PY

# A character list staged here (by the build machine, never by the repository) goes where the shell
# looks for it at run time: res://Assets/hanzi-3656.txt.
if [[ -n "${HANZI_LIST:-}" && -f "${HANZI_LIST}" ]]; then
  mkdir -p "$STAGE/shell/Assets"
  cp "${HANZI_LIST}" "$STAGE/shell/Assets/hanzi-3656.txt"
  echo "Assets/hanzi-3656.txt: $(wc -c <"$STAGE/shell/Assets/hanzi-3656.txt" | tr -d ' ') bytes from $HANZI_LIST"
else
  echo "Assets/hanzi-3656.txt: not staged (FontCoverage will say the list is missing; local_repack.py can add it)"
fi

echo "== staged =="
echo "project=$STAGE/shell"
grep -n 'run/main_scene\|project/assembly_name\|import_etc2_astc' "$STAGE/shell/project.godot"
grep -n '^name=\|^include_filter=\|bundle_identifier\|export_project_only' "$STAGE/shell/export_presets.cfg"
