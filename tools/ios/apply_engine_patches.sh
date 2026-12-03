#!/usr/bin/env bash
# Applies (or reverts) the iOS engine patches to the upstream submodule.
#
# The patches are the source of truth for what the port changes in the engine: upstream/ is a pinned submodule and is
# never committed modified. Every job that needs the port's engine reads the patched tree, so it applies them first:
#
#   bash tools/ios/apply_engine_patches.sh          # apply, in order
#   bash tools/ios/apply_engine_patches.sh --revert # back to the pinned upstream, locally
#
# What each one is for:
#   0001  godot/Main.cs, Main.Exit.cs    the iOS host: sandbox roots, no launcher hand-over, lifecycle forwarding
#   0002  godot/Main.Diagnostics.cs      the diagnostics hook's wiring point
#   0003  OwnLibrary                     no libdl on iOS (blocker 1)
#   0004  FfmpegMovieNative              the shim is linked into the image, not opened from a file (blocker 3)
#   0005  IWindowDevice, Main.ScreenMode one screen means no window work (blocker 2)
#   0006  godot/OME.csproj               imports platform/ios/Ome.Ios.Native.props on iOS (blocker 3's link side)
#   0007  engine Sys4 text               the loose layer's scripts are decoded as GBK, the archive's stay CP932 (W235)
#
# Idempotent: a patch that is already applied is reported and skipped, so a re-run after a partial failure is safe.
set -euo pipefail

root="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
upstream="${OME_UPSTREAM_DIR:-$root/upstream}"
pinned="$(git -C "$root" ls-tree HEAD upstream | awk '{print $3}')"
mode="apply"
if [[ "${1:-}" == "--revert" ]]; then mode="revert"; shift; fi
if [[ $# -gt 0 ]]; then upstream="$1"; fi

if [[ ! -e "$upstream/engine/Ome.Engine.Frontend/OwnLibrary.cs" ]]; then
  echo "error: $upstream is not the upstream checkout (engine/Ome.Engine.Frontend/OwnLibrary.cs is missing)." >&2
  echo "       Run 'git submodule update --init --recursive' first." >&2
  exit 1
fi

actual="$(git -C "$upstream" rev-parse HEAD)"
if [[ -n "$pinned" && "$actual" != "$pinned" ]]; then
  echo "note: upstream is at $actual; the patches were written against $pinned." >&2
fi

patches=()
while IFS= read -r patch; do patches+=("$patch"); done < <(ls "$root"/patches/ios/*.diff | sort | tr -d '\r')

if [[ "$mode" == "revert" ]]; then
  # Reverse order, so a later patch never leaves an earlier one half-applied.
  for (( index=${#patches[@]}-1; index>=0; index-- )); do
    patch="${patches[$index]}"
    if git -C "$upstream" apply --reverse --check "$patch" 2>/dev/null; then
      git -C "$upstream" apply --reverse "$patch"
      echo "reverted: $(basename "$patch")"
    else
      echo "not applied: $(basename "$patch")"
    fi
  done
  git -C "$upstream" status --short
  exit 0
fi

applied=0
for patch in "${patches[@]}"; do
  name="$(basename "$patch")"
  if git -C "$upstream" apply --reverse --check "$patch" 2>/dev/null; then
    echo "already applied: $name"
    continue
  fi
  if ! git -C "$upstream" apply --check "$patch" 2>/dev/null; then
    echo "error: $name does not apply to $upstream." >&2
    echo "       The checkout is probably not at the pinned commit, or a local edit conflicts with the patch." >&2
    # Print the refusing hunk: a silent "Skipped patch" once dropped 0003-0006 without anyone noticing.
    git -C "$upstream" apply --check -v "$patch" 2>&1 | sed 's/^/       /' >&2 || true
    exit 1
  fi
  git -C "$upstream" apply "$patch"
  echo "applied: $name"
  applied=$((applied + 1))
done

echo "== patched tree =="
git -C "$upstream" status --short
echo "$applied patch(es) applied this run, ${#patches[@]} in the set"
