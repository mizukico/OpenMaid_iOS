#!/usr/bin/env python3
"""Print the link manifest of a shipped FFmpeg iOS distribution.

    native/ios/link-manifest.py --lib-dir <extracted>/ome-ffmpeg/lib [--json out.json]

The numbers a shell needs in order to link the ome_movie shim statically: which archives exist,
how many C symbols each exports, which FFmpeg symbols the shim actually references, which codecs
are really registered (not merely present as objects), and whether every object really is an
arm64 iPhoneOS object at the pinned deployment target.

It fails (exit 1) instead of printing a manifest when an invariant breaks, so a release pipeline
can use it as a gate. Requires llvm-nm, llvm-ar and llvm-objdump on PATH (LLVM_BIN overrides).
"""

import argparse
import json
import os
import re
import shutil
import subprocess
import sys
import tempfile

FFMPEG_LIBS = [
    "libavformat.a",
    "libavcodec.a",
    "libavutil.a",
    "libswscale.a",
    "libswresample.a",
]
SHIM = "libome_movie_ffmpeg.a"
ABI_SYMBOLS = [
    "ome_movie_abi_version",
    "ome_movie_open",
    "ome_movie_seek",
    "ome_movie_decode_video",
    "ome_movie_decode_audio",
    "ome_movie_close",
    "ome_movie_last_error",
    "ome_sound_decode",
    "ome_sound_free",
]
# Components that share an object file with an enabled component are defined but not registered;
# the registration lists below are the only trustworthy statement of what a caller can open.
COMPONENT_LISTS = {
    "decoder": ("libavcodec.a", "allcodecs.o"),
    "encoder": ("libavcodec.a", "allcodecs.o"),
    "demuxer": ("libavformat.a", "allformats.o"),
    "parser": ("libavcodec.a", "parsers.o"),
}
# Anything here in a shipped archive means the LGPL-only promise is broken (x264/x265/xvid,
# OpenSSL/GnuTLS, libpostproc, external codec libraries).
GPL_MARKERS = re.compile(
    r"x264|x265|xvid|libvpx|vidstab|frei0r|openssl|gnutls|postproc|fdk|lame|davs2|uavs3d|rav1e|svt_av1|libaom"
)


class ToolError(RuntimeError):
    pass


def llvm_tool(name):
    override = os.environ.get("LLVM_BIN")
    if override:
        path = shutil.which(name, path=override)
        if path:
            return path
    path = shutil.which(name)
    if not path:
        raise ToolError(f"{name} not found; install LLVM or set LLVM_BIN")
    return path


def run(*args):
    result = subprocess.run(args, capture_output=True, text=True)
    if result.returncode != 0:
        raise ToolError(f"{' '.join(args)} failed: {result.stderr.strip()[:400]}")
    return result.stdout


def defined_symbols(archive):
    """{symbol: set(types)} for global defined symbols, 'member:' headers stripped."""
    symbols = {}
    for line in run(llvm_tool("llvm-nm"), "-g", "--defined-only", archive).splitlines():
        match = re.match(r"^[0-9a-fA-F]*\s*([A-Za-z?])\s+(\S+)$", line.strip())
        if match:
            symbols.setdefault(match.group(2).lstrip("_"), set()).add(match.group(1))
    return symbols


def undefined_symbols(archive):
    return {
        line.strip().lstrip("_")
        for line in run(llvm_tool("llvm-nm"), "-u", archive).splitlines()
        if line.strip() and not line.strip().endswith(":")
    }


def archive_members(archive):
    return [m for m in run(llvm_tool("llvm-ar"), "t", archive).split() if m]


def registered_components(lib_dir, kind):
    """ff_*_<kind> entries the codec/demuxer/parser list actually points at."""
    archive, member = COMPONENT_LISTS[kind]
    with tempfile.TemporaryDirectory() as tmp:
        subprocess.run(
            [llvm_tool("llvm-ar"), "x", os.path.join(lib_dir, archive), member],
            cwd=tmp,
            check=True,
        )
        obj = os.path.join(tmp, member)
        out = run(llvm_tool("llvm-objdump"), "-r", obj)
    names = set()
    for line in out.splitlines():
        if "ARM64_RELOC_UNSIGNED" in line or "X86_64_RELOC_UNSIGNED" in line:
            tail = line.split()[-1].lstrip("_")
            if re.fullmatch(r"ff_.+_(%s)" % kind, tail):
                names.add(tail)
    return sorted(names)


def macho_platform_problems(lib_dir, archive):
    """Return descriptions of objects that are not iOS arm64 at the pinned minimum."""
    problems = []
    with tempfile.TemporaryDirectory() as tmp:
        subprocess.run(
            [llvm_tool("llvm-ar"), "x", os.path.join(lib_dir, archive)],
            cwd=tmp,
            check=True,
        )
        for name in sorted(os.listdir(tmp)):
            if not name.endswith(".o"):
                continue
            try:
                out = run(
                    llvm_tool("llvm-objdump"),
                    "--macho",
                    "--private-headers",
                    os.path.join(tmp, name),
                )
            except ToolError as exc:
                problems.append(f"{archive}:{name}: unreadable ({exc})")
                continue
            if "platform ios" not in out:
                problems.append(f"{archive}:{name}: not an iPhoneOS object")
            elif "minos 27.0" not in out:
                problems.append(f"{archive}:{name}: deployment target is not 27.0")
    return problems


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--lib-dir", required=True)
    parser.add_argument("--json", help="also write the manifest as JSON to this path")
    args = parser.parse_args()

    lib_dir = os.path.abspath(args.lib_dir)
    manifest = {"lib_dir": lib_dir, "archives": {}, "abi": {}, "components": {}, "checks": {}}
    failures = []

    for lib in FFMPEG_LIBS:
        path = os.path.join(lib_dir, lib)
        if not os.path.exists(path):
            failures.append(f"missing {lib}")
            continue
        defined = defined_symbols(path)
        manifest["archives"][lib] = {
            "bytes": os.path.getsize(path),
            "members": len(archive_members(path)),
            "exported": len(defined),
        }
    shim_path = os.path.join(lib_dir, SHIM)
    if not os.path.exists(shim_path):
        failures.append(f"missing {SHIM}")
        shim_exports, shim_undefined, all_defined = set(), set(), set()
    else:
        shim_exports = set(defined_symbols(shim_path))
        shim_undefined = undefined_symbols(shim_path)
        all_defined = set()
        for lib in FFMPEG_LIBS:
            all_defined |= set(defined_symbols(os.path.join(lib_dir, lib)))

    ffmpeg_undefined = sorted(
        s for s in shim_undefined if re.match(r"^(av|avcodec|avformat|avio|avutil|sws|swr)_", s)
    )
    libc_undefined = sorted(s for s in shim_undefined if s not in ffmpeg_undefined)
    unresolved = sorted(s for s in ffmpeg_undefined if s not in all_defined)

    manifest["abi"] = {
        "exports": sorted(shim_exports),
        "undefined_total": len(shim_undefined),
        "undefined_ffmpeg": ffmpeg_undefined,
        "undefined_libc": libc_undefined,
        "unresolved": unresolved,
    }
    missing_abi = sorted(set(ABI_SYMBOLS) - shim_exports)
    if missing_abi:
        failures.append(f"ABI symbols missing from {SHIM}: {missing_abi}")
    if unresolved:
        failures.append(f"FFmpeg symbols the shim needs are unresolved: {unresolved}")

    for kind in COMPONENT_LISTS:
        try:
            components = registered_components(lib_dir, kind)
        except ToolError as exc:
            failures.append(f"cannot read the {kind} list: {exc}")
            components = []
        manifest["components"][kind] = components

    gpl_hits = sorted(
        sym
        for lib in FFMPEG_LIBS
        for sym in defined_symbols(os.path.join(lib_dir, lib))
        if GPL_MARKERS.search(sym.lower())
    )
    manifest["checks"]["gpl_marker_symbols"] = gpl_hits
    if gpl_hits:
        failures.append(f"GPL/nonfree component symbols present: {gpl_hits[:10]}")

    platform_problems = []
    for lib in FFMPEG_LIBS:
        if os.path.exists(os.path.join(lib_dir, lib)):
            platform_problems += macho_platform_problems(lib_dir, lib)
    manifest["checks"]["platform_problems"] = platform_problems
    if platform_problems:
        failures.append(f"Mach-O platform problems: {platform_problems[:5]}")

    manifest["checks"]["failures"] = failures

    print("== archives")
    total_bytes = total_exported = 0
    for lib, info in manifest["archives"].items():
        print(
            "{lib}: bytes={bytes} members={members} exported={exported}".format(lib=lib, **info)
        )
        total_bytes += info["bytes"]
        total_exported += info["exported"]
    print(f"total: bytes={total_bytes} exported={total_exported}")

    print("== shim")
    print(f"{SHIM}: exports={len(shim_exports)} undefined={len(shim_undefined)}")
    for name in ABI_SYMBOLS:
        print(f"  abi {name}: {'present' if name in shim_exports else 'MISSING'}")
    print(f"  undefined ffmpeg api: {len(ffmpeg_undefined)}")
    print(f"  undefined libc: {len(libc_undefined)} ({', '.join(libc_undefined)})")
    print(f"  unresolved ffmpeg api: {len(unresolved)}")

    print("== registered components")
    for kind in ("demuxer", "decoder", "parser", "encoder"):
        print(f"{kind} ({len(manifest['components'][kind])}): " + ", ".join(manifest["components"][kind]))

    print("== checks")
    print(f"gpl/nonfree marker symbols: {len(gpl_hits)}")
    print(f"macho platform problems: {len(platform_problems)}")
    print("result: " + ("OK" if not failures else "FAILED: " + "; ".join(failures)))

    if args.json:
        with open(args.json, "w", encoding="utf-8") as handle:
            json.dump(manifest, handle, indent=2, ensure_ascii=False)

    return 0 if not failures else 1


if __name__ == "__main__":
    sys.exit(main())
