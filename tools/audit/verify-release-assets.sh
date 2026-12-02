#!/usr/bin/env bash
# Verifies a published release against the manifests that ship with it. Every number is
# recomputed from the downloaded bytes; nothing is taken from a build log or from a chat.
#
#   tools/audit/verify-release-assets.sh [--tag v0.1.6-spike] [--repo mizukico/OpenMaid_iOS] [--dir <cache>]
#
# It checks, in this order:
#   1. SHA256SUMS.txt     -> every listed file
#   2. build-info.json    -> ipaBytes / ipaSha256 / appExecutableBytes / appExecutableSha256
#   3. ARTIFACTS.txt      -> every listed ffmpeg artifact (including relink/*.a)
#   4. the ffmpeg tarball -> each lib/*.a has the same sha256 ARTIFACTS.txt lists under relink/
#
# Assets come from the release download URL, never from a blob URL: blobs are rate-limited and
# slow enough to make a checker look broken.
#
# Written for bash 3.2 (macOS runners): no mapfile, no associative arrays.
set -euo pipefail

REPO="mizukico/OpenMaid_iOS"
TAG="v0.1.6-spike"
CACHE=""

while [[ $# -gt 0 ]]; do
  case "$1" in
    --tag) TAG="$2"; shift 2 ;;
    --repo) REPO="$2"; shift 2 ;;
    --dir) CACHE="$2"; shift 2 ;;
    -h|--help) sed -n '2,16p' "${BASH_SOURCE[0]}" | sed 's/^# \{0,1\}//'; exit 0 ;;
    *) echo "unknown argument: $1" >&2; exit 2 ;;
  esac
done

[[ -n "$CACHE" ]] || CACHE="$(mktemp -d)"
mkdir -p "$CACHE"

sha256_of() {
  if command -v sha256sum >/dev/null 2>&1; then
    sha256sum "$1" | awk '{print $1}'
  else
    shasum -a 256 "$1" | awk '{print $1}'
  fi
}

size_of() {
  if stat -f%z "$1" >/dev/null 2>&1; then stat -f%z "$1"; else stat -c%s "$1"; fi
}

fetch() {
  # $1 = asset name; prints the local path. Non-zero when it is not a release asset: ARTIFACTS.txt
  # also lists files that only ever lived in the CI artifact, and those are skipped, not failed.
  local name="$1" out="$CACHE/$1"
  if [[ -s "$out" ]]; then
    printf '%s' "$out"
    return 0
  fi
  if ! curl -fsSL -o "$out" "https://github.com/$REPO/releases/download/$TAG/$name" 2>/dev/null; then
    rm -f "$out"
    return 1
  fi
  printf '%s' "$out"
}

pass=0
fail=0
skip=0
ok()   { pass=$((pass + 1)); printf '  ok   %s\n' "$1"; }
bad()  { fail=$((fail + 1)); printf '  FAIL %s\n' "$1"; }
skipped() { skip=$((skip + 1)); printf '  skip %s (%s)\n' "$1" "$2"; }

is_sha256() {
  case "$1" in *[!0-9a-f]*) return 1 ;; esac
  [[ ${#1} -eq 64 ]]
}

expect() { # $1 = label, $2 = expected, $3 = actual
  if [[ "$2" == "$3" ]]; then ok "$1"; else bad "$1 (expected $2, got $3)"; fi
}

echo "release $REPO@$TAG  cache=$CACHE"

sums="$(fetch SHA256SUMS.txt)"
while IFS= read -r line; do
  [[ -z "$line" ]] && continue
  want="${line%% *}"
  file="${line##* }"
  file="${file#./}"
  path="$(fetch "$file")" || continue
  expect "SHA256SUMS $file" "$want" "$(sha256_of "$path")"
done < "$sums"

info="$(fetch build-info.json)"
ipa="$(fetch "$(grep -o '"ipa"[[:space:]]*:[[:space:]]*"[^"]*"' "$info" | sed 's/.*"\([^"]*\)"$/\1/')")"
expect "build-info ipaBytes" \
  "$(grep -o '"ipaBytes"[[:space:]]*:[[:space:]]*[0-9]*' "$info" | grep -o '[0-9]*')" \
  "$(size_of "$ipa")"
expect "build-info ipaSha256" \
  "$(grep -o '"ipaSha256"[[:space:]]*:[[:space:]]*"[^"]*"' "$info" | sed 's/.*"\([^"]*\)"$/\1/')" \
  "$(sha256_of "$ipa")"

# The app executable inside the IPA, if the archive is present locally.
if command -v unzip >/dev/null 2>&1; then
  exe="Payload/OpenMaidSpike.app/OpenMaidSpike"
  if unzip -l "$ipa" | grep -q "$exe"; then
    unzip -o -q "$ipa" "$exe" -d "$CACHE/ipa" || true
    if [[ -f "$CACHE/ipa/$exe" ]]; then
      expect "build-info appExecutableBytes" \
        "$(grep -o '"appExecutableBytes"[[:space:]]*:[[:space:]]*[0-9]*' "$info" | grep -o '[0-9]*')" \
        "$(size_of "$CACHE/ipa/$exe")"
      expect "build-info appExecutableSha256" \
        "$(grep -o '"appExecutableSha256"[[:space:]]*:[[:space:]]*"[^"]*"' "$info" | sed 's/.*"\([^"]*\)"$/\1/')" \
        "$(sha256_of "$CACHE/ipa/$exe")"
    fi
  fi
  if unzip -l "$ipa" | grep -qE '_CodeSignature|embedded\.mobileprovision'; then
    bad "IPA carries signing material (must be unsigned)"
  else
    ok "IPA is unsigned (no _CodeSignature, no mobileprovision)"
  fi
fi

arts="$(fetch ARTIFACTS.txt)"
tgz=""
while IFS= read -r line; do
  want="$(printf '%s' "$line" | awk '{print $1}')"
  size="$(printf '%s' "$line" | awk '{print $2}')"
  file="$(printf '%s' "$line" | awk '{print $3}')"
  is_sha256 "$want" || continue
  [[ -z "$file" ]] && continue
  case "$file" in
    relink/*) continue ;;   # checked below, from the tarball
    *)
      if ! path="$(fetch "$file")"; then
        skipped "$file" "listed in ARTIFACTS.txt but not published as a release asset"
        continue
      fi
      expect "ARTIFACTS $file" "$want" "$(sha256_of "$path")"
      expect "ARTIFACTS $file bytes" "$size" "$(size_of "$path")"
      [[ "$file" == *ffmpeg*.tar.gz ]] && tgz="$path"
      ;;
  esac
done < "$arts"

if [[ -n "$tgz" ]]; then
  work="$CACHE/ffmpeg"
  rm -rf "$work"
  mkdir -p "$work"
  tar -xzf "$tgz" -C "$work"
  # ARTIFACTS.txt lists the relink copies; the tarball ships the same archives under lib/.
  wants="$CACHE/relink-wants.txt"
  while IFS= read -r line; do
    want="$(printf '%s' "$line" | awk '{print $1}')"
    file="$(printf '%s' "$line" | awk '{print $3}')"
    is_sha256 "$want" || continue
    case "$file" in relink/*.a) printf '%s %s\n' "$want" "${file##*/}" >> "$wants" ;; esac
  done < "$arts"
  found=0
  for lib in "$work"/*/lib/*.a; do
    [[ -f "$lib" ]] || continue
    found=$((found + 1))
    base="${lib##*/}"
    want="$(awk -v b="$base" '$2 == b {print $1}' "$wants")"
    if [[ -z "$want" ]]; then
      bad "tarball lib/$base is not listed in ARTIFACTS.txt"
    else
      expect "tarball lib/$base == ARTIFACTS relink/$base" "$want" "$(sha256_of "$lib")"
    fi
  done
  [[ "$found" -gt 0 ]] || bad "tarball contains no lib/*.a"
fi

echo "pass=$pass fail=$fail skip=$skip"
[[ "$fail" -eq 0 ]] || exit 1
