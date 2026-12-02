#!/usr/bin/env python3
"""Reads a Godot PCK's file table (GDPC) and answers "is this resource actually in the pack".

Godot 4.4+ / pack version 4 layout, as the v0.1.6-spike pack shows it:

    0x00  char     magic[4]        "GDPC"
    0x04  uint32   pack_version    4
    0x08  uint32   ver_major       engine that wrote the pack (4.7.0)
    0x0c  uint32   ver_minor
    0x10  uint32   ver_patch
    0x14  uint32   flags           1 = directory encrypted, 2 = offsets relative to file_base
    0x18  uint64   file_base       where the file data starts (0x70 = 112 here)
    0x20  uint32   dir_offset      where the file table starts (pack version 4 only)
    ...            reserved         zero-filled up to file_base
    file_base      byte[]          file data, each file aligned to 16 bytes
    dir_offset     uint32          file_count
                   record[]:       uint32 path_len; char path[path_len] padded to 4;
                                   uint64 offset; uint64 size; uint8 md5[16]; uint32 flags
                                   last entry ends exactly at the end of the file

`offset` is not a file position when flags has bit 1: the bytes of an entry live at
`file_base + offset`. Every entry carries the md5 of its bytes, so a parse can be proven instead of
trusted: this tool recomputes all of them and fails when one does not match.

    py -3 tools/audit/inspect-pck.py --pck OpenMaidSpike.pck
    py -3 tools/audit/inspect-pck.py --pck OpenMaidSpike.pck --find res://Main.tscn
    py -3 tools/audit/inspect-pck.py --pck OpenMaidSpike.pck --extract Main.tscn.remap --out remap.txt

Read-only.
"""

from __future__ import annotations

import argparse
import hashlib
import os
import struct
import sys

MAGIC = b"GDPC"
HEADER_SIZE = 112          # fixed for pack version 4: dir_offset ends at 0x24, reserved pads to 112
FLAG_DIR_ENCRYPTED = 1 << 0
FLAG_REL_FILEBASE = 1 << 1
FILE_ALIGNMENT = 16


class PckError(Exception):
    pass


def read_entries(path: str):
    with open(path, "rb") as fh:
        blob = fh.read()

    if blob[:4] != MAGIC:
        raise PckError("not a Godot pack: magic %r, expected %r" % (blob[:4], MAGIC))
    (pack_version, ver_major, ver_minor, ver_patch, flags) = struct.unpack_from("<5I", blob, 4)
    (file_base,) = struct.unpack_from("<Q", blob, 0x18)
    if pack_version != 4:
        raise PckError("pack_version %d is not the version-4 layout this tool reads" % pack_version)
    (dir_offset,) = struct.unpack_from("<I", blob, 0x20)
    reserved = blob[0x24:file_base]
    if any(reserved):
        raise PckError("reserved header bytes are not zero: %r" % reserved[:16])
    if flags & FLAG_DIR_ENCRYPTED:
        raise PckError("directory is encrypted (flags=%d); this tool does not decrypt" % flags)
    if dir_offset < file_base or dir_offset >= len(blob):
        raise PckError("dir_offset %d is outside the file (%d bytes)" % (dir_offset, len(blob)))

    entries = []
    pos = dir_offset
    (count,) = struct.unpack_from("<I", blob, pos)
    pos += 4
    for index in range(count):
        if pos + 4 > len(blob):
            raise PckError("record %d runs past the end of the file" % index)
        (path_len,) = struct.unpack_from("<I", blob, pos)
        pos += 4
        if path_len == 0 or path_len > 4096:
            raise PckError("record %d has an implausible path_len %d" % (index, path_len))
        raw = blob[pos:pos + path_len]
        pos += path_len
        pos += (-path_len) % 4
        (offset, size) = struct.unpack_from("<QQ", blob, pos)
        pos += 16
        digest = blob[pos:pos + 16]
        pos += 16
        (entry_flags,) = struct.unpack_from("<I", blob, pos)
        pos += 4
        abs_off = offset + (file_base if flags & FLAG_REL_FILEBASE else 0)
        data = blob[abs_off:abs_off + size]
        if len(data) != size:
            raise PckError("entry %r runs past the end of the file (%d of %d bytes)"
                           % (raw.decode("utf-8", "replace"), len(data), size))
        entries.append({
            "index": index,
            "path": raw.split(b"\x00", 1)[0].decode("utf-8", "replace"),
            "offset": offset,
            "abs_offset": abs_off,
            "size": size,
            "md5": digest.hex(),
            "md5_ok": hashlib.md5(data).digest() == digest,
            "flags": entry_flags,
            "data": data,
        })

    return {
        "file": path,
        "bytes": len(blob),
        "pack_version": pack_version,
        "engine": "%d.%d.%d" % (ver_major, ver_minor, ver_patch),
        "flags": flags,
        "file_base": file_base,
        "dir_offset": dir_offset,
        "directory_end": pos,
        "entries": entries,
    }


def remap_target(entry):
    """The path a `*.remap` entry points at, as Godot's remap file spells it."""
    for line in entry["data"].decode("utf-8", "replace").splitlines():
        line = line.strip()
        if line.startswith("path="):
            return line[len("path="):].strip().strip('"')
    return None


def print_table(info):
    entries = info["entries"]
    print("pack     : %s" % info["file"])
    print("size     : %d bytes" % info["bytes"])
    print("format   : magic GDPC, pack_version=%d, engine %s" % (info["pack_version"], info["engine"]))
    print("flags    : %d (0x%x) %s" % (info["flags"], info["flags"],
                                       "REL_FILEBASE" if info["flags"] & FLAG_REL_FILEBASE else "absolute offsets"))
    print("file_base: %d (0x%x) — data starts here; entry offsets are added to it"
          % (info["file_base"], info["file_base"]))
    print("dir      : %d entries at 0x%x, table ends at 0x%x"
          % (len(entries), info["dir_offset"], info["directory_end"]))
    print()
    width = max(len(e["path"]) for e in entries) if entries else 20
    print("%-2s  %-*s  %8s  %8s  %10s  %-32s %s"
          % ("#", width, "path (as stored in the pack)", "offset", "abs", "size", "md5", "flags"))
    for e in entries:
        print("%-2d  %-*s  %8d  %8d  %10d  %-32s %d%s"
              % (e["index"], width, e["path"], e["offset"], e["abs_offset"], e["size"],
                 e["md5"], e["flags"], "" if e["md5_ok"] else "   <-- MD5 MISMATCH"))
    print()

    remaps = [e for e in entries if e["path"].endswith(".remap")]
    if remaps:
        print("remap entries (%d): the resource an exported project references is stored under its"
              " exported name, and this file carries the mapping" % len(remaps))
        for e in remaps:
            target = remap_target(e)
            stored = next((x for x in entries if x["path"] == (target or "")[len("res://"):]), None)
            print("  %-30s -> %s  [%s]"
                  % (e["path"], target,
                     ("also in the pack: %d bytes" % stored["size"]) if stored else "NOT in the pack"))
        print()

    bad = [e for e in entries if not e["md5_ok"]]
    if info["directory_end"] != info["bytes"]:
        print("WARNING: table ends at 0x%x but the file is 0x%x bytes"
              % (info["directory_end"], info["bytes"]))
    print("md5 verified: %d/%d entries, %d mismatches" % (len(entries) - len(bad), len(entries), len(bad)))
    return len(bad)


def find(info, resource: str) -> int:
    wanted = resource[len("res://"):] if resource.startswith("res://") else resource
    by_path = {e["path"]: e for e in info["entries"]}

    direct = by_path.get(wanted)
    if direct:
        print("PRESENT  %s is a direct entry: %d bytes at 0x%x" % (resource, direct["size"], direct["abs_offset"]))
        return 0

    remap = by_path.get(wanted + ".remap")
    if not remap:
        print("ABSENT   %s: neither a direct entry nor %s.remap in this pack" % (resource, wanted))
        return 1

    target = remap_target(remap) or ""
    target_rel = target[len("res://"):] if target.startswith("res://") else target
    stored = by_path.get(target_rel)
    print("PRESENT  %s is a remapped resource (this is how an exported project stores it):" % resource)
    print("         %s.remap (%d bytes) -> %s" % (wanted, remap["size"], target))
    if stored:
        print("         target is in the pack too: %s, %d bytes at 0x%x, md5 %s"
              % (stored["path"], stored["size"], stored["abs_offset"], stored["md5"]))
        return 0
    print("BROKEN   remap points at %r, which is not in the pack" % target)
    return 1


def main() -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("--pck", required=True)
    ap.add_argument("--find", default=None, help="check one resource path, e.g. res://Main.tscn")
    ap.add_argument("--extract", default=None, help="write one entry's bytes to --out")
    ap.add_argument("--out", default=None)
    args = ap.parse_args()

    try:
        info = read_entries(args.pck)
    except (PckError, struct.error) as exc:
        print("ERROR %s" % exc)
        return 2

    bad = print_table(info)

    status = 0
    if args.find:
        print()
        status |= find(info, args.find)

    if args.extract:
        entry = next((e for e in info["entries"] if e["path"] == args.extract), None)
        if entry is None:
            print("ERROR no entry named %r" % args.extract)
            return 2
        out = args.out or os.path.basename(args.extract)
        with open(out, "wb") as fh:
            fh.write(entry["data"])
        print("wrote %d bytes of %r to %s" % (entry["size"], args.extract, out))

    return 1 if (bad or status) else 0


if __name__ == "__main__":
    sys.exit(main())
