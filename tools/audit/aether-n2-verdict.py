#!/usr/bin/env python3
"""Read-only verdict: can Aether's N2System runtime open a given N2System game folder?

It re-implements, from the sources rather than from memory:

  * Aether's N2System detection rule (bridge/game_detection + n2system_probe.h):
      - aether-n2system.json                                 -> n2system
      - nss.npa AND system.npa, both NPA v1 ("NPA\\x01\\0\\0\\0") -> n2system
      - script.pak AND system.pak, both PAK v3 (u32@0==3, u32@0x104==100)
        AND root sys[_cn].ini AND root game[_cn].ini         -> n2system
      - otherwise the directory falls through to the KiriKiri default
  * the NPA reader (NitroSharp NpaFile.cs): header, key, name de-obfuscation, entry bounds
  * the PAK v3 reader (LegacyPakReader.cs): magic 3 + u32@0x104 == 100 (PAK v2 -> unsupported)
  * the startup contract (Host.cs ReadProfile/PreparePackedScripts): startup script must exist as a
    file under <contentRoot>/<scriptRoot>/ after nss.npa extraction, and the compiler only accepts
    NSS syntax -- legacy NPS (<SYSTEM ...> tags) is translated ONLY on the PAK-v3 legacy install path.

Usage:
    py -3 tools/audit/aether-n2-verdict.py --game "F:\\download\\尘骸魔京"
    py -3 tools/audit/aether-n2-verdict.py --converted "D:\\Open-work\\build\\尘骸魔京"

Exit code: 0 when the folder satisfies N2System detection, 1 when it does not.
"""

from __future__ import annotations

import argparse
import os
import struct
import sys

NPA_MAGIC = b"NPA\x01\x00\x00\x00"


def read(path, n=None):
    with open(path, "rb") as handle:
        return handle.read() if n is None else handle.read(n)


def u32(buf, off):
    return struct.unpack_from("<I", buf, off)[0]


def is_npa(path):
    head = read(path, 7)
    return head == NPA_MAGIC


def is_legacy_pak(path):
    """LegacyPakReader: magic 3 and u32@0x104 == 100. PAK v2 (magic 2, GARbro variant) is NOT this."""
    if os.path.getsize(path) < 0x108:
        return False
    head = read(path, 0x108)
    return u32(head, 0) == 3 and u32(head, 0x104) == 100


def pak_version(path):
    return u32(read(path, 4), 0)


def npa_entries(path):
    """Parse an NPA archive exactly like NitroSharp's NpaFile.TryLoad."""
    data = read(path)
    if data[:7] != NPA_MAGIC:
        raise ValueError("not NPA v1")
    key1, key2 = struct.unpack_from("<II", data, 7)
    key = (key1 * key2) & 0xFFFFFFFF
    compression, encryption = data[15], data[16]
    count, folders, files = struct.unpack_from("<III", data, 17)
    index_size = u32(data, 37)
    header, payload = 41, 41 + index_size
    if count != folders + files:
        raise ValueError("count != folders + files")
    if payload > len(data) or count > index_size // 21:
        raise ValueError("directory bounds")

    def byte_sum(value):
        return sum((value >> (8 * i)) & 0xFF for i in range(4))

    pos, entries = header, []
    for i in range(count):
        length = u32(data, pos)
        pos += 4
        raw = bytearray(data[pos:pos + length])
        pos += length
        for c in range(len(raw)):
            raw[c] = (raw[c] + 252 * c - byte_sum(key) - byte_sum(i)) & 0xFF
        kind = data[pos]
        pos += 1
        pos += 4
        offset, stored, size = struct.unpack_from("<III", data, pos)
        pos += 12
        if kind == 1:
            continue
        if kind != 2 or payload + offset + stored > len(data):
            raise ValueError("entry kind/bounds")
        entries.append({"name": raw.decode("cp932", "replace"),
                        "offset": payload + offset, "stored": stored, "size": size})
    if pos != payload:
        raise ValueError("directory length mismatch")
    return {"compression": compression, "encryption": encryption,
            "count": count, "entries": entries, "data": data}


def legacy_nps(name, blob):
    """Legacy NPS scripts are angle-bracket tag streams such as <SYSTEM CMD=...>/<A HREF=...>."""
    head = blob[:512]
    return any(tag in head for tag in (b"<INCLUDE", b"<SYSTEM", b"<BGM", b"<A ", b"<MARKER",
                                       b"<WIPE", b"<CLEAR", b"<CHOICE", b"<BOX", b"<WAIT"))


def main() -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("--game", help="original game folder (PAK v2 era)")
    ap.add_argument("--converted", help="folder holding the converted .npa set")
    args = ap.parse_args()
    if not args.game and not args.converted:
        ap.error("give --game and/or --converted")

    detected = []
    for label, folder in (("original", args.game), ("converted", args.converted)):
        if not folder:
            continue
        if not os.path.isdir(folder):
            print("%-10s %s  MISSING" % (label, folder))
            continue
        names = {n.lower() for n in os.listdir(folder) if os.path.isfile(os.path.join(folder, n))}
        print("== %s: %s (%d files)" % (label, folder, len(names)))
        if "aether-n2system.json" in names:
            detected.append("%s: aether-n2system.json" % label)
        if "nss.npa" in names and "system.npa" in names:
            both = is_npa(os.path.join(folder, "nss.npa")) and is_npa(os.path.join(folder, "system.npa"))
            print("   nss.npa+system.npa   NPA v1 both=%s -> %s"
                  % (both, "n2system" if both else "no marker"))
            if both:
                detected.append("%s: nss.npa+system.npa (NPA v1)" % label)
        if "script.pak" in names and "system.pak" in names:
            version = pak_version(os.path.join(folder, "script.pak"))
            v3 = is_legacy_pak(os.path.join(folder, "script.pak")) and is_legacy_pak(os.path.join(folder, "system.pak"))
            ini = ({"sys.ini", "sys_cn.ini"} & names) and ({"game.ini", "game_cn.ini"} & names)
            print("   script.pak+system.pak version=%d legacyPakV3=%s rootIni=%s"
                  % (version, v3, bool(ini)))
            if v3 and ini:
                detected.append("%s: PAK v3 pair + root ini" % label)
            elif version == 2:
                print("      note: PAK v2 is what GARbro calls version 2; NitroSharp's LegacyPakReader")
                print("            requires version 3 (u32@0==3, u32@0x104==100) -> never loadable as-is")
        for name in sorted(names):
            if not name.endswith(".npa"):
                continue
            try:
                info = npa_entries(os.path.join(folder, name))
            except Exception as error:  # noqa: BLE001 - report anything
                print("   %-12s NPA parse FAILED: %s" % (name, error))
                continue
            scripts = [e for e in info["entries"] if e["name"].lower().endswith((".nps", ".nss"))]
            samples = 0
            legacy = 0
            for entry in scripts[:20]:
                blob = info["data"][entry["offset"]:entry["offset"] + min(entry["stored"], 64)]
                samples += 1
                legacy += 1 if legacy_nps(entry["name"], blob) else 0
            ext = sorted({os.path.splitext(e["name"])[1].lower() for e in info["entries"]})
            print("   %-12s %4d entries  compression=%d encryption=%d  ext=%s"
                  % (name, info["count"], info["compression"], info["encryption"], ",".join(ext) or "-"))
            if scripts:
                print("      scripts=%d  sampled=%d  legacyNPS-Tags=%d"
                      % (len(scripts), samples, legacy))

    print()
    if detected:
        print("DETECTION: n2system via " + "; ".join(detected))
        print("RUNTIME  : startup script must exist as <contentRoot>/<scriptRoot>/<startupScript> after")
        print("           nss.npa extraction, and the compiler accepts NSS only -- legacy NPS is")
        print("           translated only by LegacyNpsInstall (PAK v3 path).")
        return 0
    print("DETECTION: no N2System marker -> falls through to the KiriKiri default (game_detection.cpp:580)")
    return 1


if __name__ == "__main__":
    raise SystemExit(main())
