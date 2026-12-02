#!/usr/bin/env bash
# Prove the LGPL relink promise with a real link: build a tiny iPhoneOS arm64 Mach-O that calls
# the shim's ABI, against this build's own object files plus the FFmpeg archives.
#
#   native/ios/relink-check.sh <relink-dir> <output-report> [shipped-tarball]
#
# <relink-dir> is what build-ios.sh ships for third parties: our ome_movie.o, the shim archive and
# the five FFmpeg archives. A third party that swaps in a self-built FFmpeg repeats exactly this
# link, so a green run here means the shipped materials are sufficient to relink, not just present.
#
# [shipped-tarball] is the release tarball itself. When given, the same link is repeated against the
# archives extracted from it, so the artifact a third party downloads is proven linkable rather
# than only the working copy that produced it. On failure the first Undefined symbols line is
# printed verbatim, which is the only form of that report a bug filer needs.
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

# The shim's public ABI, printed so a release note can state exactly what callers may rely on
# without anyone having to run nm by hand.
say "shim exports:"
nm -gj "$relink_dir/libome_movie_ffmpeg.a" 2>/dev/null \
    | sed 's/^_//' | grep -E '^ome_(movie|sound)' | sort -u | tee -a "$report"

# --- The same link against the published tarball -----------------------------------------------
# relink/ is a convenience copy that ships beside the tarball; what a third party downloads is the
# tarball. Linking against the extracted archives catches a packaging error that a green link
# against relink/ would hide (missing archive inside the tar, wrong inner path, truncated member).
shipped_archive="${3:-}"
if [[ -n "$shipped_archive" ]]; then
    mkdir -p "$work/shipped"
    tar -xzf "$shipped_archive" -C "$work/shipped"
    shipped_lib="$work/shipped/ome-ffmpeg/lib"
    if [[ ! -d "$shipped_lib" ]]; then
        say "CHECK FAILED: $(basename "$shipped_archive") does not contain ome-ffmpeg/lib"
        exit 1
    fi

    link_log="$work/shipped-link.log"
    if "$cc" "${arch_flags[@]}" -O2 -o "$work/shipped_probe" "$work/abi_probe.c" \
        -Wl,-force_load,"$shipped_lib/libome_movie_ffmpeg.a" \
        "$shipped_lib/libavformat.a" \
        "$shipped_lib/libavcodec.a" \
        "$shipped_lib/libswscale.a" \
        "$shipped_lib/libswresample.a" \
        "$shipped_lib/libavutil.a" 2>"$link_log"; then
        say "shipped: abi_probe linked against $(basename "$shipped_archive") archives"
        shipped_archs="$(lipo -info "$work/shipped_probe")"
        say "shipped binary: $shipped_archs"
        case "$shipped_archs" in
            *arm64*) ;;
            *) say "CHECK FAILED: shipped probe is not arm64"; exit 1 ;;
        esac
        say "shipped relink: OK"
    else
        say "CHECK FAILED: link against $(basename "$shipped_archive") failed"
        first_error="$(grep -m1 -A1 'Undefined symbols for architecture' "$link_log" | tr '\n' ' ' || true)"
        if [[ -n "$first_error" ]]; then
            say "first error: $first_error"
        else
            say "first error: $(head -n 3 "$link_log" | tr '\n' ' ')"
        fi
        head -n 20 "$link_log" | tee -a "$report"
        exit 1
    fi
fi
