#!/usr/bin/env python3
"""Local, runner-free verification of an OpenMaid iOS engine-shell .ipa.

Why this exists: an .ipa can be checked for what matters (bundle shape, device slice, the engine
library and its entry point, the audio and font policies) with nothing but Python's standard library.
That keeps the check on this Windows machine instead of on a macOS runner, and it makes the gate
runnable against any downloaded Release asset.

It parses Mach-O headers and symbol tables itself (no nm/otool/lipo needed), and it reads the bundle's
Info.plist with plistlib (binary plists included).

Checks are numbered and each one prints PASS/FAIL/WARN with the value it saw. Exit code is 0 only
when no check FAILed. WARN never fails the run - it marks something the policy allows but the release
notes should mention.

Usage:
    python tools/ios/verify-engine-shell.py <ipa> [--bundle org.openmaid.ome]
                                                 [--require-font] [--quiet]

This is the build side's gate. 移植运行时's tools/ios/verify-engine-shell.py (23 items, per #W90) is
meant to replace it; until that lands, these checks are the ones that actually run.
"""
from __future__ import annotations

import argparse
import plistlib
import struct
import sys
import zipfile

MH_MAGIC = 0xFEEDFACE
MH_MAGIC_64 = 0xFEEDFACF
FAT_MAGIC = 0xCAFEBABE
FAT_MAGIC_64 = 0xCAFEBABF

CPU_TYPE_ARM64 = 0x0100000C
CPU_TYPE_X86_64 = 0x01000007
MH_EXECUTE = 2
MH_DYLIB = 6
MH_DYLINKER = 7
MH_BUNDLE = 8

LC_SYMTAB = 0x2
LC_LOAD_DYLIB = 0xC
LC_LOAD_WEAK_DYLIB = 0x80000018
LC_REEXPORT_DYLIB = 0x8000001F
LC_BUILD_VERSION = 0x32
LC_VERSION_MIN_IPHONEOS = 0x25

# D-021 / 媒体 ABI 4: the nine entry points the shell needs from the movie/sound bridge.
ENGINE_ABI_SYMBOLS = [
    "_ome_movie_abi_version",
    "_ome_movie_open",
    "_ome_movie_seek",
    "_ome_movie_decode_video",
    "_ome_movie_decode_audio",
    "_ome_sound_decode",
    "_ome_sound_free",
    "_ome_movie_last_error",
    "_ome_movie_close",
]
ENGINE_ENTRY_SYMBOL = "_godotsharp_game_main_init"

MIN_IOS_MAJOR = 27

results: list[tuple[int, str, str]] = []


def check(index: int, name: str, ok: bool, detail: str, warn: bool = False) -> None:
    results.append((index, name, "WARN" if (warn and not ok) else ("PASS" if ok else "FAIL"), detail))


def read_macho(data: bytes) -> dict:
    """Header, segments' load commands and defined external symbols of a thin or fat Mach-O slice."""
    if len(data) < 4:
        raise ValueError("file shorter than a Mach-O magic")
    (magic,) = struct.unpack_from(">I", data, 0)
    if magic in (FAT_MAGIC, FAT_MAGIC_64):
        raise ValueError("fat binary: this checker expects a thin arm64 slice (a device build)")
    (magic_le,) = struct.unpack_from("<I", data, 0)
    if magic_le not in (MH_MAGIC, MH_MAGIC_64):
        raise ValueError("not a Mach-O file")
    is64 = magic_le == MH_MAGIC_64
    if is64:
        _, cputype, _, filetype, ncmds, _, _, _ = struct.unpack_from("<IIIIIIII", data, 0)
        offset = 32
    else:
        _, cputype, _, filetype, ncmds, _, _ = struct.unpack_from("<IIIIIII", data, 0)
        offset = 28

    dylibs: list[str] = []
    symbols: set[str] = set()
    minos: str = ""
    for _ in range(ncmds):
        cmd, cmdsize = struct.unpack_from("<II", data, offset)
        if cmd in (LC_LOAD_DYLIB, LC_LOAD_WEAK_DYLIB, LC_REEXPORT_DYLIB):
            (name_off,) = struct.unpack_from("<I", data, offset + 8)
            raw = data[offset + name_off: offset + cmdsize]
            dylibs.append(raw.split(b"\0", 1)[0].decode("utf-8", "replace"))
        elif cmd == LC_BUILD_VERSION:
            platform, minos_raw, _sdk = struct.unpack_from("<III", data, offset + 8)
            minos = f"{minos_raw >> 16}.{minos_raw & 0xFFFF}.0"
        elif cmd == LC_VERSION_MIN_IPHONEOS:
            version = struct.unpack_from("<I", data, offset + 8)[0]
            minos = f"{version >> 16}.{version & 0xFFFF}.0"
        elif cmd == LC_SYMTAB:
            symoff, nsyms, stroff, strsize = struct.unpack_from("<IIII", data, offset + 8)
            strtab = data[stroff: stroff + strsize]
            entry = 16 if is64 else 12
            for i in range(nsyms):
                base = symoff + i * entry
                if base + entry > len(data):
                    break
                n_strx, n_type = struct.unpack_from("<IB", data, base)
                external = bool(n_type & 0x01)
                kind = n_type & 0x0E
                if not external or kind == 0:      # undefined (N_UNDF) or not external
                    continue
                end = strtab.find(b"\0", n_strx)
                if n_strx < len(strtab) and end > n_strx:
                    symbols.add(strtab[n_strx:end].decode("utf-8", "replace"))
        offset += cmdsize

    return {
        "cputype": cputype,
        "filetype": filetype,
        "dylibs": dylibs,
        "symbols": symbols,
        "minos": minos,
    }


def main(argv: list[str]) -> int:
    parser = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    parser.add_argument("ipa")
    parser.add_argument("--bundle", default="org.openmaid.ome")
    parser.add_argument("--require-font", action="store_true",
                        help="require Resources/Fonts/AGE-EXTEND.TTF in the bundle")
    parser.add_argument("--quiet", action="store_true")
    args = parser.parse_args(argv)

    try:
        zf = zipfile.ZipFile(args.ipa)
    except Exception as exc:  # noqa: BLE001 - the report is the product here
        print(f"FAIL 01 ipa-readable: {exc}")
        return 1

    names = zf.namelist()
    check(1, "ipa is a readable zip", True, args.ipa)
    check(2, "zip has no corrupt member", zf.testzip() is None, "testzip")

    apps = sorted({n.split("/")[1] for n in names if n.startswith("Payload/") and n.count("/") >= 2})
    single = len(apps) == 1
    check(3, "Payload/<app>.app is unique", single, ", ".join(apps) or "none")
    if not single:
        report(args.quiet)
        return 1
    app = apps[0]
    root = f"Payload/{app}/"

    plist_name = root + "Info.plist"
    has_plist = plist_name in names
    check(4, "Info.plist present", has_plist, plist_name)
    info: dict = {}
    if has_plist:
        try:
            info = plistlib.loads(zf.read(plist_name))
            check(5, "Info.plist parses (binary or xml)", True, f"{len(info)} keys")
        except Exception as exc:  # noqa: BLE001
            check(5, "Info.plist parses (binary or xml)", False, str(exc))

    bundle_id = str(info.get("CFBundleIdentifier", ""))
    check(6, "CFBundleIdentifier matches", bundle_id == args.bundle, bundle_id or "missing")

    min_os = str(info.get("MinimumOSVersion", ""))
    try:
        min_major = int(min_os.split(".")[0])
    except ValueError:
        min_major = -1
    check(7, f"MinimumOSVersion >= iOS {MIN_IOS_MAJOR}", min_major >= MIN_IOS_MAJOR, min_os or "missing")

    check(8, "UIFileSharingEnabled", info.get("UIFileSharingEnabled") is True,
          repr(info.get("UIFileSharingEnabled")))
    check(9, "LSSupportsOpeningDocumentsInPlace", info.get("LSSupportsOpeningDocumentsInPlace") is True,
          repr(info.get("LSSupportsOpeningDocumentsInPlace")))

    # Font policy (#W71): the game font is registered at run time via CTFontManagerRegisterFontsForURL,
    # so a UIAppFonts array would mean someone took the plist route instead.
    check(10, "no UIAppFonts (runtime registration only)", "UIAppFonts" not in info,
          "present" if "UIAppFonts" in info else "absent")

    exe_name = root + app.replace(".app", "")
    has_exe = exe_name in names
    check(11, "app executable present", has_exe, exe_name)
    binary = b""
    if has_exe:
        binary = zf.read(exe_name)
    parsed = None
    if binary:
        try:
            parsed = read_macho(binary)
        except Exception as exc:  # noqa: BLE001
            check(12, "app executable is Mach-O 64", False, str(exc))
    if parsed:
        check(12, "app executable is Mach-O 64", True, f"{len(binary)} bytes")
        check(13, "app executable is arm64", parsed["cputype"] == CPU_TYPE_ARM64,
              hex(parsed["cputype"]))
        check(14, "app executable is MH_EXECUTE", parsed["filetype"] == MH_EXECUTE,
              str(parsed["filetype"]))
        check(15, "app deployment target >= iOS 27", parsed["minos"].startswith(f"{MIN_IOS_MAJOR}."),
              parsed["minos"] or "no LC_BUILD_VERSION")

    ome_name = root + "Frameworks/OME.framework/OME"
    has_ome = ome_name in names
    check(16, "engine library embedded (Frameworks/OME.framework/OME)", has_ome,
          f"{len(zf.read(ome_name))} bytes" if has_ome else ome_name)
    ome = None
    if has_ome:
        try:
            ome = read_macho(zf.read(ome_name))
        except Exception as exc:  # noqa: BLE001
            check(17, "engine library is an arm64 Mach-O dylib", False, str(exc))
    if ome:
        check(17, "engine library is an arm64 Mach-O dylib",
              ome["cputype"] == CPU_TYPE_ARM64 and ome["filetype"] == MH_DYLIB,
              f"cputype={hex(ome['cputype'])} filetype={ome['filetype']}")
        check(18, "engine exports its Godot entry point",
              ENGINE_ENTRY_SYMBOL in ome["symbols"],
              f"{ENGINE_ENTRY_SYMBOL} in {len(ome['symbols'])} symbols")
        missing = [s for s in ENGINE_ABI_SYMBOLS if s not in ome["symbols"]]
        check(19, "engine carries the 9 ABI-4 symbols", not missing,
              "all 9 present" if not missing else "missing: " + ", ".join(missing))
        bad = [d for d in ome["dylibs"] if "libdl" in d]
        check(20, "engine has no libdl dependency", not bad, ", ".join(bad) or "none")

    unexpected = sorted(
        n for n in names
        if n.startswith(root + "Frameworks/") and n.endswith(".dylib")
        and "/OME.framework/" not in n
    )
    check(21, "no third-party dylib beside OME", not unexpected, ", ".join(unexpected) or "none")

    fonts = [n for n in names
             if n.startswith(root) and n.lower().endswith((".ttf", ".otf", ".ttc"))]
    font_wanted = root + "Resources/Fonts/AGE-EXTEND.TTF"
    if args.require_font or fonts:
        check(22, "game font Resources/Fonts/AGE-EXTEND.TTF", font_wanted in fonts,
              ", ".join(fonts) or "absent")
    else:
        check(22, "game font Resources/Fonts/AGE-EXTEND.TTF", False,
              "absent (runner build carries no game data; inject it with local_repack.py)", warn=True)

    pck = [n for n in names if n.startswith(root) and n.endswith(".pck")]
    check(23, "pck present (or embedded in the executable)", bool(pck),
          ", ".join(pck) if pck else "embedded")

    zf.close()
    return report(args.quiet)


def report(quiet: bool) -> int:
    passes = sum(1 for r in results if r[2] == "PASS")
    warns = sum(1 for r in results if r[2] == "WARN")
    fails = sum(1 for r in results if r[2] == "FAIL")
    if not quiet:
        for index, name, verdict, detail in results:
            print(f"{verdict:4} {index:02d} {name}: {detail}")
    print(f"verify-engine-shell: {passes} PASS / {warns} WARN / {fails} FAIL of {len(results)} checks")
    return 0 if fails == 0 else 1


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
