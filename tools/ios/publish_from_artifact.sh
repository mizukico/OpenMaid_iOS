#!/usr/bin/env bash
# Republishes a package that a finished run already built (#W227).
#
# The release step is the only one that can fail after a two-hour macOS build (a tag that already has a
# Release, a GitHub 5xx, a checksum that no longer matches). The workflow keeps the IPA and its checksums
# as the `openmaid-ios-package-*` artifact before publishing, so recovery is: download, verify, upload.
#
# Usage:
#   publish_from_artifact.sh --run <run-id> --tag <tag> [--dry-run] [--keep <dir>]
#
# It never builds anything, never force-deletes a Release, and refuses to upload when the checksums do not
# verify. Exits 0 when the assets are in place (or --dry-run printed what it would upload).
set -uo pipefail

RUN_ID=""
TAG=""
DRY_RUN=0
KEEP_DIR=""
ARTIFACT_DIR=""
REPO="${REPO:-mizukico/OpenMaid_iOS}"

while [[ $# -gt 0 ]]; do
  case "$1" in
    --run) RUN_ID="${2:-}"; shift 2 ;;
    --tag) TAG="${2:-}"; shift 2 ;;
    --dry-run) DRY_RUN=1; shift ;;
    --keep) KEEP_DIR="${2:-}"; shift 2 ;;
    --artifact-dir) ARTIFACT_DIR="${2:-}"; shift 2 ;;
    *) echo "unknown argument: $1" >&2; exit 2 ;;
  esac
done

if [[ -z "$RUN_ID" || -z "$TAG" ]]; then
  sed -n '2,14p' "$0"
  exit 2
fi

WORK_DIR="${KEEP_DIR:-$(mktemp -d)}"
mkdir -p "$WORK_DIR"

echo "== run $RUN_ID =="
if [[ -n "$ARTIFACT_DIR" ]]; then
  mkdir -p "$WORK_DIR"
  rm -rf "$WORK_DIR/pkg"
  cp -R "$ARTIFACT_DIR" "$WORK_DIR/pkg"
  echo "artifact: $ARTIFACT_DIR (already downloaded)"
else
# Newer runs keep a small, purpose-built package artifact; older ones only have the full build artifact.
# Either is fine as long as it carries the IPA and its checksums.
ARTIFACT="$(gh api "repos/$REPO/actions/runs/$RUN_ID/artifacts" \
  --jq '[.artifacts[] | select(.name | startswith("openmaid-ios-package-"))][0].name')" || {
  echo "error: could not list the artifacts of run $RUN_ID" >&2; exit 1; }
if [[ -z "$ARTIFACT" ]]; then
  ARTIFACT="$(gh api "repos/$REPO/actions/runs/$RUN_ID/artifacts" \
    --jq '[.artifacts[] | select(.name | startswith("openmaid-ios-engine-")) | select(.name | contains("logs") | not)][0].name')" || true
  [[ -n "$ARTIFACT" ]] && echo "note: no package artifact; falling back to the build artifact"
fi
if [[ -z "$ARTIFACT" ]]; then
  echo "error: run $RUN_ID has no package artifact (neither openmaid-ios-package-* nor a build artifact with the IPA)" >&2
  gh api "repos/$REPO/actions/runs/$RUN_ID/artifacts" --jq '.artifacts[] | "  \(.name) \(.size_in_bytes)"' >&2 || true
  exit 1
fi
echo "artifact: $ARTIFACT"

rm -rf "$WORK_DIR/pkg"
gh run download "$RUN_ID" --repo "$REPO" -n "$ARTIFACT" -D "$WORK_DIR/pkg" || {
  echo "error: download of $ARTIFACT failed" >&2; exit 1; }
fi

IPA="$(find "$WORK_DIR/pkg" -name '*.ipa' -print -quit)"
SUMS="$(find "$WORK_DIR/pkg" -name 'SHA256SUMS.txt' -print -quit)"
if [[ -z "$IPA" ]]; then
  echo "error: the artifact has no .ipa:" >&2
  find "$WORK_DIR/pkg" -maxdepth 3 -type f -print >&2
  exit 1
fi
echo "ipa   : $(basename "$IPA") $(wc -c <"$IPA" | tr -d ' ') bytes"

if [[ -n "$SUMS" ]]; then
  echo "== verify the checksums =="
  ( cd "$(dirname "$SUMS")" && shasum -a 256 -c "$(basename "$SUMS")" ) || {
    echo "error: the artifact's own SHA256SUMS.txt does not verify; refusing to publish it" >&2; exit 1; }
else
  # An artifact from before #W227 carries no checksum file; build-info.json recorded the IPA's hash, so
  # that is what the package is checked against.
  INFO="$(find "$WORK_DIR/pkg" -name 'build-info.json' -print -quit)"
  if [[ -z "$INFO" ]]; then
    echo "error: no SHA256SUMS.txt and no build-info.json in the artifact; nothing to verify against" >&2
    exit 1
  fi
  EXPECTED="$(python3 -c 'import json,sys;print(json.load(open(sys.argv[1])).get("ipaSha256",""))' "$INFO")"
  ACTUAL="$(python3 -c 'import hashlib,sys;print(hashlib.sha256(open(sys.argv[1],"rb").read()).hexdigest())' "$IPA")"
  echo "expected sha256: ${EXPECTED:-<none>}"
  echo "actual   sha256: $ACTUAL"
  [[ -n "$EXPECTED" && "$EXPECTED" == "$ACTUAL" ]] || {
    echo "error: the IPA does not match build-info.json's ipaSha256; refusing to publish it" >&2; exit 1; }
  echo "verified against build-info.json (the artifact carries no SHA256SUMS.txt)"
fi

UPLOAD=("$IPA")
for extra in build-info.json ARTIFACTS.txt; do
  found="$(find "$WORK_DIR/pkg" -name "$extra" -print -quit)"
  [[ -n "$found" ]] && UPLOAD+=("$found")
done
while IFS= read -r nm_file; do
  [[ -n "$nm_file" ]] && UPLOAD+=("$nm_file")
done < <(find "$WORK_DIR/pkg" -name 'nm-*.txt')

if [[ "$DRY_RUN" == "1" ]]; then
  echo "dry run: would upload to tag $TAG:"
  printf '  %s\n' "${UPLOAD[@]}"
  [[ -n "${SUMS:-}" ]] && echo "  $SUMS"
  exit 0
fi

echo "== publish to $TAG (idempotent) =="
gh release view "$TAG" --repo "$REPO" >/dev/null 2>&1 || \
  gh release create "$TAG" --repo "$REPO" --title "$TAG" --notes "republished from run $RUN_ID"
ASSETS=("${UPLOAD[@]}")
[[ -n "${SUMS:-}" ]] && ASSETS+=("$SUMS")
gh release upload "$TAG" --repo "$REPO" "${ASSETS[@]}" --clobber || {
  echo "error: upload to $TAG failed" >&2; exit 1; }
echo "published: $(gh release view "$TAG" --repo "$REPO" --json url --jq .url)"
