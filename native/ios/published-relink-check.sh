#!/usr/bin/env bash
# Prove that the *published* FFmpeg tarball is linkable on iOS, not just the working copy that
# produced it. Downloads are not involved: pass the exact asset you shipped.
#
#   native/ios/published-relink-check.sh <tarball> <output-report>
#
# The report deliberately prints the lines the release gate greps for (see
# .github/workflows/ios-ffmpeg-link-manifest.yml), so the evidence a consumer reads is produced by
# the same run that made the decision. macOS only: it uses the iPhoneOS SDK from Xcode.
set -euo pipefail

tarball="${1:?usage: published-relink-check.sh <tarball> <output-report>}"
report="${2:?usage: published-relink-check.sh <tarball> <output-report>}"
[[ -f "$tarball" ]] || { echo "no such tarball: $tarball" >&2; exit 1; }

cc="$(xcrun --sdk iphoneos --find clang)"
sdk_root="$(xcrun --sdk iphoneos --show-sdk-path)"
min_ios="${IPHONEOS_DEPLOYMENT_TARGET:-27.0}"
arch_flags=(-arch arm64 -miphoneos-version-min="$min_ios" -isysroot "$sdk_root")

work="$(mktemp -d)"
trap 'rm -rf -- "$work"' EXIT
mkdir -p "$work/shipped"
tar -xzf "$tarball" -C "$work/shipped"
lib="$work/shipped/ome-ffmpeg/lib"

: > "$report"
say() { printf '%s\n' "$*" | tee -a "$report"; }

# Every ABI export the shim promises, referenced by address: the linker must resolve all nine.
# Signatures follow upstream/native/ome_movie_ffmpeg/ome_movie.h (ABI 4); only the addresses are
# used here, so nothing is called.
cat > "$work/abi_probe.c" <<'C'
#include <stddef.h>
#include <stdint.h>

typedef struct ome_movie ome_movie;

extern uint32_t ome_movie_abi_version(void);
extern int32_t ome_movie_open(const uint8_t *, size_t, ome_movie **, void *, char *, size_t);
extern int32_t ome_movie_seek(ome_movie *, int64_t);
extern int32_t ome_movie_decode_video(ome_movie *, uint8_t *, size_t, int64_t *);
extern int32_t ome_movie_decode_audio(ome_movie *, float *, size_t, int32_t *, int64_t *);
extern void ome_movie_close(ome_movie *);
extern const char *ome_movie_last_error(const ome_movie *);
extern int32_t ome_sound_decode(const uint8_t *, size_t, int16_t **, void *, char *, size_t);
extern void ome_sound_free(int16_t *);

int main(void)
{
    const void *symbols[] = {
        (const void *)&ome_movie_abi_version, (const void *)&ome_movie_open,
        (const void *)&ome_movie_seek,        (const void *)&ome_movie_decode_video,
        (const void *)&ome_movie_decode_audio, (const void *)&ome_movie_close,
        (const void *)&ome_movie_last_error,  (const void *)&ome_sound_decode,
        (const void *)&ome_sound_free,
    };
    size_t referenced = 0;
    for (size_t i = 0; i < sizeof(symbols) / sizeof(symbols[0]); i++)
        if (symbols[i] != NULL) referenced++;
    return referenced == 9 ? 0 : 1;
}
C

"$cc" "${arch_flags[@]}" -O2 -o "$work/abi_probe" "$work/abi_probe.c" \
    -Wl,-force_load,"$lib/libome_movie_ffmpeg.a" \
    "$lib/libavformat.a" \
    "$lib/libavcodec.a" \
    "$lib/libswscale.a" \
    "$lib/libswresample.a" \
    "$lib/libavutil.a"
say "shipped: abi_probe linked against $(basename "$tarball") archives"

archs="$(lipo -info "$work/abi_probe")"
if [[ "$archs" != *arm64* ]]; then
    say "CHECK FAILED: abi_probe is not arm64"
    exit 1
fi
say "shipped binary: $archs"

dependencies="$(otool -L "$work/abi_probe" | tail -n +2 | awk '{ print $1 }')"
say "dynamic dependencies:"
printf '%s\n' "$dependencies" | tee -a "$report"
unexpected="$(printf '%s\n' "$dependencies" | grep -Ev '^/usr/lib/libSystem\.B\.dylib$' || true)"
if [[ -n "$unexpected" ]]; then
    say "CHECK FAILED: abi_probe depends on libraries beyond libSystem"
    exit 1
fi

unresolved="$(nm -uj "$work/abi_probe" 2>/dev/null | sed 's/^_//' | grep -E '^(av|sws|swr)_' || true)"
if [[ -n "$unresolved" ]]; then
    say "CHECK FAILED: unresolved FFmpeg symbols after link:"
    printf '%s\n' "$unresolved" | tee -a "$report"
    exit 1
fi
say "symbols: every av*/sws*/swr* reference resolved inside the executable"

say "shim exports:"
nm -gj "$lib/libome_movie_ffmpeg.a" 2>/dev/null \
    | sed 's/^_//' | grep -E '^ome_(movie|sound)' | sort -u | tee -a "$report"

say "relink: OK"
say "shipped relink: OK"
