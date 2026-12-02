#!/usr/bin/env bash
# Refuses a repository state that must never be published: game data, save files, signing
# material. It reads the tracked file list (so it is meaningful on a pull request) or the paths
# named on the command line when there are any.
#
# The hard rule (docs/ios/TECH-PLAN.md section 11): no Eushully data, no installer, no user save,
# no private key or certificate in the repository or in a CI log.
#
# Written for bash 3.2 on purpose: that is what /bin/bash reports on the macOS runners, so no
# mapfile, no associative arrays, no case-modifying expansions here.
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
cd "$ROOT"

fail=0
list="$(mktemp)"
trap 'rm -f "$list"' EXIT

if [[ $# -gt 0 ]]; then
  printf '%s\n' "$@" > "$list"
else
  git ls-files > "$list"
fi

while IFS= read -r path; do
  [[ -z "$path" ]] && continue
  lower="$(printf '%s' "$path" | tr '[:upper:]' '[:lower:]')"
  base="${lower##*/}"
  ext=""
  case "$base" in
    *.*) ext="${base##*.}" ;;
  esac
  case "$ext" in
    alf|ald|pck|sav|s4ac|dat|p12|pfx|keystore|jks|mobileprovision|provisionprofile|cer|crt|key|pem)
      echo "forbidden file: $path (*.$ext)"
      fail=1
      ;;
  esac
  case "$base" in
    id_rsa*|id_ed25519*|.env|.env.*|secrets.*|credentials.*)
      echo "forbidden file: $path"
      fail=1
      ;;
  esac
done < "$list"

# A large tracked file is almost always game data or a build artifact that slipped in.
while IFS= read -r path; do
  [[ -z "$path" ]] && continue
  size="$(git cat-file -s ":$path" 2>/dev/null || printf '0')"
  case "$size" in
    ''|*[!0-9]*) size=0 ;;
  esac
  if [[ "$size" -gt 20971520 ]]; then
    echo "tracked file over 20 MiB: $path ($size bytes)"
    fail=1
  fi
done < "$list"

if [[ "$fail" -ne 0 ]]; then
  echo "repository hygiene check failed" >&2
  exit 1
fi

echo "repository hygiene check passed ($(git ls-files | wc -l | tr -d ' ') tracked files)"
