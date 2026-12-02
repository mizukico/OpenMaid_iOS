#!/usr/bin/env bash
# Fetches the pinned Godot 4.7 .NET (mono) editor and the export templates that match it, and
# verifies both against the release's own SHA512-SUMS.txt. The sums file is itself pinned by a
# SHA256 digest in versions.lock.json, so a swapped artifact cannot pass.
#
# When GITHUB_ENV is set the resolved paths are appended to it for the following steps:
#   GODOT_BIN             the editor binary
#   GODOT_TEMPLATES_DIR   ".../Godot/export_templates/4.7.stable.mono"
#
# Everything is cached under $OPENMAID_GODOT_CACHE (default ~/.cache/openmaid-godot) so the
# many-hundred-megabyte download happens once per runner.
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
LOCK="$ROOT/tools/ios/versions.lock.json"

json_get() {
  python3 - "$LOCK" "$@" <<'PY'
import json, sys
data = json.load(open(sys.argv[1]))
for key in sys.argv[2:]:
    data = data[key]
print(data)
PY
}

GODOT_TAG="$(json_get godot tag)"
TEMPLATES_DIR_NAME="$(json_get godot templatesDirName)"
EDITOR_ASSET="$(json_get godot editorAsset)"
TEMPLATES_ASSET="$(json_get godot templatesAsset)"
SUMS_ASSET="$(json_get godot sumsAsset)"
SUMS_SHA256="$(json_get godot sumsSha256)"
BASE_URL="$(json_get godot downloadBase)"

CACHE="${OPENMAID_GODOT_CACHE:-$HOME/.cache/openmaid-godot}"
mkdir -p "$CACHE"

download() {
  local url="$1" out="$2"
  if [[ -s "$out" ]]; then
    echo "cached: $out"
    return 0
  fi
  echo "download: $url"
  curl -fL --retry 4 --retry-delay 5 --retry-all-errors -o "$out.part" "$url"
  mv "$out.part" "$out"
}

sha256_of() {
  if command -v shasum >/dev/null 2>&1; then shasum -a 256 "$1" | awk '{print $1}'
  else sha256sum "$1" | awk '{print $1}'; fi
}

sha512_of() {
  if command -v shasum >/dev/null 2>&1; then shasum -a 512 "$1" | awk '{print $1}'
  else sha512sum "$1" | awk '{print $1}'; fi
}

verify_sha512() {
  local file="$1" name="$2" sums="$3" expected actual
  # Each line is <sha512><size>  <filename>; the digest is the first 128 characters.
  expected="$(awk -v n="$name" '$NF == n { print substr($1, 1, 128) }' "$sums")"
  if [[ -z "$expected" ]]; then
    echo "error: $name is not listed in $SUMS_ASSET" >&2
    exit 1
  fi
  actual="$(sha512_of "$file")"
  if [[ "$expected" != "$actual" ]]; then
    echo "error: SHA512 mismatch for $name" >&2
    echo "  expected $expected" >&2
    echo "  actual   $actual" >&2
    exit 1
  fi
  echo "SHA512 ok  $name"
}

# 1. The release's checksum list, pinned by SHA256.
SUMS="$CACHE/SHA512-SUMS-${GODOT_TAG}.txt"
download "$BASE_URL/$SUMS_ASSET" "$SUMS"
if [[ "$(sha256_of "$SUMS")" != "$SUMS_SHA256" ]]; then
  echo "error: $SUMS_ASSET does not match the pinned SHA256" >&2
  exit 1
fi
echo "SHA256 ok  $SUMS_ASSET"

# 2. Editor and templates, each verified against the list.
EDITOR_ZIP="$CACHE/$EDITOR_ASSET"
TEMPLATES_TPZ="$CACHE/$TEMPLATES_ASSET"
download "$BASE_URL/$EDITOR_ASSET" "$EDITOR_ZIP"
download "$BASE_URL/$TEMPLATES_ASSET" "$TEMPLATES_TPZ"
verify_sha512 "$EDITOR_ZIP" "$EDITOR_ASSET" "$SUMS"
verify_sha512 "$TEMPLATES_TPZ" "$TEMPLATES_ASSET" "$SUMS"

# 3. Unpack the editor once. The macOS mono archive holds a Godot .app bundle; its exact name has
#    changed between releases, so locate the binary instead of assuming the path.
EDITOR_DIR="$CACHE/editor-${GODOT_TAG}"
if [[ ! -d "$EDITOR_DIR" ]]; then
  mkdir -p "$EDITOR_DIR"
  unzip -q -o "$EDITOR_ZIP" -d "$EDITOR_DIR"
  xattr -dr com.apple.quarantine "$EDITOR_DIR" 2>/dev/null || true
fi

GODOT_BIN="$(find "$EDITOR_DIR" -type f -path '*/Contents/MacOS/*' -print -quit || true)"
if [[ -z "$GODOT_BIN" ]]; then
  # Not a bundle (or an unexpected layout): take the first executable named Godot*.
  GODOT_BIN="$(find "$EDITOR_DIR" -type f -name 'Godot*' -perm -u+x -print -quit || true)"
fi
if [[ -z "$GODOT_BIN" ]]; then
  echo "error: no Godot binary inside $EDITOR_ZIP" >&2
  find "$EDITOR_DIR" -maxdepth 4 -print >&2
  exit 1
fi
chmod +x "$GODOT_BIN"

# 4. Install the templates where the editor looks for them. The .tpz holds a templates/ folder.
GODOT_TEMPLATES_DIR="$HOME/Library/Application Support/Godot/export_templates/$TEMPLATES_DIR_NAME"
if [[ ! -f "$GODOT_TEMPLATES_DIR/version.txt" ]]; then
  EXTRACT="$CACHE/templates-extract-${GODOT_TAG}"
  rm -rf "$EXTRACT"
  mkdir -p "$EXTRACT"
  unzip -q -o "$TEMPLATES_TPZ" -d "$EXTRACT"
  mkdir -p "$GODOT_TEMPLATES_DIR"
  if [[ -d "$EXTRACT/templates" ]]; then
    cp -R "$EXTRACT/templates/." "$GODOT_TEMPLATES_DIR/"
  else
    cp -R "$EXTRACT/." "$GODOT_TEMPLATES_DIR/"
  fi
fi

INSTALLED_VERSION="$(tr -d '\r\n' < "$GODOT_TEMPLATES_DIR/version.txt" 2>/dev/null || true)"
if [[ -z "$INSTALLED_VERSION" ]]; then
  echo "error: no version.txt under $GODOT_TEMPLATES_DIR" >&2
  find "$GODOT_TEMPLATES_DIR" -maxdepth 1 -print >&2
  exit 1
fi
if [[ "$INSTALLED_VERSION" != "$TEMPLATES_DIR_NAME" ]]; then
  # The directory name is what the editor looks up; the stamp inside is informational.
  echo "warning: templates stamp is '$INSTALLED_VERSION', directory is '$TEMPLATES_DIR_NAME'"
fi
if [[ ! -f "$GODOT_TEMPLATES_DIR/ios.zip" ]]; then
  echo "warning: no ios.zip among the templates; the iOS export will fail" >&2
fi

echo "godot editor    $GODOT_BIN"
echo "godot templates $GODOT_TEMPLATES_DIR ($INSTALLED_VERSION)"
echo "editor layout:"
find "$EDITOR_DIR" -maxdepth 3 -print | head -n 20
"$GODOT_BIN" --version
echo "templates sha256 $(sha256_of "$TEMPLATES_TPZ")"
echo "editor sha256    $(sha256_of "$EDITOR_ZIP")"

if [[ -n "${GITHUB_ENV:-}" ]]; then
  {
    echo "GODOT_BIN=$GODOT_BIN"
    echo "GODOT_TEMPLATES_DIR=$GODOT_TEMPLATES_DIR"
    echo "GODOT_TEMPLATES_SHA256=$(sha256_of "$TEMPLATES_TPZ")"
    echo "GODOT_EDITOR_SHA256=$(sha256_of "$EDITOR_ZIP")"
  } >> "$GITHUB_ENV"
fi
