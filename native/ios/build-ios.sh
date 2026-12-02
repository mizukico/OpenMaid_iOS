#!/usr/bin/env bash
# Cross-compile the minimal LGPL FFmpeg plus the ome_movie shim as iPhoneOS arm64 static libraries.
#
#   native/ios/build-ios.sh [ffmpeg-source-dir] [output-directory]
#
# With no arguments it runs bootstrap-ios.sh first and uses that tree. With no source argument but
# an existing build/ios-ffmpeg-work/ffmpeg-<version> tree, that tree is reused.
#
# Modelled on upstream native/ome_movie_ffmpeg/build-ffmpeg-sdk.sh: same manifest-driven configure
# line, same BUILD-CONFIG provenance, same hard target checks. The differences are the ones iOS
# forces: static archives instead of shared objects, iPhoneOS sysroot, no bitcode, and a shim that
# is linked into the app image instead of loaded by filename.
#
# macOS only. Written for bash 3.2 (the stock interpreter on macOS) as well as 5.x.
set -euo pipefail

script_dir="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd)"
repo_root="$(cd -- "$script_dir/../.." && pwd)"
manifest="$script_dir/dependency-ios-arm64.json"
source_argument="${1:-}"
output_directory="${2:-$repo_root/build/ios-ffmpeg-dist}"

if [[ "$(uname -s)" != "Darwin" ]]; then
    echo "this script needs macOS and Xcode; run it on the CI macOS runner" >&2
    exit 2
fi
for command in xcrun make tar shasum python3 ar lipo otool nm python3; do
    command -v "$command" >/dev/null 2>&1 || {
        echo "required command was not found: $command" >&2
        exit 1
    }
done

value() {
    python3 -c 'import json, sys
value = json.load(open(sys.argv[1], encoding="utf-8"))
for key in sys.argv[2:]: value = value[key]
print("\n".join(value) if isinstance(value, list) else value)' "$manifest" "$@"
}

# Read one JSON array into the named array variable (macOS bash has no mapfile).
load_array() {
    local __name="$1"
    shift
    local __values=()
    local __line=""
    while IFS= read -r __line; do
        [[ -n "$__line" ]] && __values+=("$__line")
    done < <(value "$@")
    if [[ ${#__values[@]} -eq 0 ]]; then
        eval "$__name=()"
    else
        eval "$__name=(\"\${__values[@]}\")"
    fi
}

version="$(value ffmpeg_version)"
license_file="$(value license_file)"
load_array common_flags common_configure_flags
load_array target_flags target_configure_flags
load_array demuxers phase1_components demuxer
load_array decoders phase1_components decoder
load_array parsers phase1_components parser

# --- 1. Source tree ----------------------------------------------------------------------------
if [[ -n "$source_argument" ]]; then
    source_tree="$source_argument"
elif [[ -d "$repo_root/build/ios-ffmpeg-work/ffmpeg-$version" ]]; then
    source_tree="$repo_root/build/ios-ffmpeg-work/ffmpeg-$version"
else
    source_tree="$("$script_dir/bootstrap-ios.sh")"
fi
[[ -f "$source_tree/configure" ]] || { echo "not an FFmpeg source tree: $source_tree" >&2; exit 1; }

# --- 2. Toolchain, recorded not assumed --------------------------------------------------------
# The project keeps one source of truth for the iOS toolchain: tools/ios/versions.lock.json. The
# deployment target and the minimum SDK come from there so this build cannot drift from the rest of
# CI; IPHONEOS_DEPLOYMENT_TARGET can still override the target for an experiment.
lock_file="$repo_root/tools/ios/versions.lock.json"
lock_value() {
    [[ -f "$lock_file" ]] || return 0
    python3 -c 'import json, sys
value = json.load(open(sys.argv[1], encoding="utf-8"))
for key in sys.argv[2:]: value = value[key]
print(value)' "$lock_file" "$@" 2>/dev/null || true
}

sdk_root="${IOS_SDK_ROOT:-$(xcrun --sdk iphoneos --show-sdk-path)}"
cc="$(xcrun --sdk iphoneos --find clang)"
xcode_version="$(xcodebuild -version | tr '\n' ' ' | sed 's/ *$//')"
clang_version="$("$cc" --version | head -n 1)"
sdk_version="$(xcrun --sdk iphoneos --show-sdk-version)"
locked_sdk="$(lock_value xcode minimumIosSdk)"
min_ios="${IPHONEOS_DEPLOYMENT_TARGET:-$(lock_value target iosDeploymentTarget)}"
min_ios="${min_ios:-$sdk_version}"
case "$min_ios" in
    [0-9]*.[0-9]*) ;;
    *)
        echo "deployment target is not a version: $min_ios" >&2
        exit 1
        ;;
esac

# The lock declares the SDK floor the whole project builds against. An older runner SDK would
# produce a library the app's Xcode target cannot link, so fail instead of building quietly.
if [[ -n "$locked_sdk" ]]; then
    newest="$(printf '%s\n%s\n' "$locked_sdk" "$sdk_version" | sort -V | tail -n 1)"
    if [[ "$newest" != "$sdk_version" ]]; then
        echo "runner SDK $sdk_version is older than the project's floor $locked_sdk (tools/ios/versions.lock.json)" >&2
        exit 1
    fi
fi
arch_flags=(-arch arm64 -miphoneos-version-min="$min_ios" -isysroot "$sdk_root")

shim_source="${SHIM_SOURCE:-$repo_root/upstream/native/ome_movie_ffmpeg/ome_movie.c}"
shim_header_dir="${SHIM_INCLUDE_DIR:-$repo_root/upstream/native/ome_movie_ffmpeg}"
[[ -f "$shim_source" ]] || { echo "shim source not found: $shim_source" >&2; exit 1; }

work_dir="$repo_root/build/ios-ffmpeg-work"
build_dir="$work_dir/build-arm64"
stage="$work_dir/stage"
install_root="$stage/ome-ffmpeg"
mkdir -p -- "$output_directory" "$build_dir"

# --- 3. Configure, build, install (static only) ------------------------------------------------
component_flags=(
    "--enable-demuxer=$(IFS=,; echo "${demuxers[*]}")"
    "--enable-decoder=$(IFS=,; echo "${decoders[*]}")"
    "--enable-parser=$(IFS=,; echo "${parsers[*]}")"
)
configure_line=(
    "$source_tree/configure"
    --prefix=/ome-ffmpeg
    "${common_flags[@]}"
    "${target_flags[@]}"
    "${component_flags[@]}"
    --cc="$cc"
    --sysroot="$sdk_root"
    --extra-cflags="${arch_flags[*]} -O2"
    --extra-ldflags="${arch_flags[*]}"
)
rm -rf -- "$stage"
mkdir -p -- "$install_root"
(
    cd -- "$build_dir"
    "${configure_line[@]}"
    make -j"$(sysctl -n hw.ncpu)"
    make install DESTDIR="$stage"
)

# --- 4. The shim as a static archive -----------------------------------------------------------
libraries=(avformat avcodec avutil swscale swresample)
shim_object="$build_dir/ome_movie.o"
"$cc" "${arch_flags[@]}" -O2 -fPIC -fvisibility=hidden \
    -I"$shim_header_dir" -I"$install_root/include" \
    -c "$shim_source" -o "$shim_object"
ar rcs "$install_root/lib/libome_movie_ffmpeg.a" "$shim_object"

# --- 5. Target checks -------------------------------------------------------------------------
problems=0
fail() { echo "CHECK FAILED: $*" >&2; problems=$((problems + 1)); }
report="$output_directory/VERIFICATION-ios-arm64.txt"
: > "$report"
say() { printf '%s\n' "$*" | tee -a "$report"; }

for library in "${libraries[@]}"; do
    archive="$install_root/lib/lib$library.a"
    if [[ ! -f "$archive" ]]; then
        fail "missing $archive"
        continue
    fi
    info="$(lipo -info "$archive")"
    say "lipo: lib$library.a -> $info"
    case "$info" in
        *"arm64"*) ;;
        *) fail "lib$library.a is not arm64: $info" ;;
    esac
    case "$info" in
        *"x86_64"* | *"i386"*) fail "lib$library.a carries a simulator slice: $info" ;;
    esac
done

# Object files carry the platform load command, which is the only proof an archive lacks.
# LC_BUILD_VERSION prints either the numeric platform (IOS is 2) or the name; older objects use
# LC_VERSION_MIN_IPHONEOS, which is unambiguous on its own.
platform_of() {
    local listing
    listing="$(otool -l "$1" 2>/dev/null || true)"
    if grep -q LC_BUILD_VERSION <<<"$listing"; then
        local raw
        raw="$(awk '/LC_BUILD_VERSION/{found=1} found && /platform/{print $2; exit}' <<<"$listing")"
        case "$raw" in
            2|IOS|ios) echo ios ;;
            1|MACOS|macos) echo macos ;;
            *) echo "unknown(${raw:-none})" ;;
        esac
    elif grep -q LC_VERSION_MIN_IPHONEOS <<<"$listing"; then
        echo ios
    elif grep -q LC_VERSION_MIN_MACOSX <<<"$listing"; then
        echo macos
    else
        echo absent
    fi
}

probe_dir="$build_dir/probe"
rm -rf -- "$probe_dir"
mkdir -p -- "$probe_dir"
# Extract the whole archive: FFmpeg's members store paths ("libavcodec/error_resilience.o"), so
# asking ar for one member by name is not portable. The first object found is representative.
( cd -- "$probe_dir" && ar x "$install_root/lib/libavcodec.a" )
first_object="$(find "$probe_dir" -type f -name '*.o' | head -n 1)"
ffmpeg_platform="$(platform_of "$first_object")"
if [[ "$ffmpeg_platform" == "ios" ]]; then
    say "platform: libavcodec objects -> ios ($(basename "$first_object"))"
else
    fail "libavcodec objects are not built for iOS (platform: $ffmpeg_platform)"
fi
shim_platform="$(platform_of "$shim_object")"
if [[ "$shim_platform" == "ios" ]]; then
    say "platform: ome_movie.o -> ios"
else
    fail "ome_movie.o is not built for iOS (platform: $shim_platform)"
fi

# The ABI the managed side demands: 9 exports in the shim archive. Mach-O prefixes C symbols with
# an underscore, and nm -gj prints names only, so strip exactly one leading underscore.
expected_exports=(
    ome_movie_abi_version ome_movie_open ome_movie_seek ome_movie_decode_video
    ome_movie_decode_audio ome_sound_decode ome_sound_free ome_movie_last_error ome_movie_close
)
exports="$(nm -gj "$install_root/lib/libome_movie_ffmpeg.a" 2>/dev/null | sed 's/^_//' | sort -u)"
export_count=0
for symbol in "${expected_exports[@]}"; do
    if grep -qx "$symbol" <<<"$exports"; then
        export_count=$((export_count + 1))
    else
        fail "libome_movie_ffmpeg.a does not export $symbol"
    fi
done
say "exports: $export_count/${#expected_exports[@]} ABI symbols present in libome_movie_ffmpeg.a"

# Undefined symbols must stay inside the FFmpeg set plus libc; anything else would become a link
# dependency the app has to satisfy on a platform that cannot link extra shared libraries.
undefined="$(nm -uj "$shim_object" 2>/dev/null | sed 's/^_//' | sort -u)"
outside="$(grep -Ev '^(av|sws|swr)_' <<<"$undefined" | grep -Ev '^(memcpy|memset|malloc|free|realloc|strlen|strcmp|strncmp|snprintf|vsnprintf|printf|abort|error)$' || true)"
if [[ -n "$outside" ]]; then
    say "undefined symbols resolved at final link:"
    printf '%s\n' "$outside" | tee -a "$report"
else
    say "undefined symbols: only FFmpeg and libSystem (resolved at the app's final link)"
fi

# --- 6. Provenance, size report, archive -------------------------------------------------------
cp -- "$source_tree/$license_file" "$install_root/FFmpeg-LICENSE.txt"
build_config="$output_directory/BUILD-CONFIG-ios-arm64.txt"
{
    echo "FFmpeg $version - Open Maid Engine iOS minimal LGPL build (ios-arm64, static)"
    echo
    echo "Source: $(value source_url)"
    echo "Source SHA-256: $(value source_sha256) ($(value source_size) bytes)"
    echo "Source changes: none. The release tarball is built unmodified."
    echo "License: LGPL version 2.1 or later ($license_file, shipped here as FFmpeg-LICENSE.txt);"
    echo "         GPL, nonfree, and version-3 components are disabled in the configure line."
    echo
    echo "Configure line:"
    printf '  %s\n' "${configure_line[*]}"
    echo
    echo "Compiler: $clang_version"
    echo "Xcode: $xcode_version"
    echo "iOS SDK: $sdk_root (version $sdk_version)"
    echo "Project SDK floor: ${locked_sdk:-none declared} (tools/ios/versions.lock.json)"
    echo "Deployment target: $min_ios"
    echo "Bitcode: none (-fembed-bitcode is not passed)"
    echo "Build date: $(date -u +%Y-%m-%dT%H:%M:%SZ)"
} > "$build_config"

{
    echo
    echo "Library sizes (bytes):"
    total=0
    for archive in "$install_root"/lib/lib*.a; do
        size="$(wc -c < "$archive" | tr -d ' ')"
        total=$((total + size))
        printf '  %-26s %s\n' "$(basename "$archive")" "$size"
    done
    printf '  %-26s %s\n' "total" "$total"
} > "$build_dir/sizes.txt"
cat "$build_dir/sizes.txt"
cat "$build_dir/sizes.txt" >> "$report"

if [[ "$problems" -gt 0 ]]; then
    echo "$problems target check(s) failed; nothing was packaged" >&2
    exit 1
fi

# --- 7. LGPL relink materials -----------------------------------------------------------------
# NOTICE promises that a third party can swap in their own FFmpeg and relink. That promise is only
# real if the shipped set is complete and a link against it actually succeeds, so both happen here.
relink_dir="$output_directory/relink"
rm -rf -- "$relink_dir"
mkdir -p -- "$relink_dir"
cp -- "$install_root"/lib/*.a "$relink_dir/"
cp -- "$shim_object" "$relink_dir/ome_movie.o"
printf '%s\n' "${configure_line[*]}" > "$relink_dir/configure-line.txt"
cat > "$relink_dir/LINK.txt" <<'LINK'
Open Maid iOS - FFmpeg relink materials
=======================================

Contents: this project's ome_movie shim (ome_movie.o and libome_movie_ffmpeg.a), the five FFmpeg
static archives this build produced, and the exact configure line.

To relink with your own FFmpeg build:
  1. Build FFmpeg 8.1.3 (or a later LGPL-compatible release) for arm64-apple-ios with the flags in
     configure-line.txt. Keep the same ABI: libome_movie_ffmpeg.a expects libavformat 62,
     libavcodec 62, libavutil 60, libswscale 9, libswresample 6.
  2. Replace the .a files of your choice in this directory.
  3. Link, shim first, then format, codec, scale, resample, util:

       clang -arch arm64 -miphoneos-version-min=<target> \
         -isysroot "$(xcrun --sdk iphoneos --show-sdk-path)" \
         -Wl,-force_load,libome_movie_ffmpeg.a \
         libavformat.a libavcodec.a libswscale.a libswresample.a libavutil.a

     In the app's Xcode target the same archives go into Link Binary With Libraries; no framework
     beyond libSystem is required (no zlib, bzip2, lzma or iconv).

native/ios/relink-check.sh in the repository performs exactly this link and fails if any FFmpeg
symbol stays unresolved, so the materials are verified rather than merely shipped.
LINK
# The tarball is built before the link check so the check links against exactly what ships: a green
# run then covers the published artifact, not only the working copy that produced it.
archive_name="ome-ios-ffmpeg-${version}-arm64-lgpl-static.tar.gz"
tar -czf "$output_directory/$archive_name" -C "$stage" ome-ffmpeg
( cd -- "$output_directory" && shasum -a 256 "$archive_name" > "$archive_name.sha256" )

bash "$script_dir/relink-check.sh" "$relink_dir" "$output_directory/RELINK-CHECK.txt" \
    "$output_directory/$archive_name"
echo "OK: $relink_dir"
echo "OK: $output_directory/RELINK-CHECK.txt"

# --- 8. Artifact manifest ---------------------------------------------------------------------
# One machine-readable list of everything this run produced, with its hash, so a release job can
# attach and verify the identical set without rebuilding, and so the LGPL relink materials can be
# checked as a set rather than discovered by hand.
manifest_file="$output_directory/ARTIFACTS.txt"
{
    echo "Open Maid iOS - FFmpeg ios-arm64 artifacts ($(date -u +%Y-%m-%dT%H:%M:%SZ))"
    echo "ffmpeg: $version (LGPL-2.1-or-later, source sha256 $(value source_sha256))"
    echo "toolchain: $xcode_version / SDK $sdk_version / deployment target $min_ios"
    echo "ships: static libraries, provenance (BUILD-CONFIG, VERIFICATION), LGPL relink materials (relink/), RELINK-CHECK"
    echo
    printf '%-64s %12s  %s\n' sha256 bytes file
    ( cd -- "$output_directory" && find . -type f ! -name ARTIFACTS.txt -print | LC_ALL=C sort | while IFS= read -r entry; do
        printf '%-64s %12s  %s\n' \
            "$(shasum -a 256 "$entry" | awk '{ print $1 }')" \
            "$(wc -c < "$entry" | tr -d ' ')" \
            "${entry#./}"
    done )
} > "$manifest_file"
cat "$manifest_file"

echo "OK: $output_directory/$archive_name"
echo "OK: $build_config"
echo "OK: $report"
echo "OK: $manifest_file"
