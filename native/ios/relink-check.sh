#!/usr/bin/env bash
# Prove the LGPL relink promise with a real link: build a tiny iPhoneOS arm64 Mach-O that calls
# the shim's ABI, against this build's own object files plus the FFmpeg archives.
#
#   native/ios/relink-check.sh <relink-dir> <output-report>
#
# <relink-dir> is what build-ios.sh ships for third parties: our ome_movie.o, the shim archive and
# the five FFmpeg archives. A third party that swaps in a self-built FFmpeg repeats exactly this
# link, so a green run here means the shipped materials are sufficient to relink, not just present.
#
# macOS only.
set -euo pipefail

relink_dir="${1:?usage: relink-check.sh <relink-dir> <output-report>}"
report="${2:?usage: relink-check.sh <relink-dir> <output-report>}"

cc="$(xcrun --sdk iphoneos --find clang)"
sdk_root="$(xcrun --sdk iphoneos --show-sdk-path)"
min_ios="${IPHONEOS_DEPLOYMENT_TARGET:-$(xcrun --sdk iphoneos --show-sdk-version)}"
arch_flags=(-arch arm64 -miphoneos-version-min="$min_ios" -isysroot "$sdk_root")

work="$(mktemp -d)"
trap 'rm -rf -- "$work"' EXIT

cat > "$work/abi_probe.c" <<'C'
#include <stddef.h>
#include <stdint.h>

/* The two symbols a caller needs to prove resolution: the ABI query and the movie opener. */
extern uint32_t ome_movie_abi_version(void);
extern int32_t ome_movie_open(const uint8_t *bytes, size_t length, void **out_movie,
                              void *out_info, char *error_buffer, size_t error_buffer_size);

int main(void)
{
    if (ome_movie_abi_version() == 0) return 1;
    if (!ome_movie_open) return 2;
    return 0;
}
C

: > "$report"
say() { printf '%s\n' "$*" | tee -a "$report"; }

# Order matters: the shim first, then FFmpeg from format down to util. -force_load keeps the ABI
# objects in the shim archive even when nothing in a probe references them directly.
"$cc" "${arch_flags[@]}" -O2 -o "$work/abi_probe" "$work/abi_probe.c" \
    -Wl,-force_load,"$relink_dir/libome_movie_ffmpeg.a" \
    "$relink_dir/libavformat.a" \
    "$relink_dir/libavcodec.a" \
    "$relink_dir/libswscale.a" \
    "$relink_dir/libswresample.a" \
    "$relink_dir/libavutil.a"
say "link: abi_probe linked against $(basename "$relink_dir") archives"

# The result must be an arm64 Mach-O executable for iOS, with no dynamic dependency of its own.
archs="$(lipo -info "$work/abi_probe")"
say "binary: $archs"
case "$archs" in
    *arm64*) ;;
    *) say "CHECK FAILED: abi_probe is not arm64"; exit 1 ;;
esac

dependencies="$(otool -L "$work/abi_probe" | tail -n +2 | awk '{ print $1 }')"
say "dynamic dependencies:"
printf '%s\n' "$dependencies" | tee -a "$report"
unexpected="$(printf '%s\n' "$dependencies" | grep -Ev '^/usr/lib/libSystem\.B\.dylib$' || true)"
if [[ -n "$unexpected" ]]; then
    say "CHECK FAILED: abi_probe depends on libraries beyond libSystem"
    exit 1
fi

# Every FFmpeg symbol the shim needs must now be resolved in the executable.
unresolved="$(nm -uj "$work/abi_probe" 2>/dev/null | sed 's/^_//' | grep -E '^(av|sws|swr)_' || true)"
if [[ -n "$unresolved" ]]; then
    say "CHECK FAILED: unresolved FFmpeg symbols after link:"
    printf '%s\n' "$unresolved" | tee -a "$report"
    exit 1
fi
say "symbols: every av*/sws*/swr* reference resolved inside the executable"
say "relink: OK"
