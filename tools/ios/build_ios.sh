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
    ENGINE_STAGE="${ENGINE_STAGE:-$ROOT/.tmp/engine-stage}"
    bash "$ROOT/tools/ios/stage_engine.sh" "$ENGINE_STAGE"
    PROJECT_DIR="$ENGINE_STAGE/upstream/godot"
    PROJECT_FILE="OME.csproj"
    APP_NAME="OpenMaid"
    ARTIFACT_STEM="openmaid-ios-engine"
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
python3 - "$PRESET" "$TEAM_ID" "$BUNDLE_ID" <<'PY'
import sys
path, team, bundle = sys.argv[1], sys.argv[2], sys.argv[3]
lines = []
for line in open(path, encoding="utf-8"):
    if line.startswith('application/app_store_team_id='):
        line = f'application/app_store_team_id="{team}"\n'
    elif line.startswith('application/bundle_identifier='):
        line = f'application/bundle_identifier="{bundle}"\n'
    lines.append(line)
open(path, "w", encoding="utf-8").writelines(lines)
PY
grep -E 'app_store_team_id|bundle_identifier' "$PRESET"

# --- 2. Build the C# assemblies the export will embed. Run it inside the project so the pinned
#        SDK in its global.json is the one that resolves. ------------------------------------------
echo "== dotnet build ($XCODE_CONFIGURATION) =="
( cd "$PROJECT_DIR" && dotnet build "$PROJECT_FILE" -c "$XCODE_CONFIGURATION" -v minimal ) \
  2>&1 | tee "$LOG_DIR/dotnet-build.log"

# --- 2b. The engine's managed publish, run here as its own step so its errors and its output are in
#         this log instead of only in Godot's MSBuild panel ("Failed to build project. Check MSBuild
#         panel for details." is all the exporter prints, run 46872561426).
#
#         Deliberately NOT NativeAOT: .NET 10 has no Ahead-of-time compiler for ios-arm64. The runtime
#         pack Microsoft.NETCore.App.Runtime.NativeAOT.ios-arm64 exists (10.0.15), but the compiler pack
#         runtime.ios-arm64.Microsoft.DotNet.ILCompiler stops at 8.0.0-preview.*, so
#         -p:PublishAot=true -r ios-arm64 dies in the SDK with
#         "NETSDK1203: Ahead-of-time compilation is not supported for the target runtime identifier
#         'ios-arm64'" (run 46873741278; also limited by upstream's pinned SDK 10.0.404).
#         What ships is therefore Godot's own iOS form: the published assemblies go into the pck and the
#         export AOT-compiles them (Mono AOT, no interpreter, no JIT) - the requirement D-006 states and
#         the fallback ENGINE-INTEGRATION §5.3 already names. ------------------------------------
ENGINE_PUBLISH_DIR=""
ENGINE_ASSEMBLY=""
if [[ "$PROJECT_KIND" == "engine" ]]; then
  ENGINE_PUBLISH_DIR="$OUT_DIR/engine-publish/ios-arm64"
  rm -rf "$OUT_DIR/engine-publish"
  mkdir -p "$ENGINE_PUBLISH_DIR"
  echo "== dotnet publish (managed, ios-arm64; Godot AOT-compiles it) =="
  ( cd "$PROJECT_DIR" && dotnet publish "$PROJECT_FILE" -c ExportRelease -r ios-arm64 --self-contained true \
      -p:GodotTargetPlatform=ios -p:DebugType=None -p:DebugSymbols=false \
      -o "$ENGINE_PUBLISH_DIR" ) 2>&1 | tee "$LOG_DIR/dotnet-publish.log"
  ENGINE_ASSEMBLY="$ENGINE_PUBLISH_DIR/OME.dll"
  if [[ ! -f "$ENGINE_ASSEMBLY" ]]; then
    echo "error: the publish wrote no OME.dll into $ENGINE_PUBLISH_DIR" >&2
    ls -l "$ENGINE_PUBLISH_DIR" >&2 || true
    exit 1
  fi
  echo "published: $ENGINE_ASSEMBLY ($(wc -c <"$ENGINE_ASSEMBLY" | tr -d ' ') bytes)"
fi

# --- 3. Export the Xcode project. With application/export_project_only the exporter writes the
#        project into the *parent* directory of the export path (dest_dir = p_path.get_base_dir())
#        and names the .xcodeproj after the file's base name, so only the base name matters. ------
XCODE_DIR="$OUT_DIR/xcode-$MODE"
rm -rf "$XCODE_DIR"
mkdir -p "$XCODE_DIR"
EXPORT_PATH="$XCODE_DIR/$APP_NAME.ipa"
echo "== godot export =="
# Run from the project folder: the exporter shells out to `dotnet publish`, which must see the
# same pinned SDK as the build above.
( cd "$PROJECT_DIR" && "$GODOT_BIN" --headless --path . "$GODOT_EXPORT_FLAG" "iOS" "$EXPORT_PATH" ) \
  2>&1 | tee "$LOG_DIR/godot-export.log"

PROJECT_PATH="$(find "$XCODE_DIR" -maxdepth 2 -name '*.xcodeproj' -print -quit)"
if [[ -z "$PROJECT_PATH" ]]; then
  echo "error: Godot wrote no .xcodeproj into $XCODE_DIR" >&2
  find "$XCODE_DIR" -maxdepth 2 -print >&2
  exit 1
fi
echo "project=$PROJECT_PATH"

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
  echo "error: no *_aot.xcframework in the export; this build requires AOT, never the Mono interpreter." >&2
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

# --- 3b. The engine shell's managed code: the engine assembly exists, its own types are in it (not an
#         empty shell), and Godot's export produced the AOT form of it. The cheapest place to fail -
#         before xcodebuild - and the listing is kept as evidence. -------------------------------
SYMBOLS_DIR="$OUT_DIR/symbols"
ENGINE_AOT=""
ENGINE_ASSEMBLY_NAMES="Ome.Engine.Frontend Ome.Engine.Vm Ome.Scripting.Lua Ome.Engine.Devices"
if [[ "$PROJECT_KIND" == "engine" ]]; then
  mkdir -p "$SYMBOLS_DIR"
  ASSEMBLY_BYTES="$(wc -c <"$ENGINE_ASSEMBLY" | tr -d ' ')"
  echo "engine assembly bytes: $ASSEMBLY_BYTES"
  if [[ "${ASSEMBLY_BYTES:-0}" -lt 100000 ]]; then
    echo "error: OME.dll is only $ASSEMBLY_BYTES bytes; that is not the compiled engine." >&2
    exit 1
  fi
  : >"$SYMBOLS_DIR/engine-assembly.txt"
  {
    echo "# OME.dll: the engine's managed assembly, as published for ios-arm64"
    echo "sha256 $(python3 -c 'import hashlib,sys; print(hashlib.sha256(open(sys.argv[1],"rb").read()).hexdigest())' "$ENGINE_ASSEMBLY")"
    echo "bytes $ASSEMBLY_BYTES"
    echo
    echo "# engine type names found in the assembly metadata (proof it is the engine, not a stub)"
  } >>"$SYMBOLS_DIR/engine-assembly.txt"
  for needle in $ENGINE_ASSEMBLY_NAMES; do
    count="$(grep -a -c "$needle" "$ENGINE_ASSEMBLY" || true)"
    echo "$needle occurrences=$count" | tee -a "$SYMBOLS_DIR/engine-assembly.txt"
    if [[ "${count:-0}" == "0" ]]; then
      echo "error: OME.dll carries no '$needle'; it is not the engine assembly." >&2
      exit 1
    fi
  done
  echo "# exported type names (first 200, sorted)" >>"$SYMBOLS_DIR/engine-assembly.txt"
  LC_ALL=C grep -a -o -E 'Ome\.[A-Za-z0-9_.]+' "$ENGINE_ASSEMBLY" | LC_ALL=C sort -u | head -n 200 \
    >>"$SYMBOLS_DIR/engine-assembly.txt" || true
  ENGINE_AOT="$( { ( cd "$XCODE_DIR" && find . -maxdepth 4 -type d -name 'OME_aot.xcframework' ) || true
                  ( cd "$PROJECT_DIR" && find . -maxdepth 6 -type d -name 'OME_aot.xcframework' ) || true
                } | head -n 1 )"
  if [[ -z "$ENGINE_AOT" ]]; then
    echo "error: the export produced no OME_aot.xcframework; the engine's assemblies would run interpreted." >&2
    find "$XCODE_DIR" -maxdepth 4 -name '*_aot.xcframework' -print >&2 || true
    exit 1
  fi
  echo "engine AOT: $ENGINE_AOT"
  find "$ENGINE_AOT" -maxdepth 3 -type f -print | head -n 10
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

INFO_PLIST="$(find "$XCODE_DIR" -maxdepth 2 -name '*-Info.plist' -print -quit)"
if [[ -n "$INFO_PLIST" ]]; then
  /usr/libexec/PlistBuddy -c "Add :UIFileSharingEnabled bool true" "$INFO_PLIST" 2>/dev/null \
    || /usr/libexec/PlistBuddy -c "Set :UIFileSharingEnabled true" "$INFO_PLIST"
  /usr/libexec/PlistBuddy -c "Add :LSSupportsOpeningDocumentsInPlace bool true" "$INFO_PLIST" 2>/dev/null \
    || /usr/libexec/PlistBuddy -c "Set :LSSupportsOpeningDocumentsInPlace true" "$INFO_PLIST"
  echo "patched $(basename "$INFO_PLIST"): Files app can read the sandbox"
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
echo "== xcodebuild archive (unsigned, arm64) =="
set -o pipefail
xcodebuild archive \
  -project "$PROJECT_PATH" \
  -scheme "$SCHEME" \
  -configuration "$XCODE_CONFIGURATION" \
  -destination 'generic/platform=iOS' \
  -archivePath "$ARCHIVE_PATH" \
  ARCHS=arm64 ONLY_ACTIVE_ARCH=NO \
  CODE_SIGNING_ALLOWED=NO CODE_SIGNING_REQUIRED=NO CODE_SIGN_IDENTITY="" \
  PROVISIONING_PROFILE_SPECIFIER="" EXPANDED_CODE_SIGN_IDENTITY="" \
  2>&1 | tee "$LOG_DIR/xcodebuild-archive.log" | tail -n 40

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
for key in UIFileSharingEnabled LSSupportsOpeningDocumentsInPlace; do
  value="$(/usr/libexec/PlistBuddy -c "Print :$key" "$APP_INFO_PLIST" 2>/dev/null || true)"
  echo "info.plist $key=$value"
  if [[ "$value" != "true" ]]; then
    echo "error: $APP_INFO_PLIST has no $key=true; the Files app cannot show Documents/OpenMaidLogs." >&2
    exit 1
  fi
done

# --- 5c. The engine has to be inside the app, not only beside it: the pck (or, when Godot embeds it,
#         the executable) carries the engine's assemblies, and the AOT form of them is linked in. A
#         missing engine is the "starts and quits with no .NET line" failure of ENGINE-INTEGRATION §4.2. ---
ENGINE_IN_PACKAGE=""
if [[ "$PROJECT_KIND" == "engine" ]]; then
  PCK="$(find "$APP_PATH" -maxdepth 1 -type f -name '*.pck' -print -quit 2>/dev/null || true)"
  # Godot either keeps the pck beside the executable or embeds it (binary_format/embed_pck); both are
  # the app, so both are accepted as the carrier, and the one that matches everything is recorded.
  for candidate in "$PCK" "$APP_BIN"; do
    [[ -n "$candidate" ]] || continue
    missing=""
    for needle in $ENGINE_ASSEMBLY_NAMES; do
      count="$(grep -a -c "$needle" "$candidate" || true)"
      if [[ "${count:-0}" == "0" ]]; then
        missing="$needle"
        break
      fi
    done
    if [[ -z "$missing" ]]; then
      ENGINE_IN_PACKAGE="$candidate"
      break
    fi
  done
  if [[ -z "$ENGINE_IN_PACKAGE" ]]; then
    echo "error: neither the pck nor the executable carries the engine's assemblies ($ENGINE_ASSEMBLY_NAMES missing '$missing')." >&2
    find "$APP_PATH" -maxdepth 2 -type f -size +1M -print >&2 || true
    exit 1
  fi
  echo "engine carrier in the app: $ENGINE_IN_PACKAGE ($(wc -c <"$ENGINE_IN_PACKAGE" | tr -d ' ') bytes)"
  : >"$SYMBOLS_DIR/engine-in-package.txt"
  {
    echo "# the engine's assemblies inside $(basename "$ENGINE_IN_PACKAGE")"
    echo "bytes $(wc -c <"$ENGINE_IN_PACKAGE" | tr -d ' ')"
  } >>"$SYMBOLS_DIR/engine-in-package.txt"
  for needle in $ENGINE_ASSEMBLY_NAMES; do
    count="$(grep -a -c "$needle" "$ENGINE_IN_PACKAGE" || true)"
    echo "$needle occurrences=$count" | tee -a "$SYMBOLS_DIR/engine-in-package.txt"
  done
  LC_ALL=C grep -a -o -E 'Ome\.[A-Za-z0-9_.]+' "$ENGINE_IN_PACKAGE" | LC_ALL=C sort -u | head -n 200 \
    >>"$SYMBOLS_DIR/engine-in-package.txt" || true
  # The AOT artefacts are linked into the executable (Mono AOT is static), so the app binary itself has
  # to stay arm64; a fat or simulator slice would prove nothing.
  echo "app binary for the AOT engine: $APP_BIN ($(file -b "$APP_BIN" 2>/dev/null || true))"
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
# The engine has to be in the archive that ships, not only in the build directory: the pck (or the
# executable, when the pck is embedded) must be listed inside Payload/<App>.app.
if [[ "$PROJECT_KIND" == "engine" ]]; then
  APP_BUNDLE_NAME="$(basename "$APP_PATH")"
  if [[ -n "$PCK" ]]; then
    if ! unzip -l "$IPA_PATH" | grep -qF "Payload/${APP_BUNDLE_NAME}/$(basename "$PCK")"; then
      echo "error: $IPA_PATH carries no Payload/${APP_BUNDLE_NAME}/$(basename "$PCK")." >&2
      exit 1
    fi
    echo "ipa carries the engine's pck: Payload/${APP_BUNDLE_NAME}/$(basename "$PCK")"
  else
    echo "ipa carries the engine inside the executable (embed_pck): Payload/${APP_BUNDLE_NAME}/${APP_BUNDLE_NAME}"
  fi
fi

# --- 7. Record what this build actually was. ----------------------------------------------------
BUILD_INFO="$OUT_DIR/build-info.json"
python3 - "$BUILD_INFO" "$MODE" "$TEAM_ID" "$BUNDLE_ID" "$SCHEME" "$XCODE_CONFIGURATION" \
          "$ARCHIVE_PATH" "$APP_PATH" "$APP_BIN" "$XCODE_ZIP" "$IPA_PATH" \
          "$PINNED_DOTNET" "$RESOLVED_DOTNET" "$DEPLOY_TARGETS" "$AOT_FRAMEWORKS" \
          "$PROJECT_KIND" "$ENGINE_ASSEMBLY" "$ENGINE_AOT" "$ENGINE_IN_PACKAGE" <<'PY'
import hashlib, json, os, subprocess, sys

(info_path, mode, team, bundle, scheme, configuration, archive, app, app_bin,
 xcode_zip, ipa, dotnet_pinned, dotnet_resolved, deploy_targets, aot_frameworks,
 project_kind, engine_assembly, engine_aot, engine_in_package) = sys.argv[1:20]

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
    "managedPublish": "godot-mono-aot" if project_kind == "engine" else "",
    "nativeAot": False,
    "nativeAotNote": ("NETSDK1203: .NET 10 has no Ahead-of-time compiler for ios-arm64 "
                      "(runtime.ios-arm64.Microsoft.DotNet.ILCompiler stops at 8.0.0-preview.*); "
                      "see run 46873741278. Godot's Mono AOT is the iOS form that compiles.") if project_kind == "engine" else "",
    "engineAssembly": os.path.basename(engine_assembly) if engine_assembly else "",
    "engineAssemblySha256": sha256(engine_assembly) if engine_assembly and os.path.exists(engine_assembly) else "",
    "engineAssemblyBytes": size(engine_assembly) if engine_assembly else 0,
    "engineAotFramework": os.path.basename(engine_aot.rstrip("/")) if engine_aot else "",
    "engineInPackage": os.path.basename(engine_in_package) if engine_in_package else "",
    "engineInPackageBytes": size(engine_in_package) if engine_in_package else 0,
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
for symbol_file in "$SYMBOLS_DIR/engine-assembly.txt" "$SYMBOLS_DIR/engine-in-package.txt"; do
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
