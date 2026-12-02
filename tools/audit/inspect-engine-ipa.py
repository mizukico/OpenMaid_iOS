#!/usr/bin/env python3
"""Independent look inside a released engine-shell IPA: hashes, Mach-O facts, plist policy.

Nothing here trusts the release notes: the IPA is opened as a zip, the engine binary is hashed
against the build-info it ships with, the Mach-O export table is parsed (dyld export trie, which
is where a stripped arm64 dylib keeps its exports), and the four policy facts a device run cares
about are read off Info.plist / the pck.

    py -3 tools/audit/inspect-engine-ipa.py --ipa OpenMaid-release.ipa --build-info build-info.json

Prints one PASS/FAIL line per fact. Read-only; the extracted copy goes to --dir.
"""

from __future__ import annotations

import argparse
import hashlib
import json
import plistlib
import struct
import sys
import zipfile
from pathlib import Path

EXPECTED_EXPORTS = ["_godotsharp_game_main_init"]
ABI4_EXPORTS = ["_ome_movie_abi_version", "_ome_movie_close", "_ome_movie_decode_audio",
                "_ome_movie_decode_video", "_ome_movie_last_error", "_ome_movie_open",
                "_ome_movie_seek", "_ome_sound_decode", "_ome_sound_free"]


def sha256_of(path: Path) -> str:
    h = hashlib.sha256()
    with open(path, "rb") as fh:
        for chunk in iter(lambda: fh.read(1 << 20), b""):
            h.update(chunk)
    return h.hexdigest()


def uleb(data: bytes, off: int):
    value = 0
    shift = 0
    while True:
        byte = data[off]
        off += 1
        value |= (byte & 0x7F) << shift
        if not byte & 0x80:
            return value, off
        shift += 7


def export_trie(data: bytes, off: int, size: int):
    names = []

    def walk(node, prefix):
        p = off + node
        terminal, p = uleb(data, p)
        if terminal:
            q = p
            flags, q = uleb(data, q)
            if flags & 0x08:          # EXPORT_SYMBOL_FLAGS_REEXPORT
                _ordinal, q = uleb(data, q)
                _import, q = uleb(data, q)
            else:
                address, q = uleb(data, q)
                names.append((prefix, address))
            p += terminal
        if p >= off + size:
            return
        count = data[p]
        p += 1
        for _ in range(count):
            end = data.index(b"\x00", p)
            edge = data[p:end].decode("utf-8", "replace")
            p = end + 1
            child, p = uleb(data, p)
            walk(child, prefix + edge)

    walk(0, "")
    return names


def macho_facts(data: bytes):
    magic = struct.unpack_from("<I", data, 0)[0]
    if magic != 0xFEEDFACF:
        return {"error": "not a 64-bit little-endian Mach-O"}
    cputype, cpusubtype, filetype, ncmds, _size, _flags = struct.unpack_from("<iIIIII", data, 4)
    dylibs, export_ranges = [], []
    off = 32
    for _ in range(ncmds):
        cmd, cmdsize = struct.unpack_from("<II", data, off)
        if cmd in (0xC, 0x8000001F, 0x80000018, 0x80000023):
            name_off = struct.unpack_from("<I", data, off + 8)[0]
            dylibs.append(data[off + name_off:off + cmdsize].split(b"\x00", 1)[0].decode("utf-8", "replace"))
        elif cmd == 0x80000022:  # LC_DYLD_INFO_ONLY
            fields = struct.unpack_from("<10I", data, off + 8)
            export_ranges.append((fields[8], fields[9]))
        elif cmd == 0x80000033:  # LC_DYLD_EXPORTS_TRIE
            export_ranges.append(struct.unpack_from("<II", data, off + 8))
        off += cmdsize
    exports = []
    for start, size in export_ranges:
        exports.extend(export_trie(data, start, size))
    return {"filetype": filetype, "cputype": cputype, "dylibs": dylibs,
            "exports": sorted(set(exports), key=lambda item: item[1])}


def main() -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("--ipa", required=True)
    ap.add_argument("--build-info", default=None)
    ap.add_argument("--dir", default=None)
    args = ap.parse_args()

    ipa = Path(args.ipa)
    out = Path(args.dir or (ipa.parent / (ipa.stem + "-inspect")))
    out.mkdir(parents=True, exist_ok=True)

    rows = []

    def check(name, ok, detail):
        rows.append((name, bool(ok), detail))
        print("%-4s %-46s %s" % ("PASS" if ok else "FAIL", name, detail))

    with zipfile.ZipFile(ipa) as zf:
        names = [n.filename for n in zf.infolist()]
        app = next((n for n in names if n.endswith(".app/")), None)
        if not app:
            print("FAIL no .app in the IPA")
            return 2
        ome_name = app + "Frameworks/OME.framework/OME"
        check("OME.framework/OME present", ome_name in names, ome_name if ome_name in names else "missing")
        engine = out / "OME"
        main = out / "OpenMaid"
        engine.write_bytes(zf.read(ome_name))
        check("app executable present", (app + "OpenMaid") in names, app + "OpenMaid")
        main.write_bytes(zf.read(app + "OpenMaid"))
        plist = plistlib.loads(zf.read(app + "Info.plist"))
        fw_plist = plistlib.loads(zf.read(app + "Frameworks/OME.framework/Info.plist"))
        names_all = names

    engine_sha = sha256_of(engine)
    engine_bytes = engine.stat().st_size
    if args.build_info:
        info = json.loads(Path(args.build_info).read_text(encoding="utf-8"))
        check("OME bytes == build-info engineLibraryBytes",
              engine_bytes == info.get("engineLibraryBytes"),
              "%d vs %s" % (engine_bytes, info.get("engineLibraryBytes")))
        check("OME sha256 == build-info engineEmbeddedSha256",
              engine_sha == info.get("engineEmbeddedSha256"),
              "%s… vs %s…" % (engine_sha[:16], str(info.get("engineEmbeddedSha256"))[:16]))
        check("app exe sha256 == build-info appExecutableSha256",
              sha256_of(main) == info.get("appExecutableSha256"),
              "%s…" % sha256_of(main)[:16])
    print("     OME sha256 = %s (%d bytes)" % (engine_sha, engine_bytes))

    facts = macho_facts(engine.read_bytes())
    if "error" in facts:
        print("FAIL Mach-O:", facts["error"])
        return 2
    check("Mach-O filetype MH_DYLIB", facts["filetype"] == 6, str(facts["filetype"]))
    check("Mach-O cputype arm64", facts["cputype"] == 0x0100000C, hex(facts["cputype"]))
    exported = [n for n, _a in facts["exports"]]
    for want in EXPECTED_EXPORTS:
        hit = [hex(a) for n, a in facts["exports"] if n == want]
        check("exports %s" % want, want in exported, "%s %s" % (want in exported, hit))
    present = [a for a in ABI4_EXPORTS if a in exported]
    check("exports 9 ABI-4 media symbols", len(present) == 9, "%d/9 %s" % (len(present), present or ""))
    check("deps no libdl", not any("libdl" in d for d in facts["dylibs"]), str(facts["dylibs"]))
    third = [d for d in facts["dylibs"] if not (d.startswith("/usr/lib/") or d.startswith("/System/Library/"))]
    check("deps system only", not third, "third-party: %s" % third)

    check("unsigned: no _CodeSignature", not any("_CodeSignature" in n for n in names_all), "")
    check("unsigned: no mobileprovision", not any("mobileprovision" in n for n in names_all), "")
    check("Info.plist MinimumOSVersion", plist.get("MinimumOSVersion") == "27.0", repr(plist.get("MinimumOSVersion")))
    check("Info.plist DTSDKName", plist.get("DTSDKName") == "iphoneos27.1", repr(plist.get("DTSDKName")))
    check("Info.plist no UIBackgroundModes", "UIBackgroundModes" not in plist, repr(plist.get("UIBackgroundModes")))
    check("Info.plist no UIAppFonts", "UIAppFonts" not in plist, repr(plist.get("UIAppFonts")))
    fonts = [n for n in names_all if "/Resources/Fonts/" in n or n.lower().endswith((".ttf", ".otf", ".ttc"))]
    check("no fonts shipped", not fonts, str(fonts))

    failed = [r for r in rows if not r[1]]
    print("\nchecks=%d pass=%d fail=%d" % (len(rows), len(rows) - len(failed), len(failed)))
    print("RESULT: %s" % ("PASS" if not failed else "FAIL"))
    return 0 if not failed else 1


if __name__ == "__main__":
    raise SystemExit(main())
