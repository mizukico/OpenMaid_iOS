#!/usr/bin/env bash
# Exports a Godot project as an Xcode project, builds it for a real arm64 iPhone, and packages the
# unsigned .ipa the project ships: no certificate, no profile, no Apple credentials.
#
# Usage: build_ios.sh <debug|release> [team-id] [bundle-id] [output-dir] [spike|engine]
#
# Two projects can be exported:
#   spike   spike/godot - the Phase 1 probe shell (releases v0.1.x-spike)
#   engine  the engine's own Godot project (upstream/godot + overlay + patches), staged by
#           tools/ios/stage_engine.sh. A release here is OME.dylib, NativeAOT, carried in the app as
#           OME_aot.xcframework; the symbols are asserted before the IPA is packaged (ENGINE-INTEGRATION §4).
#
# No signing happens here, by decision: no certificate, no provisioning profile, no Apple account.
# The archive proves the chain (C# -> .NET publish -> Xcode -> arm64 Mach-O); the user signs the
# .ipa on the device with SideStore + LiveContainer.
#
# Requirements (the workflow installs them): the pinned .NET SDK on PATH, and GODOT_BIN plus
# GODOT_TEMPLATES_DIR from tools/ios/fetch_godot.sh.
set -euo pipefail

MODE="${1:-debug}"
TEAM_ID="${2:-ABCDE12XYZ}"
BUNDLE_ID="${3:-org.openmaid.spike}"
OUT_DIR="${4:-$PWD/artifacts}"
PROJECT_KIND="${5:-spike}"
ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"

case "$MODE" in
  debug)   GODOT_EXPORT_FLAG="--export-debug";   XCODE_CONFIGURATION="Debug" ;;
  release) GODOT_EXPORT_FLAG="--export-release"; XCODE_CONFIGURATION="Release" ;;
  *) echo "usage: build_ios.sh <debug|release> [team-id] [bundle-id] [output-dir] [spike|engine]" >&2; exit 2 ;;
esac

# The export path names the Xcode project and the .app, so keep every name free of spaces.
case "$PROJECT_KIND" in
  spike)
    PROJECT_DIR="$ROOT/spike/godot"
    PROJECT_FILE="Spike.csproj"
    APP_NAME="OpenMaidSpike"
    ARTIFACT_STEM="openmaid-ios-spike"
    ;;
  engine)
    OME_SKIP_PREPUBLISH=1
    ENGINE_STAGE="${ENGINE_STAGE:-$ROOT/.tmp/engine-stage}"
    bash "$ROOT/tools/ios/stage_engine.sh" "$ENGINE_STAGE"
    PROJECT_DIR="$ENGINE_STAGE/upstream/godot"
    PROJECT_FILE="OME.csproj"
    APP_NAME="OpenMaid"
    ARTIFACT_STEM="openmaid-ios-engine"
    ;;
  engine-ui)
    OME_SKIP_PREPUBLISH=1
    # The delivered shape (#W148 / #W161): one app that carries the four shell pages AND the engine.
    ENGINE_STAGE="${ENGINE_STAGE:-$ROOT/.tmp/engine-ui-stage}"
    # The shell prints the project's version and the build stamp; both must describe *this* package, so a
    # device screenshot can be attributed to a tag (#W229). OME_APP_VERSION / OME_BUILD_TAG win when the
    # workflow passes them; otherwise the exact tag at HEAD is used, then the short commit.
    OME_APP_VERSION="${OME_APP_VERSION:-$(git -C "$ROOT" describe --tags --exact-match 2>/dev/null || git -C "$ROOT" rev-parse --short HEAD)}"
    OME_BUILD_TAG="${OME_BUILD_TAG:-$(git -C "$ROOT" describe --tags --exact-match 2>/dev/null || echo "untagged")}"
    OME_BUILD_COMMIT="${OME_BUILD_COMMIT:-$(git -C "$ROOT" rev-parse HEAD)}"
    # The app's Info.plist has to carry the same version a user sees against the tag (#W244): every
    # package up to app-v0.3.8 reported the export template's 0.2.0, so "which build is installed" was
    # unanswerable from iOS Settings. app-v0.3.9 -> 0.3.9; a tag without a number falls back to the
    # stamp's version, then to the short commit.
    OME_SHORT_VERSION="${OME_SHORT_VERSION:-$(printf '%s' "$OME_APP_VERSION" | sed -n 's/.*-v\([0-9][0-9.]*\).*/\1/p')}"
    if [[ -z "$OME_SHORT_VERSION" ]]; then
      OME_SHORT_VERSION="$(printf '%s' "$OME_BUILD_COMMIT" | cut -c1-7)"
    fi
    # CFBundleVersion must move forward on every upload or iOS keeps the old one; the run number is
    # monotonic, and a timestamp keeps it monotonic for local builds too.
    OME_BUILD_NUMBER="${OME_BUILD_NUMBER:-${GITHUB_RUN_NUMBER:-$(date -u +%Y%m%d%H%M)}}"
    export OME_APP_VERSION OME_BUILD_TAG OME_BUILD_COMMIT OME_SHORT_VERSION OME_BUILD_NUMBER
    echo "app version: short=$OME_SHORT_VERSION build=$OME_BUILD_NUMBER (tag=$OME_BUILD_TAG)"
    OME_STAGE_WITH_SHELL=1 bash "$ROOT/tools/ios/stage_engine.sh" "$ENGINE_STAGE"
    PROJECT_DIR="$ENGINE_STAGE/upstream/godot"
    PROJECT_FILE="OME.csproj"
    APP_NAME="OpenMaid"
    ARTIFACT_STEM="openmaid-ios-app"
    # The single package must run the shell's own display settings; the engine project has no stretch,
    # and a device log proved what that costs (#W229: logical size == physical size). Fail here, before a
    # two-hour build, if the merge did not land.
    for expectation in \
      'window/size/viewport_width=1280' \
      'window/size/viewport_height=720' \
      'window/stretch/mode="canvas_items"' \
      'window/stretch/aspect="expand"' \
      'window/handheld/orientation=0'; do
      if ! grep -qx -- "$expectation" "$PROJECT_DIR/project.godot"; then
        echo "error: the single package's project.godot lacks '$expectation'; the shell's [display] block did not merge" >&2
        sed -n '/^\[display\]/,/^\[/p' "$PROJECT_DIR/project.godot" >&2 || true
        exit 1
      fi
    done
    if ! grep -qx -- "run/main_scene=\"res://IosBoot.tscn\"" "$PROJECT_DIR/project.godot"; then
      echo "error: the single package does not start on the shell (run/main_scene)" >&2
      exit 1
    fi
    if [[ ! -f "$PROJECT_DIR/build-stamp.txt" ]]; then
      echo "error: the single package has no build-stamp.txt" >&2
      exit 1
    fi
    echo "single package display settings: $(grep -c '^window/' "$PROJECT_DIR/project.godot") window/* lines, version=$(grep -o 'config/version="[^"]*"' "$PROJECT_DIR/project.godot" || echo none)"
    echo "build stamp: $(tr '\n' ' ' < "$PROJECT_DIR/build-stamp.txt")"
    ;;
  shell)
    # The engine-free shell (GAME-SHELL.md §5 stage 1): four pages - game library, font coverage, text
    # preview, settings - behind IosBoot.cs, with no engine in the package. It exists so a device build
    # can be checked before the engine is finished.
    SHELL_STAGE="${SHELL_STAGE:-$ROOT/.tmp/shell-stage}"
    bash "$ROOT/tools/ios/stage_shell.sh" "$SHELL_STAGE"
    PROJECT_DIR="$SHELL_STAGE/shell"
    PROJECT_FILE="IosShell.csproj"
    APP_NAME="OpenMaidShell"
    ARTIFACT_STEM="openmaid-ios-shell"
    ;;
  *)
    echo "error: unknown project '$PROJECT_KIND' (expected spike or engine)" >&2
    exit 2
    ;;
esac

: "${GODOT_BIN:?GODOT_BIN is not set (run tools/ios/fetch_godot.sh first)}"
if [[ ! -x "$GODOT_BIN" ]]; then
  echo "error: GODOT_BIN=$GODOT_BIN is not executable" >&2
  exit 1
fi

echo "== environment =="
"$GODOT_BIN" --version
# The SDK is only pinned where a global.json applies (spike/global.json, upstream/global.json for the
# engine), so measure it from the project folder: the runner image may also carry a newer SDK next
# to the pinned one.
PINNED_DOTNET="$(python3 - "$ROOT/tools/ios/versions.lock.json" <<'PY'
import json, sys
print(json.load(open(sys.argv[1]))["dotnet"]["sdk"])
PY
)"
RESOLVED_DOTNET="$(cd "$PROJECT_DIR" && dotnet --version)"
echo "pinned .NET SDK $PINNED_DOTNET, resolved in the project $RESOLVED_DOTNET"
if [[ "$RESOLVED_DOTNET" != "$PINNED_DOTNET" ]]; then
  echo "error: the project's global.json pins .NET SDK $PINNED_DOTNET but $RESOLVED_DOTNET is used." >&2
  exit 1
fi
xcodebuild -version
IOS_SDK="$(xcrun --sdk iphoneos --show-sdk-version)"
echo "iOS SDK $IOS_SDK at $(xcrun --sdk iphoneos --show-sdk-path)"

# The pinned Godot 4.7 templates are built against the iOS 26 SDK: libgodot.a references
# MTLTensorDomain and CADynamicRange*, which older SDKs do not define, so linking would fail
# minutes later with "Undefined symbols". Fail now, with the reason.
python3 - "$ROOT/tools/ios/versions.lock.json" "$IOS_SDK" <<'PY'
import json, sys
lock = json.load(open(sys.argv[1]))
need = lock["xcode"]["minimumIosSdk"]
have = sys.argv[2]
if int(have.split(".")[0]) < int(str(need).split(".")[0]):
    print(f"error: the pinned Godot {lock['godot']['tag']} iOS template needs iOS SDK {need} "
          f"or newer; this runner has {have}. Use {lock['xcode']['runner']}.")
    sys.exit(1)
print(f"iOS SDK {have} satisfies the template's minimum {need}")
PY
echo "mode=$MODE project_kind=$PROJECT_KIND team=$TEAM_ID bundle=$BUNDLE_ID"
echo "project=$PROJECT_DIR"
echo "out=$OUT_DIR"

mkdir -p "$OUT_DIR"
LOG_DIR="$OUT_DIR/logs"
mkdir -p "$LOG_DIR"

# --- 1. The export preset carries the identifiers; the repository keeps placeholders only. -------
PRESET="$PROJECT_DIR/export_presets.cfg"
cp "$PRESET" "$LOG_DIR/export_presets.orig.cfg"
restore_preset() { cp "$LOG_DIR/export_presets.orig.cfg" "$PRESET"; }
trap restore_preset EXIT
python3 - "$PRESET" "$TEAM_ID" "$BUNDLE_ID" "${EXPORT_PRESET_NAME:-iOS}" <<'PY'
import sys
path, team, bundle, exported = sys.argv[1], sys.argv[2], sys.argv[3], sys.argv[4]
text = open(path, encoding="utf-8").read()
text = text.replace('application/app_store_team_id="', f'application/app_store_team_id="{team}', 1) \
    if 'application/app_store_team_id=""' in text else text
# The identity, per preset, without touching anyone else's settings.
lines = text.splitlines(True)
out = []
current = None
preset_name = None
exported_index = None
for line in lines:
    m = __import__("re").match(r"\[preset\.(\d+)\]$", line.strip())
    if m:
        current = int(m.group(1))
        preset_name = None
    nm = __import__("re").match(r'name="(.*)"$', line.strip())
    if nm and current is not None and preset_name is None:
        preset_name = nm.group(1)
        if preset_name == exported:
            exported_index = current
    out.append(line)
# The filter belongs in the exported preset's options: a runtime-loaded font file is not an imported
# resource, so an "all_resources" export only packs it when include_filter names it (app-v0.3.2 shipped
# without a font because only another preset carried that line).
if exported_index is not None:
    marker = f"[preset.{exported_index}.options]"
    final = []
    inside = False
    inserted = False
    for line in out:
        if line.strip() == marker:
            inside = True
        elif line.startswith("[preset.") and line.strip() != marker:
            if inside and not inserted:
                final.append('include_filter="Assets/fonts/*.otf"\n')
                inserted = True
            inside = False
        if inside and line.startswith("application/app_store_team_id="):
            line = f'application/app_store_team_id="{team}"\n'
        elif inside and line.startswith("application/bundle_identifier="):
            line = f'application/bundle_identifier="{bundle}"\n'
        elif inside and line.startswith("include_filter="):
            line = 'include_filter="Assets/fonts/*.otf"\n'
            inserted = True
        final.append(line)
    if inside and not inserted:
        final.append('include_filter="Assets/fonts/*.otf"\n')
    out = final
open(path, "w", encoding="utf-8").writelines(out)
PY
grep -E 'app_store_team_id|bundle_identifier|include_filter' "$PRESET"

# --- 2. Build the C# assemblies the export will embed. Run it inside the project so the pinned
#        SDK in its global.json is the one that resolves. ------------------------------------------
#        The platform has to be the same one the export uses. Without -p:GodotTargetPlatform=ios this
#        step compiles the project as a desktop build, where platform/ios is not imported at all
#        (Ome.Platform.Ios.props hangs off GodotTargetPlatform) - and overlay/godot/Ios/Diagnostics
#        then fails on Ome.Platform / IDiagnosticsActions / DiagnosticsActionResult, which is exactly
#        how run 46923474419 died while the same tree compiled cleanly with the flag.
echo "== dotnet build ($XCODE_CONFIGURATION, GodotTargetPlatform=ios) =="
( cd "$PROJECT_DIR" && dotnet build "$PROJECT_FILE" -c "$XCODE_CONFIGURATION" -p:GodotTargetPlatform=ios -v minimal ) \
  2>&1 | tee "$LOG_DIR/dotnet-build.log"

# --- 2b. The engine's NativeAOT publish, run here as its own step so a publish failure is visible in
#         this log instead of only in Godot's MSBuild panel ("Failed to build project. Check MSBuild
#         panel for details." is all the exporter prints, run 46872561426). Steps 1-2 of
#         ENGINE-INTEGRATION §4.1.
#
#         No -p:PublishAot on purpose: Godot.NET.Sdk 4.7 sets it for an iOS target by itself
#         (Sdk/iOS.props: <PublishAot>true</PublishAot>). Passing it as a *global* property makes the SDK
#         refuse the publish with
#           NETSDK1203: Ahead-of-time compilation is not supported for the target runtime identifier 'ios-arm64'
#         (run 46873741278) even though the ILC host tool and the ios-arm64 NativeAOT runtime pack both
#         exist. Left to the SDK's own project property, ILC runs and emits OME.dylib. --------------
ENGINE_PUBLISH_DIR=""
# The exporter publishes the project itself. A second, pre-export publish with a different output dir and
# different global properties leaves ILC intermediate state behind, and the exporter's own publish then
# fails with "Failed to build project" (run 46969507576: two publishes, the second one failed). Engine
# builds therefore skip 2b and let Godot do the one publish that ships; its log lands in
# .godot/mono/** and is uploaded by the workflow.
if [[ "$PROJECT_KIND" == "engine" || "$PROJECT_KIND" == "engine-ui" ]] && [[ "${OME_SKIP_PREPUBLISH:-0}" != "1" ]]; then
  echo "== dotnet publish (NativeAOT through Godot.NET.Sdk, ios-arm64) =="
  # Arguments deliberately identical to the exporter's own publish (ExportPlugin.cs -> BuildManager:
  # -c ExportRelease -r ios-arm64 --self-contained true -p:GodotTargetPlatform=ios, no -o, no extra
  # globals): this run is the fail-fast copy of the step Godot repeats during export, so it must not
  # leave intermediate state compiled under different properties than the one that follows it
  # (run 46927817734: this publish succeeded, Godot's identical-in-spirit one then failed).
  # The AOT analyzer stays off through the project property that tools/ios/stage_engine.sh adds.
  ( cd "$PROJECT_DIR" && dotnet publish "$PROJECT_FILE" -c ExportRelease -r ios-arm64 --self-contained true \
      -p:GodotTargetPlatform=ios ) 2>&1 | tee "$LOG_DIR/dotnet-publish.log"
  # NativeAOT's publish output lands under .godot/mono/temp/bin/<config>/ios-arm64/publish/ (run
  # 46950090620 printed "OME -> …/publish/"). Search the whole project tree, accept the library by
  # any name it is emitted under, and print what was actually there when nothing matches.
  ENGINE_DYLIB_FOUND="$(cd "$PROJECT_DIR" && find . -type f \( -name 'OME.dylib' -o -name 'OME' \) -print -quit 2>/dev/null || true)"
  if [[ -z "$ENGINE_DYLIB_FOUND" ]]; then
    echo "== publish output, for the record ==" >&2
    ( cd "$PROJECT_DIR" && find . -type f -name 'OME*' -newermt '-10 minutes' -print 2>/dev/null | head -n 30 ) >&2 || true
    ( cd "$PROJECT_DIR" && find .godot/mono/temp -maxdepth 5 -type d -name publish -print 2>/dev/null ) >&2 || true
  fi
  if [[ -z "$ENGINE_DYLIB_FOUND" ]]; then
    echo "error: the NativeAOT publish left no OME library in the project tree (see the listing above)" >&2
    exit 1
  fi
  ENGINE_PUBLISH_DIR="$(dirname "$ENGINE_DYLIB_FOUND")"
  echo "published: $ENGINE_PUBLISH_DIR/OME.dylib ($(wc -c <"$ENGINE_PUBLISH_DIR/OME.dylib" | tr -d ' ') bytes)"
  file "$ENGINE_PUBLISH_DIR/OME.dylib"
fi

# --- 2c. The shell's headless smoke, before anything is exported: a device must not be the first place
#         the shell runs. It drives Godot --headless on IosBoot.tscn (IosBoot._Ready for real), has each
#         of the four pages instantiate and print its self-check line, and fails on any exception or
#         ERROR line. Its result is recorded in build-info.verification[] like the other gates. -------
SMOKE_SUMMARY=""
SMOKE_EXIT=""
SMOKE_COMMAND=""
if [[ "$PROJECT_KIND" == "shell" || "$PROJECT_KIND" == "engine-ui" ]]; then
  echo "== headless shell smoke =="
  SMOKE_COMMAND="python3 tools/shell/smoke-shell.py --godot ${GODOT_BIN}"
  set +e
  ( cd "$ROOT" && python3 tools/shell/smoke-shell.py --godot "$GODOT_BIN" ) 2>&1 | tee "$LOG_DIR/shell-smoke.log"
  SMOKE_EXIT="${PIPESTATUS[0]}"
  set -e
  SMOKE_SUMMARY="$(grep -E '^smoke: (PASS|FAIL)' "$LOG_DIR/shell-smoke.log" | tail -n 1 || true)"
  echo "smoke summary: ${SMOKE_SUMMARY:-none} (exit $SMOKE_EXIT)"
  # Known, listed exemptions (#W185, the user's decision): a failing check may be waived only if it is
  # in this list, by exact name, and every waived item is written into build-info and the release notes.
  # Anything else still stops the build.
  # Zero-waiver policy (#W195): the allowlist is empty, so a failing smoke stops the build. The
  # mechanism stays (a later build may carry listed exemptions), but this build carries none.
  SMOKE_KNOWN_WAIVERS=""
  if [[ "$SMOKE_EXIT" != "0" || "$SMOKE_SUMMARY" != smoke:\ PASS* ]]; then
    FAILED_CHECKS="$(grep -E '^FAIL  ' "$LOG_DIR/shell-smoke.log" | sed 's/^FAIL  //' | sed 's/  \[.*$//' | sort -u || true)"
    UNKNOWN_FAILURES=""
    WAIVED_FAILURES=""
    while IFS= read -r failed_check; do
      [[ -n "$failed_check" ]] || continue
      if printf '%s' "$SMOKE_KNOWN_WAIVERS" | tr '|' '\n' | grep -Fxq "$failed_check"; then
        WAIVED_FAILURES="${WAIVED_FAILURES}${failed_check};"
      else
        UNKNOWN_FAILURES="${UNKNOWN_FAILURES}${failed_check};"
      fi
    done <<< "$FAILED_CHECKS"
    if [[ -n "$UNKNOWN_FAILURES" ]]; then
      echo "error: the headless shell smoke failed on checks that are not known exemptions: $UNKNOWN_FAILURES" >&2
      tail -n 40 "$LOG_DIR/shell-smoke.log" >&2 || true
      exit 1
    fi
    SMOKE_WAIVED_KNOWN="$WAIVED_FAILURES"
    SMOKE_SUMMARY="${SMOKE_SUMMARY} waived_known=$(printf '%s' "$WAIVED_FAILURES" | tr ';' '\n' | grep -c . )"
    echo "smoke: proceeding with listed known exemptions -> $SMOKE_WAIVED_KNOWN"
  fi
  export SMOKE_SUMMARY SMOKE_WAIVED_KNOWN
fi

# --- 3. Export the Xcode project. With application/export_project_only the exporter writes the
#        project into the *parent* directory of the export path (dest_dir = p_path.get_base_dir())
#        and names the .xcodeproj after the file's base name, so only the base name matters. ------
XCODE_DIR="$OUT_DIR/xcode-$MODE"
rm -rf "$XCODE_DIR"
mkdir -p "$XCODE_DIR"
EXPORT_PATH="$XCODE_DIR/$APP_NAME.ipa"
echo "== godot export =="
# Import first. A file that the project has never imported is not part of an "all_resources" export,
# and the bundled CJK font is copied in by the stage step - without this pass the export produced a pack
# with the scenes but without Assets/fonts/*.otf, i.e. a single package whose Chinese could not render.
# Harmless when everything is already imported (fast no-op) and it keeps the pack honest.
( cd "$PROJECT_DIR" && "$GODOT_BIN" --headless --path . --import ) \
  2>&1 | tee "$LOG_DIR/godot-import.log" | tail -n 5
# Run from the project folder: the exporter shells out to `dotnet publish`, which must see the
# same pinned SDK as the build above.
( cd "$PROJECT_DIR" && "$GODOT_BIN" --headless --path . "$GODOT_EXPORT_FLAG" "iOS" "$EXPORT_PATH" ) \
  2>&1 | tee "$LOG_DIR/godot-export.log"
if grep -q 'Error opening file\|Failed to build project' "$LOG_DIR/godot-export.log" 2>/dev/null; then
  # #W190: Godot swallows the exporter's publish error behind one line. Reproduce that publish here,
  # with its exit code and stderr, so the failure is answerable from this log alone.
  echo "== export reported a .NET publish failure; reproducing it with the exporter's own arguments =="
  EXPORT_PUBLISH_LOG="$LOG_DIR/godot-like-publish.log"
  set +e
  ( cd "$PROJECT_DIR" && mkdir -p .godot/mono/godot-publish-dotnet/ios-arm64 \
      && dotnet publish OME.sln -c ExportRelease -r ios-arm64 --self-contained true \
           -p:GodotTargetPlatform=ios -o .godot/mono/godot-publish-dotnet/ios-arm64 ) \
    >"$EXPORT_PUBLISH_LOG" 2>&1
  REPRODUCED_PUBLISH_EXIT=$?
  set -e
  echo "reproduced publish exit code: $REPRODUCED_PUBLISH_EXIT" | tee -a "$EXPORT_PUBLISH_LOG"
  echo "--- reproduced publish tail (40) ---"
  tail -n 40 "$EXPORT_PUBLISH_LOG" || true
  GODOT_EXPORT_PUBLISH_FAILED=1
  export GODOT_EXPORT_PUBLISH_FAILED
fi

PROJECT_PATH="$(find "$XCODE_DIR" -maxdepth 2 -name '*.xcodeproj' -print -quit)"
if [[ -z "$PROJECT_PATH" ]]; then
  echo "error: Godot wrote no .xcodeproj into $XCODE_DIR" >&2
  find "$XCODE_DIR" -maxdepth 2 -print >&2
  exit 1
fi
echo "project=$PROJECT_PATH"

# --- 3a2. The engine's NativeAOT framework, injected here when the exporter's own publish failed but the
#          identical publish run by this script succeeded (#W203/A). Godot reports "Failed to build project"
#          for the engine, yet `dotnet publish` with the same arguments exits 0 and emits OME.dylib
#          (runs 47024221525, 47036946720). The product is fine; only the exporter's invocation is not, so
#          the framework it would have built is built and registered here instead. ------------------
if [[ ( "$PROJECT_KIND" == "engine" || "$PROJECT_KIND" == "engine-ui" ) && "${GODOT_EXPORT_PUBLISH_FAILED:-0}" == "1" ]]; then
  PUBLISH_DIR="$PROJECT_DIR/.godot/mono/godot-publish-dotnet/ios-arm64"
  if [[ ! -f "$PUBLISH_DIR/OME.dylib" ]]; then
    echo "error: the exporter's publish failed and the reproduced publish produced no OME.dylib in $PUBLISH_DIR" >&2
    ls -l "$PUBLISH_DIR" >&2 2>/dev/null || true
    exit 1
  fi
  echo "== building OME_aot.xcframework from the reproduced publish =="
  python3 "$ROOT/tools/ios/inject_aot_framework.py" "$XCODE_DIR/$(basename "$PROJECT_PATH")" "$PUBLISH_DIR" "$APP_NAME" \
    || { echo "error: the AOT framework could not be injected into the exported project" >&2; exit 1; }
fi

# --- 3a. The bundle's identity, asserted on the exported project before anything is built (audit
#         #W154): an app directory named "App" or an empty CFBundleIdentifier is what SideStore
#         reports as "Failed to get bundle ID ... Payload/App.app". Godot falls back silently when the
#         preset's application/name or bundle_identifier is empty, so a missing preset line must fail
#         here, not on the user's phone. ------------------------------------------------------
APP_INFO_PLIST_EXPORTED="$(find "$XCODE_DIR" -maxdepth 2 -name '*-Info.plist' -print -quit)"
if [[ -z "$APP_INFO_PLIST_EXPORTED" ]]; then
  echo "error: the export carries no *-Info.plist; refusing to continue" >&2
  exit 1
fi
BUNDLE_ID_EXPORTED="$(/usr/libexec/PlistBuddy -c 'Print :CFBundleIdentifier' "$APP_INFO_PLIST_EXPORTED" 2>/dev/null || true)"
BUNDLE_EXE_EXPORTED="$(/usr/libexec/PlistBuddy -c 'Print :CFBundleExecutable' "$APP_INFO_PLIST_EXPORTED" 2>/dev/null || true)"
BUNDLE_NAME_EXPORTED="$(/usr/libexec/PlistBuddy -c 'Print :CFBundleName' "$APP_INFO_PLIST_EXPORTED" 2>/dev/null || true)"
echo "exported bundle: identifier='$BUNDLE_ID_EXPORTED' executable='$BUNDLE_EXE_EXPORTED' name='$BUNDLE_NAME_EXPORTED'"
# The exported project's Info.plist is a *template*: Godot writes $(PRODUCT_BUNDLE_IDENTIFIER) and
# friends, and Xcode resolves them when it builds the .app. So the export-time assertion is that the
# keys exist and are non-empty (and that any literal value already matches); the literal-value
# assertions are made on the built .app below, where the variables have been resolved.
if [[ -z "$BUNDLE_ID_EXPORTED" ]]; then
  echo "error: the exported Info.plist has no CFBundleIdentifier" >&2
  exit 1
fi
if [[ -z "$BUNDLE_EXE_EXPORTED" ]]; then
  echo "error: the exported Info.plist has no CFBundleExecutable" >&2
  exit 1
fi
if [[ "$BUNDLE_ID_EXPORTED" != *'$('* && "$BUNDLE_ID_EXPORTED" != "$BUNDLE_ID" ]]; then
  echo "error: CFBundleIdentifier is '$BUNDLE_ID_EXPORTED', expected '$BUNDLE_ID'" >&2
  exit 1
fi
if [[ "$APP_NAME" == "App" ]]; then
  echo "error: the app name resolved to 'App' (preset application/name empty); SideStore cannot install that" >&2
  exit 1
fi
if [[ "$BUNDLE_EXE_EXPORTED" != *'$('* && "$BUNDLE_EXE_EXPORTED" != "$APP_NAME" ]]; then
  echo "error: CFBundleExecutable is '$BUNDLE_EXE_EXPORTED', expected '$APP_NAME'" >&2
  exit 1
fi
if grep -rn '__APP_NAME__' "$XCODE_DIR" >/dev/null 2>&1; then
  echo "error: the export still contains the __APP_NAME__ placeholder" >&2
  grep -rn '__APP_NAME__' "$XCODE_DIR" | head -n 5 >&2
  exit 1
fi
APP_BUNDLE_EXPORTED="$(basename "$(find "$XCODE_DIR" -maxdepth 3 -name '*.app' -print -quit 2>/dev/null || echo "$APP_NAME.app")")"
if [[ "$APP_BUNDLE_EXPORTED" == "App.app" ]]; then
  echo "error: the exported app bundle is named 'App.app' (preset application/name empty)" >&2
  exit 1
fi
echo "bundle identity at export: $APP_BUNDLE_EXPORTED (identifier=$BUNDLE_ID_EXPORTED, resolved asserts on the built .app)"

XCODE_ZIP="$OUT_DIR/${ARTIFACT_STEM}-${MODE}-xcodeproj.zip"
rm -f "$XCODE_ZIP"
( cd "$XCODE_DIR" && zip -qry "$XCODE_ZIP" . )
ls -l "$XCODE_ZIP"

# --- 4. Leave no team identity in the delivered project and expose the sandbox to the
#        Files app so the spike report can be pulled off the device. ------------------------------
PBXPROJ="$PROJECT_PATH/project.pbxproj"
DEPLOY_TARGETS="$(grep -o 'IPHONEOS_DEPLOYMENT_TARGET = [0-9.]*' "$PBXPROJ" 2>/dev/null | awk '{print $3}' | tr -d ';' | sort -u | paste -sd, - || true)"
# Managed code must ship as AOT (a *_aot.xcframework linked statically), never as a
# Mono interpreter. Both facts are recorded and asserted, so a Godot default change cannot slip by.
AOT_FRAMEWORKS="$(
  {
    ( cd "$XCODE_DIR" && find . -maxdepth 4 -type d -name '*_aot.xcframework' ) || true
    ( cd "$PROJECT_DIR" && find . -maxdepth 6 -type d -name '*_aot.xcframework' ) || true
  } | sed 's|^\./||' | sort -u | paste -sd, -
)"
INTERPRETER_HITS="$(grep -c -E 'UseInterpreter|UseMonoRuntimeInterpreter|MONO_INTERPRETER|mono_interpreter' "$PBXPROJ" 2>/dev/null || true)"
LOCK_TARGET_MAJOR="$(python3 - "$ROOT/tools/ios/versions.lock.json" <<'PY'
import json, sys
print(str(json.load(open(sys.argv[1]))["target"]["iosDeploymentTarget"]).split(".")[0])
PY
)"
echo "deployment targets: ${DEPLOY_TARGETS:-none}"
echo "aot frameworks: ${AOT_FRAMEWORKS:-none}"
echo "interpreter settings in project: ${INTERPRETER_HITS:-0}"
if [[ -z "$AOT_FRAMEWORKS" ]]; then
  echo "error: no *_aot.xcframework in the export; this build requires NativeAOT static linking." >&2
  exit 1
fi
if [[ "${INTERPRETER_HITS:-0}" != "0" ]]; then
  echo "error: the exported project asks for a Mono interpreter; this build forbids that." >&2
  grep -n -E 'UseInterpreter|UseMonoRuntimeInterpreter|MONO_INTERPRETER|mono_interpreter' "$PBXPROJ" >&2 || true
  exit 1
fi
if [[ -n "$DEPLOY_TARGETS" ]] && ! printf '%s' "$DEPLOY_TARGETS" | tr ',' '\n' | awk -v m="$LOCK_TARGET_MAJOR" '{ if (int($1) < m) { print "too low: " $1; bad=1 } } END { exit bad ? 1 : 0 }'; then
  echo "error: exported deployment target(s) '$DEPLOY_TARGETS' are below the locked iOS $LOCK_TARGET_MAJOR." >&2
  exit 1
fi

# --- 3b. The engine shell's managed code: OME.dylib, NativeAOT, arm64, exporting Godot's entry
#         point. This is the cheapest place to fail - before xcodebuild - and the nm output is kept
#         as evidence (ENGINE-INTEGRATION §1 facts 5-6, §4.1). ------------------------------------
SYMBOLS_DIR="$OUT_DIR/symbols"
ENGINE_DYLIB=""
ENGINE_SYMBOL=""
EMBEDDED_OME=""
EMBEDDED_SYMBOL=""
if [[ "$PROJECT_KIND" == "engine" || "$PROJECT_KIND" == "engine-ui" ]]; then
  mkdir -p "$SYMBOLS_DIR"
  # The exporter publishes the project itself and turns the AOT library into <Assembly>_aot.xcframework
  # (ExportPlugin.cs:295-456). The xcframework holds a device slice and a simulator slice
  # (.../ios-arm64/ and .../ios-arm64_x86_64-simulator/, measured in run 46877663578), so the device
  # slice is the one to prove: a simulator slice would say nothing about what the phone runs.
  for candidate in \
    "$(find "$XCODE_DIR" -path '*_aot.xcframework/ios-arm64/*' -type f \( -name 'OME' -o -name 'OME.dylib' \) -print -quit 2>/dev/null || true)" \
    "$(find "$XCODE_DIR" -path '*_aot.xcframework*' ! -path '*simulator*' -type f \( -name 'OME' -o -name 'OME.dylib' \) -print -quit 2>/dev/null || true)" \
    "$(find "$PROJECT_DIR" -path '*.godot*' ! -path '*simulator*' -type f -name 'OME.dylib' -print -quit 2>/dev/null || true)" \
    "$ENGINE_PUBLISH_DIR/OME.dylib" \
    "$(find "$PROJECT_DIR" ! -path '*simulator*' -type f -name 'OME.dylib' -print -quit 2>/dev/null || true)"; do
    if [[ -n "$candidate" ]]; then
      ENGINE_DYLIB="$candidate"
      break
    fi
  done
  if [[ -z "$ENGINE_DYLIB" ]]; then
    echo "error: the export carries neither an *_aot.xcframework OME nor OME.dylib: the publish was not NativeAOT." >&2
    find "$XCODE_DIR" -maxdepth 6 \( -name '*.dylib' -o -name '*.a' -o -name 'OME*.framework' \) -print >&2 || true
    exit 1
  fi
  echo "engine library: $ENGINE_DYLIB"
  file "$ENGINE_DYLIB"
  ENGINE_ARCHS="$(lipo -archs "$ENGINE_DYLIB" 2>/dev/null || true)"
  echo "engine archs: ${ENGINE_ARCHS:-unknown}"
  if [[ "$ENGINE_ARCHS" != "arm64" ]]; then
    echo "error: $ENGINE_DYLIB is '${ENGINE_ARCHS:-unknown}', expected arm64 (a device build)." >&2
    find "$XCODE_DIR" -path '*_aot.xcframework*' -type f \( -name 'OME' -o -name 'OME.dylib' \) -print >&2 || true
    exit 1
  fi
  if ! nm -gU "$ENGINE_DYLIB" > "$SYMBOLS_DIR/nm-engine-library.txt" 2>&1; then
    nm -g "$ENGINE_DYLIB" > "$SYMBOLS_DIR/nm-engine-library.txt" 2>&1
  fi
  ENGINE_SYMBOL="$(grep -E '[[:space:]]_?godotsharp_game_main_init$' "$SYMBOLS_DIR/nm-engine-library.txt" | head -n 3 || true)"
  if [[ -z "$ENGINE_SYMBOL" ]]; then
    echo "error: the engine library does not export godotsharp_game_main_init, so Godot cannot start the engine." >&2
    head -n 40 "$SYMBOLS_DIR/nm-engine-library.txt" >&2
    exit 1
  fi
  echo "engine symbol: $ENGINE_SYMBOL"
  # The engine itself, not an empty shim: the library has to be the size of a compiled engine.
  ENGINE_BYTES="$(wc -c <"$ENGINE_DYLIB" | tr -d ' ')"
  echo "engine library bytes: $ENGINE_BYTES"
  if [[ "${ENGINE_BYTES:-0}" -lt 8000000 ]]; then
    echo "error: $ENGINE_DYLIB is only $ENGINE_BYTES bytes; that is not the compiled engine." >&2
    exit 1
  fi
fi
if [[ -f "$PBXPROJ" ]]; then
  cp "$PBXPROJ" "$LOG_DIR/project.pbxproj.orig"
  grep -c 'DEVELOPMENT_TEAM' "$PBXPROJ" || true
  sed -i '' '/DEVELOPMENT_TEAM/d' "$PBXPROJ"
  if grep -q 'DEVELOPMENT_TEAM' "$PBXPROJ"; then
    echo "error: DEVELOPMENT_TEAM survived in $PBXPROJ" >&2
    exit 1
  fi
  echo "stripped DEVELOPMENT_TEAM from the exported Xcode project"
fi

# --- 4b. The folder-picker bridge (#W167): compiled into the app target of the exported project, then
#         asserted on the built binary. Without it the shell's [Import] button falls back to a path text
#         field, and a device build never gets a folder picker. Injected rather than shipped as a Godot
#         iOS plugin because a plugin needs a prebuilt .a for device and simulator against Godot's
#         headers; one .mm in the target's Sources phase is the smaller, checkable change, and this
#         script re-runs on every export (the same file is rewritten for DEVELOPMENT_TEAM anyway). ----
BRIDGE_SRC="$ROOT/platform/ios/native/DocumentPicker"
if [[ -d "$BRIDGE_SRC" ]]; then
  python3 "$ROOT/tools/ios/inject_document_picker.py" "$BRIDGE_SRC" "$XCODE_DIR/$(basename "$PROJECT_PATH")" "${GODOT_TEMPLATES_DIR:-}" "$APP_NAME" \
    || { echo "error: the folder-picker bridge could not be added to the exported project" >&2; exit 1; }
else
  echo "error: $BRIDGE_SRC is missing; the import panel would fall back to a path field" >&2
  exit 1
fi

INFO_PLIST="$(find "$XCODE_DIR" -maxdepth 2 -name '*-Info.plist' -print -quit)"
if [[ -n "$INFO_PLIST" ]]; then
  /usr/libexec/PlistBuddy -c "Add :UIFileSharingEnabled bool true" "$INFO_PLIST" 2>/dev/null \
    || /usr/libexec/PlistBuddy -c "Set :UIFileSharingEnabled true" "$INFO_PLIST"
  /usr/libexec/PlistBuddy -c "Add :LSSupportsOpeningDocumentsInPlace bool true" "$INFO_PLIST" 2>/dev/null \
    || /usr/libexec/PlistBuddy -c "Set :LSSupportsOpeningDocumentsInPlace true" "$INFO_PLIST"
  # Landscape only and full screen (front end #W186): the game canvas is 4:3 landscape, so a portrait
  # orientation or a slide-over layout puts the shell's bottom bar off screen.
  /usr/libexec/PlistBuddy -c "Delete :UISupportedInterfaceOrientations" "$INFO_PLIST" 2>/dev/null || true
  /usr/libexec/PlistBuddy -c "Add :UISupportedInterfaceOrientations array" "$INFO_PLIST"
  /usr/libexec/PlistBuddy -c "Add :UISupportedInterfaceOrientations:0 string UIInterfaceOrientationLandscapeLeft" "$INFO_PLIST"
  /usr/libexec/PlistBuddy -c "Add :UISupportedInterfaceOrientations:1 string UIInterfaceOrientationLandscapeRight" "$INFO_PLIST"
  /usr/libexec/PlistBuddy -c "Delete :UISupportedInterfaceOrientations~ipad" "$INFO_PLIST" 2>/dev/null || true
  /usr/libexec/PlistBuddy -c "Add :UISupportedInterfaceOrientations~ipad array" "$INFO_PLIST"
  /usr/libexec/PlistBuddy -c "Add :UISupportedInterfaceOrientations~ipad:0 string UIInterfaceOrientationLandscapeLeft" "$INFO_PLIST"
  /usr/libexec/PlistBuddy -c "Add :UISupportedInterfaceOrientations~ipad:1 string UIInterfaceOrientationLandscapeRight" "$INFO_PLIST"
  /usr/libexec/PlistBuddy -c "Add :UIRequiresFullScreen bool true" "$INFO_PLIST" 2>/dev/null \
    || /usr/libexec/PlistBuddy -c "Set :UIRequiresFullScreen true" "$INFO_PLIST"
  echo "patched $(basename "$INFO_PLIST"): Files app + landscape-only + full screen"
fi

# --- 5. Build the archive. The scheme name comes from the project, not from a guess. -------------
LIST_JSON="$LOG_DIR/xcodebuild-list.json"
xcodebuild -project "$PROJECT_PATH" -list -json > "$LIST_JSON"
SCHEME="$(python3 - "$LIST_JSON" <<'PY'
import json, sys
data = json.load(open(sys.argv[1]))["project"]
schemes = data.get("schemes") or []
if not schemes:
    raise SystemExit("no scheme in the exported Xcode project")
print(schemes[0])
PY
)"
echo "scheme=$SCHEME configuration=$XCODE_CONFIGURATION"

ARCHIVE_PATH="$OUT_DIR/$APP_NAME-${MODE}.xcarchive"
rm -rf "$ARCHIVE_PATH"
# Clean first: the folder-picker bridge is added to the project after the last build in this workspace, and
# an incremental archive that reuses DerivedData simply does not compile a file it never saw (#W184:
# injection ran, the archive took 40 s, and the bridge was absent from the product).
echo "== xcodebuild clean =="
xcodebuild clean -project "$PROJECT_PATH" -scheme "$SCHEME" -configuration "$XCODE_CONFIGURATION" \
  2>&1 | tee "$LOG_DIR/xcodebuild-clean.log" | tail -n 5
echo "== xcodebuild archive (unsigned, arm64) =="
ARCHIVE_STARTED_UTC="$(date -u +%Y-%m-%dT%H:%M:%SZ)"
echo "archive started: $ARCHIVE_STARTED_UTC"
# Engine linking is done with build settings on the command line, not through the project file (#W221).
# A build file in a Frameworks phase only becomes `-framework X` when Xcode can resolve the reference,
# and the failure is silent - run 47072384258 archived with no `-framework OME` at all while the phase
# looked right. xcodebuild takes these three settings directly, so no project parsing is involved.
ENGINE_LINK_SETTINGS=()
if [[ ( "$PROJECT_KIND" == "engine" || "$PROJECT_KIND" == "engine-ui" ) && -d "$XCODE_DIR/OME.framework" ]]; then
  ENGINE_FRAMEWORK_DIR="$(cd "$XCODE_DIR" && pwd)"
  ENGINE_LINK_SETTINGS=(
    "FRAMEWORK_SEARCH_PATHS=\$(inherited) $ENGINE_FRAMEWORK_DIR"
    "OTHER_LDFLAGS=\$(inherited) -framework OME -Wl,-u,_godotsharp_game_main_init"
    "LD_RUNPATH_SEARCH_PATHS=\$(inherited) @executable_path/Frameworks"
  )
  echo "engine link settings:"
  printf '  %s\n' "${ENGINE_LINK_SETTINGS[@]}"
  if [[ ! -f "$ENGINE_FRAMEWORK_DIR/OME.framework/OME" ]]; then
    echo "error: $ENGINE_FRAMEWORK_DIR/OME.framework/OME is missing before the archive" >&2
    exit 1
  fi
fi
set -o pipefail
xcodebuild archive \
  -project "$PROJECT_PATH" \
  -scheme "$SCHEME" \
  -configuration "$XCODE_CONFIGURATION" \
  -destination 'generic/platform=iOS' \
  -archivePath "$ARCHIVE_PATH" \
  -derivedDataPath "$OUT_DIR/DerivedData-$MODE" \
  ${ENGINE_LINK_SETTINGS[@]+"${ENGINE_LINK_SETTINGS[@]}"} \
  ARCHS=arm64 ONLY_ACTIVE_ARCH=NO \
  CODE_SIGNING_ALLOWED=NO CODE_SIGNING_REQUIRED=NO CODE_SIGN_IDENTITY="" \
  PROVISIONING_PROFILE_SPECIFIER="" EXPANDED_CODE_SIGN_IDENTITY="" \
  2>&1 | tee "$LOG_DIR/xcodebuild-archive.log" | tail -n 40
echo "archive finished: $(date -u +%Y-%m-%dT%H:%M:%SZ) (started $ARCHIVE_STARTED_UTC)"

if [[ ! -d "$ARCHIVE_PATH" ]]; then
  echo "error: no archive at $ARCHIVE_PATH" >&2
  exit 1
fi

APP_PATH="$(find "$ARCHIVE_PATH/Products/Applications" -maxdepth 1 -name '*.app' -print -quit)"
if [[ -z "$APP_PATH" ]]; then
  echo "error: no .app inside $ARCHIVE_PATH" >&2
  exit 1
fi
APP_BIN="$APP_PATH/$(basename "$APP_PATH" .app)"
echo "app=$APP_PATH"
ARCHS="$(lipo -archs "$APP_BIN" 2>/dev/null || true)"
echo "archs=$ARCHS"
file "$APP_BIN" || true
# The whole gate is an arm64 phone build: a simulator or x86_64 slice would prove nothing.
if [[ "$ARCHS" != "arm64" ]]; then
  echo "error: $APP_BIN is '$ARCHS', expected 'arm64'" >&2
  exit 1
fi

# --- 5b. The Files app must reach Documents/OpenMaidLogs; assert it on the built .app, not the template. ----
# Without both keys iOS hides the app's Documents entirely, and the support flow's "drag OpenMaidLogs out of the
# Files app" instruction becomes false (a LiveContainer install has no working in-app export button to fall back on).
APP_INFO_PLIST="$APP_PATH/Info.plist"
# The literal values are asserted here, on the built product, where Xcode has resolved the variables
# the exported template carried (#W154).
APP_ID_BUILT="$(/usr/libexec/PlistBuddy -c 'Print :CFBundleIdentifier' "$APP_INFO_PLIST" 2>/dev/null || true)"
APP_EXE_BUILT="$(/usr/libexec/PlistBuddy -c 'Print :CFBundleExecutable' "$APP_INFO_PLIST" 2>/dev/null || true)"
echo "built bundle: identifier='$APP_ID_BUILT' executable='$APP_EXE_BUILT'"
if [[ "$APP_ID_BUILT" != "$BUNDLE_ID" ]]; then
  echo "error: the built app's CFBundleIdentifier is '$APP_ID_BUILT', expected '$BUNDLE_ID' (SideStore reads this)" >&2
  exit 1
fi
if [[ "$APP_EXE_BUILT" != "$(basename "$APP_PATH" .app)" ]]; then
  echo "error: the built app's CFBundleExecutable is '$APP_EXE_BUILT', expected '$(basename "$APP_PATH" .app)'" >&2
  exit 1
fi
# The version a user reads in iOS Settings must be this package's (#W244): the export template's 0.2.0
# was baked into every package up to app-v0.3.8, so an install could not be attributed to a tag.
APP_SHORT_VERSION="$(/usr/libexec/PlistBuddy -c 'Print :CFBundleShortVersionString' "$APP_INFO_PLIST" 2>/dev/null || true)"
APP_BUILD_NUMBER="$(/usr/libexec/PlistBuddy -c 'Print :CFBundleVersion' "$APP_INFO_PLIST" 2>/dev/null || true)"
echo "built bundle version: short='$APP_SHORT_VERSION' build='$APP_BUILD_NUMBER' (expected short='${OME_SHORT_VERSION:-unset}')"
if [[ -n "${OME_SHORT_VERSION:-}" ]]; then
  if [[ "$APP_SHORT_VERSION" != "$OME_SHORT_VERSION" ]]; then
    echo "error: CFBundleShortVersionString is '$APP_SHORT_VERSION', expected '$OME_SHORT_VERSION' from the tag; iOS Settings would show the wrong version." >&2
    exit 1
  fi
  if [[ "$APP_SHORT_VERSION" == "0.2.0" ]]; then
    echo "error: CFBundleShortVersionString is the export template's default 0.2.0; the version injection did not run." >&2
    exit 1
  fi
fi
if [[ -z "$APP_BUILD_NUMBER" ]]; then
  echo "error: the built app has no CFBundleVersion; iOS refuses to update without a monotonic build number." >&2
  exit 1
fi
for key in UIFileSharingEnabled LSSupportsOpeningDocumentsInPlace; do
  value="$(/usr/libexec/PlistBuddy -c "Print :$key" "$APP_INFO_PLIST" 2>/dev/null || true)"
  echo "info.plist $key=$value"
  if [[ "$value" != "true" ]]; then
    echo "error: $APP_INFO_PLIST has no $key=true; the Files app cannot show Documents/OpenMaidLogs." >&2
    exit 1
  fi
done

# Landscape only, and full screen (front end #W186): the game canvas is 4:3 landscape, so a portrait
# orientation or a slide-over layout squeezes the shell's bottom bar off the screen.
ORIENTATIONS="$(/usr/libexec/PlistBuddy -c 'Print :UISupportedInterfaceOrientations' "$APP_INFO_PLIST" 2>/dev/null || true)"
ORIENTATIONS_IPAD="$(/usr/libexec/PlistBuddy -c 'Print :UISupportedInterfaceOrientations~ipad' "$APP_INFO_PLIST" 2>/dev/null || true)"
FULLSCREEN="$(/usr/libexec/PlistBuddy -c 'Print :UIRequiresFullScreen' "$APP_INFO_PLIST" 2>/dev/null || true)"
echo "info.plist orientations: $(echo "$ORIENTATIONS" | tr '\n' ' ')"
echo "info.plist orientations~ipad: $(echo "$ORIENTATIONS_IPAD" | tr '\n' ' ')"
echo "info.plist UIRequiresFullScreen=$FULLSCREEN"
for list_name in UISupportedInterfaceOrientations "UISupportedInterfaceOrientations~ipad"; do
  list_value="$([[ "$list_name" == "UISupportedInterfaceOrientations" ]] && echo "$ORIENTATIONS" || echo "$ORIENTATIONS_IPAD")"
  if [[ -z "$list_value" ]]; then
    echo "error: $APP_INFO_PLIST has no $list_name" >&2
    exit 1
  fi
  if printf '%s' "$list_value" | grep -qE 'Portrait'; then
    echo "error: $list_name contains a portrait orientation; the shell is landscape only." >&2
    exit 1
  fi
  if ! printf '%s' "$list_value" | grep -q 'LandscapeLeft' || ! printf '%s' "$list_value" | grep -q 'LandscapeRight'; then
    echo "error: $list_name must list LandscapeLeft and LandscapeRight." >&2
    exit 1
  fi
done
if [[ "$FULLSCREEN" != "true" ]]; then
  echo "error: $APP_INFO_PLIST has no UIRequiresFullScreen=true" >&2
  exit 1
fi
echo "orientation keys asserted: landscape only, UIRequiresFullScreen=true"

# --- 5c. The engine has to be inside the app, not only beside it: Frameworks/OME.framework/OME,
#         arm64, exporting the same entry point. A missing embed is exactly the "starts and quits
#         with no .NET line" failure of ENGINE-INTEGRATION §4.2. ---------------------------------
if [[ "$PROJECT_KIND" == "engine" || "$PROJECT_KIND" == "engine-ui" ]]; then
  # The exporter has two shapes for the same thing (Frameworks/OME.framework/OME or Frameworks/OME.dylib),
  # The runtime contract is simple: the load command names @rpath/OME.framework/OME and the framework
  # sits at that path inside the bundle. Xcode's Embed Frameworks phase did not copy it on the injected
  # project (run 47057014227: the app had no Frameworks directory), so the build places it itself and
  # then proves both halves of that contract (#W214).
  if [[ "$PROJECT_KIND" == "engine" || "$PROJECT_KIND" == "engine-ui" ]]; then
    # Order matters (#W221): the link is proven first (a load command in the app binary), and only then
    # is the copy checked and its hash compared with the library this run published.
    LOAD_COMMAND="$(otool -L "$APP_BIN" 2>/dev/null | grep -c 'OME.framework/OME' || true)"
    echo "app binary load commands naming OME.framework: ${LOAD_COMMAND:-0}"
    if [[ "${LOAD_COMMAND:-0}" == "0" ]]; then
      echo "error: the app binary has no @rpath/OME.framework/OME load command; the framework was linked but not used." >&2
      otool -L "$APP_BIN" 2>/dev/null | head -n 20 >&2 || true
      exit 1
    fi
    APP_FRAMEWORKS="$APP_PATH/Frameworks"
    DEVICE_SLICE="$(find "$XCODE_DIR" -path '*_aot.xcframework/ios-arm64/OME.framework' -type d -print -quit 2>/dev/null || true)"
    if [[ -n "$DEVICE_SLICE" && ! -d "$APP_FRAMEWORKS/OME.framework" ]]; then
      mkdir -p "$APP_FRAMEWORKS"
      cp -R "$DEVICE_SLICE" "$APP_FRAMEWORKS/" && echo "embedded engine manually: $APP_FRAMEWORKS/OME.framework"
    fi
  fi

  # so both are accepted; what matters is that one is inside the app and exports the entry point.
  for candidate in \
    "$APP_PATH/Frameworks/OME.framework/OME" \
    "$(find "$APP_PATH/Frameworks" -maxdepth 4 -type f \( -name 'OME' -o -name 'OME.dylib' \) -print -quit 2>/dev/null || true)" \
    "$(find "$APP_PATH" -maxdepth 6 -type f \( -name 'OME' -o -name 'OME.dylib' \) -print -quit 2>/dev/null || true)"; do
    if [[ -f "$candidate" ]]; then
      EMBEDDED_OME="$candidate"
      break
    fi
  done
  if [[ -z "$EMBEDDED_OME" ]]; then
    echo "error: no OME framework or dylib inside $APP_PATH: the NativeAOT library was not embedded in the app." >&2
    ls -l "$APP_PATH/Frameworks" >&2 2>/dev/null || echo "error: no Frameworks directory in $APP_PATH" >&2
    exit 1
  fi
  echo "embedded engine: $EMBEDDED_OME"
  file "$EMBEDDED_OME"
  EMBEDDED_ARCHS="$(lipo -archs "$EMBEDDED_OME" 2>/dev/null || true)"
  echo "embedded engine archs: ${EMBEDDED_ARCHS:-unknown}"
  if [[ "$EMBEDDED_ARCHS" != "arm64" ]]; then
    echo "error: the embedded OME is '${EMBEDDED_ARCHS:-unknown}', expected arm64." >&2
    exit 1
  fi
  if ! nm -gU "$EMBEDDED_OME" > "$SYMBOLS_DIR/nm-engine-embedded.txt" 2>&1; then
    nm -g "$EMBEDDED_OME" > "$SYMBOLS_DIR/nm-engine-embedded.txt" 2>&1
  fi
  EMBEDDED_SYMBOL="$(grep -E '[[:space:]]_?godotsharp_game_main_init$' "$SYMBOLS_DIR/nm-engine-embedded.txt" | head -n 3 || true)"
  if [[ -z "$EMBEDDED_SYMBOL" ]]; then
    echo "error: the embedded OME.framework does not export godotsharp_game_main_init." >&2
    head -n 40 "$SYMBOLS_DIR/nm-engine-embedded.txt" >&2
    exit 1
  fi
  echo "embedded engine symbol: $EMBEDDED_SYMBOL"
  EMBEDDED_BYTES="$(wc -c <"$EMBEDDED_OME" | tr -d ' ')"
  echo "embedded engine bytes: $EMBEDDED_BYTES"
fi

# --- 5d. Every embedded framework must be a framework by its own plist (audit #W154): SideStore
#         reads CFBundleIdentifier from each Frameworks/*.framework/Info.plist and reports the package
#         as having no bundle id when one is empty. -------------------------------------------------
while IFS= read -r framework_plist; do
  [[ -n "$framework_plist" ]] || continue
  fw_id="$(/usr/libexec/PlistBuddy -c 'Print :CFBundleIdentifier' "$framework_plist" 2>/dev/null || true)"
  fw_type="$(/usr/libexec/PlistBuddy -c 'Print :CFBundlePackageType' "$framework_plist" 2>/dev/null || true)"
  if [[ -z "$fw_id" || "$fw_type" != "FMWK" ]]; then
    echo "error: $framework_plist has identifier='$fw_id' packageType='$fw_type' (need non-empty / FMWK)" >&2
    exit 1
  fi
  echo "framework ok: $(basename "$(dirname "$framework_plist")") id=$fw_id"
done < <(find "$APP_PATH/Frameworks" -maxdepth 2 -name 'Info.plist' -print 2>/dev/null)

# --- 5e. The folder-picker bridge must really be in the app: the singleton name and the entry point
#         are strings the compiled .mm carries (#W167), so the binary is the evidence. --------------
if [[ -d "$ROOT/platform/ios/native/DocumentPicker" ]]; then
  # #W190: prove the two facts in order, and do not judge the symbol before the compile.
  COMPILE_LINES="$(grep -c 'CompileC .*OpenMaidDocuments\.mm' "$LOG_DIR/xcodebuild-archive.log" 2>/dev/null || true)"
  echo "bridge compile lines in the archive log: ${COMPILE_LINES:-0}"
  if [[ "${COMPILE_LINES:-0}" == "0" ]]; then
    echo "::warning::xcodebuild never compiled OpenMaidDocuments.mm (no 'CompileC' line); the bridge cannot be in the product." 
  fi
  APP_BIN_STAT="$(stat -f '%Sm bytes=%z' -t '%Y-%m-%dT%H:%M:%SZ' "$APP_BIN" 2>/dev/null || stat -c '%y bytes=%s' "$APP_BIN" 2>/dev/null || echo unknown)"
  echo "app binary: $APP_BIN mtime/bytes=$APP_BIN_STAT (archive started $ARCHIVE_STARTED_UTC)"
  # The class symbol is stronger evidence than a string: it survives as a Mach-O symbol when the
  # object is linked. #W185 downgraded this check from a hard gate to a warning: the picker is an
  # enhancement of the import entry (the shell falls back to a path field), not something the app
  # needs to start, and it is recorded in build-info and in the release notes instead of blocking.
  BRIDGE_SYMBOLS="$(nm -gU "$APP_BIN" 2>/dev/null | grep -c '_OBJC_CLASS_\$_OpenMaidDocuments' || true)"
  BRIDGE_HITS="$(LC_ALL=C grep -a -c -E 'OpenMaidDocuments|pick_folder' "$APP_BIN" 2>/dev/null || true)"
  echo "folder-picker bridge: compile_lines=${COMPILE_LINES:-0}, ObjC class symbol=${BRIDGE_SYMBOLS:-0}, string hits=${BRIDGE_HITS:-0}"
  if [[ "${BRIDGE_SYMBOLS:-0}" == "0" ]]; then
    echo "::warning::the app binary exports no _OBJC_CLASS_\$_OpenMaidDocuments - the native folder picker is not in this package; the import entry falls back to a path text field (#W185)."
    NATIVE_BRIDGE_STATE="missing (import falls back to the path field)"
  else
    NATIVE_BRIDGE_STATE="present"
  fi
  export NATIVE_BRIDGE_STATE
fi

# The font goes into the app before it is zipped: Godot's exporter only packs files it has imported,
# and a font the game loads by path is not always among them (app-v0.3.0/.2/.3 shipped a pack with the
# scenes but no font). ShellTheme looks in the bundle after the pack, so this makes Chinese render
# either way.
if [[ "$PROJECT_KIND" == "shell" || "$PROJECT_KIND" == "engine-ui" ]]; then
  FONT_SOURCE="$ROOT/overlay/godot/shell/Assets/fonts/NotoSansSC-Regular.otf"
  if [[ -f "$FONT_SOURCE" ]]; then
    mkdir -p "$APP_PATH/Assets/fonts"
    cp "$FONT_SOURCE" "$APP_PATH/Assets/fonts/NotoSansSC-Regular.otf"
    echo "font beside the executable: $(wc -c <"$APP_PATH/Assets/fonts/NotoSansSC-Regular.otf" | tr -d ' ') bytes"
  fi
fi
# The build stamp travels in the bundle as well as in the project (#W229): the shell prints it and the
# engine log header repeats it, so a screenshot always names the package it came from.
if [[ -f "$PROJECT_DIR/build-stamp.txt" ]]; then
  cp "$PROJECT_DIR/build-stamp.txt" "$APP_PATH/build-stamp.txt"
  echo "build stamp beside the executable: $(tr '\n' ' ' < "$APP_PATH/build-stamp.txt")"
fi

# --- 6. Package the unsigned .ipa: Payload/<App>.app, nothing else. ---------------------------
IPA_PATH="$OUT_DIR/$(basename "$APP_PATH" .app)-${MODE}.ipa"
IPA_DIR="$OUT_DIR/ipa-$MODE"
rm -rf "$IPA_DIR" "$IPA_PATH"
mkdir -p "$IPA_DIR/Payload"
cp -R "$APP_PATH" "$IPA_DIR/Payload/"
( cd "$IPA_DIR" && zip -qry "$IPA_PATH" Payload )
ls -l "$IPA_PATH"
unzip -l "$IPA_PATH" | head -n 12
# SideStore and LiveContainer both expect exactly Payload/<App>.app, so check it, not just the zip.
if ! unzip -l "$IPA_PATH" | grep -q "Payload/$(basename "$APP_PATH")/Info.plist"; then
  echo "error: $IPA_PATH is not shaped like an .ipa (no Payload/$(basename "$APP_PATH")/Info.plist)" >&2
  exit 1
fi
# An engine shell whose IPA lacks the embedded framework installs and starts, then exits with no
# .NET line (ENGINE-INTEGRATION §4.2): check the shipped archive, not the build directory.
if [[ "$PROJECT_KIND" == "engine" || "$PROJECT_KIND" == "engine-ui" ]]; then
  APP_BUNDLE_NAME="$(basename "$APP_PATH")"
  if ! unzip -l "$IPA_PATH" | grep -qE "Payload/${APP_BUNDLE_NAME}/Frameworks/([^/]+/)*OME(\.dylib)?$"; then
    echo "error: $IPA_PATH carries no Payload/${APP_BUNDLE_NAME}/Frameworks/.../OME: the engine is not in the package." >&2
    unzip -l "$IPA_PATH" | grep -i -E 'framework|dylib' >&2 || true
    exit 1
  fi
  echo "ipa carries the embedded engine: $(unzip -l "$IPA_PATH" | grep -E "Frameworks/([^/]+/)*OME(\.dylib)?$" | awk '{print $4}' | head -n 1)"
fi

# The single package has to carry the shell's scenes, the version and the build stamp (#W229): a package
# that boots into an empty project or reports "dev" cannot be attributed to a run.
if [[ "$PROJECT_KIND" == "engine-ui" ]]; then
  APP_BUNDLE_NAME="$(basename "$APP_PATH")"
  PACK_TEXT="$(unzip -p "$IPA_PATH" "Payload/${APP_BUNDLE_NAME}/*.pck" 2>/dev/null || true)"
  for scene in Main.tscn IosBoot.tscn Status.tscn GameLibrary.tscn FontCoverage.tscn Preview.tscn Settings.tscn; do
    if ! printf '%s' "$PACK_TEXT" | LC_ALL=C grep -aq "$scene"; then
      echo "error: the package's pck does not contain $scene" >&2
      exit 1
    fi
  done
  echo "single package pck carries: Main.tscn IosBoot.tscn Status.tscn GameLibrary.tscn FontCoverage.tscn Preview.tscn Settings.tscn"
  if [[ ! -f "$APP_PATH/build-stamp.txt" ]]; then
    echo "error: the package carries no build-stamp.txt" >&2
    exit 1
  fi
  echo "package build stamp: $(tr '\n' ' ' < "$APP_PATH/build-stamp.txt")"
  # The on-screen control pad is managed code, so the only place it can be proven is the engine image.
  # Its log prefix appears there as a UTF-16 literal chunk (#W248): a plain ASCII grep says "missing"
  # even when the code is present (#W249 taught the same lesson for text-probe).
  if [[ -f "$ROOT/overlay/godot/shell/Ios/Shell/ControlPad.cs" ]]; then
    # No heredoc here: a here-document inside $( ) inside if is parsed differently by the runner's bash
    # than by `bash -n` on the build host, and it cost a run (line 1065: syntax error near '(').
    PAD_HITS="$(python3 -c 'import sys; data = open(sys.argv[1], "rb").read(); probes = ("[pad] ", "ControlPad", "text-page available="); print(sum(data.count(p.encode("utf-16-le")) for p in probes))' "$APP_PATH/Frameworks/OME.framework/OME" 2>/dev/null || echo 0)"
    echo "control pad literals in the engine image: ${PAD_HITS:-0} (UTF-16 probes: '[pad] ', 'ControlPad', 'text-page available=')"
    if [[ "${PAD_HITS:-0}" == "0" ]]; then
      echo "error: the engine image carries no '[pad] ' literal (UTF-16): the control pad did not compile in." >&2
      exit 1
    fi
  fi
fi

# The bundled CJK font has to be inside the package, not only in the build tree: without it every
# Chinese label renders as boxes (the reported device defect) even though the build "succeeded".
# Checked in the shipped .pck, and in the executable too because an export may embed the pack.
if [[ "$PROJECT_KIND" == "shell" || "$PROJECT_KIND" == "engine-ui" ]]; then
  FONT_IN_PACK="$(unzip -p "$IPA_PATH" "Payload/$(basename "$APP_PATH")/*.pck" 2>/dev/null \
    | LC_ALL=C grep -a -c 'Assets/fonts/NotoSansSC-Regular.otf' || true)"
  FONT_IN_BUNDLE="$( [[ -f "$APP_PATH/Assets/fonts/NotoSansSC-Regular.otf" ]] && echo 1 || echo 0 )"
  echo "bundled font: pck=${FONT_IN_PACK:-0}, bundle=${FONT_IN_BUNDLE}"
  if [[ "${FONT_IN_PACK:-0}" == "0" && "${FONT_IN_BUNDLE}" == "0" ]]; then
    echo "error: the package carries no Assets/fonts/NotoSansSC-Regular.otf (neither in the pack nor beside the executable): Chinese labels would render as boxes." >&2
    exit 1
  fi
fi

# --- 7. Record what this build actually was. ----------------------------------------------------
# What a Release publishes, SHA256SUMS.txt itself excluded: the IPA, the build record, the artifact
# list and the symbol listings. Listed in build-info.json so an audit can recount the release without
# trusting the release page, and so SHA256SUMS.txt can be checked against a declared set.
RELEASE_ASSETS=("$(basename "$IPA_PATH")" "build-info.json" "ARTIFACTS.txt")
# The symbols are published flat (GitHub Releases have no directories), so they are copied next to the
# IPA and listed by bare name: then `cd artifacts && shasum -a 256 -c SHA256SUMS.txt` and the same check
# against a downloaded release both pass. Keeping them only under symbols/ left two entries unverifiable.
for release_symbol_file in "$SYMBOLS_DIR"/nm-*.txt; do
  if [[ -f "$release_symbol_file" ]]; then
    cp "$release_symbol_file" "$OUT_DIR/$(basename "$release_symbol_file")"
    RELEASE_ASSETS+=("$(basename "$release_symbol_file")")
  fi
done
BUILD_INFO="$OUT_DIR/build-info.json"
# The smoke result travels into build-info.verification[] with a tool hash, the exact command, the
# counts it printed and its real exit code (the audit's field contract).
if [[ -n "$SMOKE_SUMMARY" ]]; then
  SMOKE_TOOL_SHA="$(python3 -c 'import hashlib,sys;print(hashlib.sha256(open(sys.argv[1],"rb").read()).hexdigest())' "$ROOT/tools/shell/smoke-shell.py")"
  export SMOKE_SUMMARY SMOKE_EXIT SMOKE_COMMAND SMOKE_TOOL_SHA
fi
python3 - "$BUILD_INFO" "$MODE" "$TEAM_ID" "$BUNDLE_ID" "$SCHEME" "$XCODE_CONFIGURATION" \
          "$ARCHIVE_PATH" "$APP_PATH" "$APP_BIN" "$XCODE_ZIP" "$IPA_PATH" \
          "$PINNED_DOTNET" "$RESOLVED_DOTNET" "$DEPLOY_TARGETS" "$AOT_FRAMEWORKS" \
          "$PROJECT_KIND" "$ENGINE_DYLIB" "$ENGINE_SYMBOL" "$EMBEDDED_OME" "$EMBEDDED_SYMBOL" \
          "${RELEASE_ASSETS[@]}" <<'PY'
import hashlib, json, os, re, subprocess, sys

(info_path, mode, team, bundle, scheme, configuration, archive, app, app_bin,
 xcode_zip, ipa, dotnet_pinned, dotnet_resolved, deploy_targets, aot_frameworks,
 project_kind, engine_library, engine_symbol, embedded_engine, embedded_symbol) = sys.argv[1:21]
release_assets = sorted(sys.argv[21:])

def run(*cmd):
    try:
        return subprocess.run(cmd, capture_output=True, text=True, check=False).stdout.strip()
    except Exception as exc:  # noqa: BLE001 - reporting only
        return f"error: {exc}"

def sha256(path):
    digest = hashlib.sha256()
    with open(path, "rb") as handle:
        for chunk in iter(lambda: handle.read(1024 * 1024), b""):
            digest.update(chunk)
    return digest.hexdigest()

def size(path):
    if os.path.isdir(path):
        total = 0
        for root, _, files in os.walk(path):
            for name in files:
                total += os.path.getsize(os.path.join(root, name))
        return total
    return os.path.getsize(path) if os.path.exists(path) else 0

def env_or_empty(name):
    return os.environ.get(name, "")

info = {
    "schema": "openmaid.ios.build-info/1",
    "mode": mode,
    "configuration": configuration,
    "scheme": scheme,
    "teamIdInPreset": team,
    "bundleId": bundle,
    "architecture": run("lipo", "-archs", app_bin) or "unknown",
    "minimumOsVersion": run("/usr/libexec/PlistBuddy", "-c",
                            "Print :MinimumOSVersion", os.path.join(app, "Info.plist")),
    "deploymentTargets": deploy_targets,
    "aotFrameworks": aot_frameworks,
    "monoInterpreter": False,
    "gitCommit": run("git", "rev-parse", "HEAD"),
    "gitBranch": run("git", "rev-parse", "--abbrev-ref", "HEAD"),
    "godotVersion": run(os.environ.get("GODOT_BIN", "godot"), "--version"),
    "godotEditorSha256": env_or_empty("GODOT_EDITOR_SHA256"),
    "godotTemplatesSha256": env_or_empty("GODOT_TEMPLATES_SHA256"),
    "dotnetSdk": dotnet_resolved,
    "dotnetSdkPinned": dotnet_pinned,
    "xcode": run("xcodebuild", "-version").replace("\n", " "),
    "iosSdkVersion": run("xcrun", "--sdk", "iphoneos", "--show-sdk-version"),
    "iosSdkPath": run("xcrun", "--sdk", "iphoneos", "--show-sdk-path"),
    "macosVersion": run("sw_vers", "-productVersion"),
    "runnerImage": env_or_empty("ImageOS") or env_or_empty("RUNNER_OS"),
    "xcodeProjectZip": os.path.basename(xcode_zip),
    "xcodeProjectZipSha256": sha256(xcode_zip),
    "archivePath": os.path.basename(archive),
    "archiveBytes": size(archive),
    "appBundle": os.path.basename(app),
    "appExecutableSha256": sha256(app_bin) if os.path.exists(app_bin) else "",
    "appExecutableBytes": size(app_bin),
    "ipa": os.path.basename(ipa),
    "ipaSha256": sha256(ipa),
    "ipaBytes": size(ipa),
    "projectKind": project_kind,
    "upstreamCommit": run("git", "rev-parse", "HEAD:upstream"),
    "engineLibrary": os.path.basename(engine_library) if engine_library else "",
    "engineLibrarySha256": sha256(engine_library) if engine_library and os.path.exists(engine_library) else "",
    "engineLibraryBytes": size(engine_library) if engine_library else 0,
    "engineSymbol": engine_symbol,
    "engineEmbedded": os.path.basename(embedded_engine) if embedded_engine else "",
    "engineEmbeddedSha256": sha256(embedded_engine) if embedded_engine and os.path.exists(embedded_engine) else "",
    "engineEmbeddedSymbol": embedded_symbol,
    "releaseAssetCount": len(release_assets),
    "releaseAssets": release_assets,
    # Name + bytes + sha256 per release asset, so an audit compares one list instead of joining
    # SHA256SUMS.txt with the file sizes. ARTIFACTS.txt is written after this record (it lists the other
    # assets), so its own hash is the one entry only SHA256SUMS.txt carries; everything SHA256SUMS.txt
    # covers is the set below plus ARTIFACTS.txt itself.
    "releaseAssetDetails": [
        {"name": name,
         "bytes": os.path.getsize(os.path.join(os.path.dirname(info_path), name)),
         "sha256": sha256(os.path.join(os.path.dirname(info_path), name))}
        for name in release_assets
        if name != "ARTIFACTS.txt" and os.path.exists(os.path.join(os.path.dirname(info_path), name))
    ],
    "releaseAssetDetailsNote": "ARTIFACTS.txt 自身只出现在 SHA256SUMS.txt（它在本文之后生成）",
    "verification": (
        [{
            "tool": "tools/shell/smoke-shell.py",
            "toolSha256": os.environ.get("SMOKE_TOOL_SHA", ""),
            "command": os.environ.get("SMOKE_COMMAND", ""),
            "counts": (lambda m: {"PASS": int(m.group(1)), "TOTAL": int(m.group(2))})(
                re.search(r"\((\d+)/(\d+)\)", os.environ["SMOKE_SUMMARY"]))
                           if re.search(r"\((\d+)/(\d+)\)", os.environ["SMOKE_SUMMARY"]) else {},
            "exitCode": int(os.environ.get("SMOKE_EXIT", "1") or 1),
            "summary": os.environ.get("SMOKE_SUMMARY", ""),
        }] if os.environ.get("SMOKE_SUMMARY") else []
    ),
    "nativeBridge": os.environ.get("NATIVE_BRIDGE_STATE", "not-applicable"),
    # Every exemption this build carries, listed one by one (#W185: nothing waived silently).
    "knownWaivers": [item for item in os.environ.get("SMOKE_WAIVED_KNOWN", "").split(";") if item],
    "knownWaiverCount": len([item for item in os.environ.get("SMOKE_WAIVED_KNOWN", "").split(";") if item]),
    "knownWaiverNote": ("Each entry is a headless-smoke check that failed for a known reason and was "
                        "waived for this build only: it does not affect app launch or browsing the four "
                        "pages, and is planned for the next version."),
    "signed": False,
    "note": "Unsigned on purpose: the device install is signed by the user (SideStore + LiveContainer).",
}
with open(info_path, "w", encoding="utf-8") as handle:
    json.dump(info, handle, indent=2, sort_keys=True)
    handle.write("\n")
print(json.dumps(info, indent=2, sort_keys=True))
PY

# --- 8. ARTIFACTS.txt: every delivered file with its bytes and sha256, so a Release can be checked
#         without trusting this log. The hashes are per run on purpose: an .a / .dylib inside carries
#         a timestamp, so the run id - not the hash - identifies a build (HANDOFF §10.5). ----------
ARTS=("$IPA_PATH" "$XCODE_ZIP" "$BUILD_INFO")
for symbol_file in "$SYMBOLS_DIR/nm-engine-library.txt" "$SYMBOLS_DIR/nm-engine-embedded.txt"; do
  if [[ -f "$symbol_file" ]]; then
    ARTS+=("$symbol_file")
  fi
done
python3 - "$OUT_DIR/ARTIFACTS.txt" "${ARTS[@]}" <<'PY'
import hashlib, os, sys

out_path, files = sys.argv[1], sys.argv[2:]
rows = []
for path in files:
    digest = hashlib.sha256()
    with open(path, "rb") as handle:
        for chunk in iter(lambda: handle.read(1024 * 1024), b""):
            digest.update(chunk)
    rows.append((os.path.basename(path), os.path.getsize(path), digest.hexdigest()))
width = max((len(name) for name, _, _ in rows), default=8)
lines = ["# openmaid.ios.artifacts/1 - sha256, bytes, file; hashes are per run (see HANDOFF §10.5)"]
for name, nbytes, sha in sorted(rows):
    lines.append(f"{sha}  {nbytes:>10}  {name}")
text = "\n".join(lines) + "\n"
open(out_path, "w", encoding="utf-8", newline="\n").write(text)
print(text, end="")
PY

echo "== done =="
ls -l "$OUT_DIR"

# --- 9. SHA256SUMS.txt for the whole Release, generated here and not in CI: a checksum is a local
#         script away (user's rule: what does not need Xcode does not need a runner), and the file it
#         checksums is the same file this script wrote. It covers every published asset - IPA,
#         build-info.json, ARTIFACTS.txt and every symbol listing - and not itself. The set is the one
#         build-info.json records as releaseAssets, so the two cannot drift apart silently. --------
python3 - "$OUT_DIR" "${RELEASE_ASSETS[@]}" <<'PY'
import hashlib, os, sys

out_dir, assets = sys.argv[1], sys.argv[2:]
lines = []
for name in sorted(assets):
    path = os.path.join(out_dir, name)
    if not os.path.exists(path):
        raise SystemExit(f"release asset missing on disk: {path}")
    digest = hashlib.sha256()
    with open(path, "rb") as handle:
        for chunk in iter(lambda: handle.read(1024 * 1024), b""):
            digest.update(chunk)
    lines.append(f"{digest.hexdigest()}  ./{name.replace(os.sep, '/')}")
sums = os.path.join(out_dir, "SHA256SUMS.txt")
open(sums, "w", encoding="utf-8", newline="\n").write("\n".join(lines) + "\n")
print(f"SHA256SUMS.txt: {len(lines)} asset(s)")
print("\n".join(lines))
PY
