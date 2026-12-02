#!/usr/bin/env python3
"""Diff two IPAs at the zip-entry level, including the metadata a repack can destroy.

Contents being equal is not enough for an iOS app: the archive also carries per-entry Unix mode
(the executable bit dyld needs), symlink vs file, compression method, and the directory entries.
A repack that rewrites the zip can drop all of that while every file's bytes stay identical -- and
the app then dies at launch.

    py -3 tools/audit/diff-ipa-structure.py --a v021.ipa --b v022.ipa [--macho PATH] [--json out.json]

--macho prints load-command facts (cputype/minos/rpaths/dylibs) for that entry from both archives.

Read-only.
"""

from __future__ import annotations

import argparse
import hashlib
import json
import struct
import sys
import zipfile

S_IFMT, S_IFDIR, S_IFLNK, S_IFREG = 0o170000, 0o040000, 0o120000, 0o100000


def mode_of(info: zipfile.ZipInfo) -> int:
    return (info.external_attr >> 16) & 0xFFFF


def kind(mode: int) -> str:
    if mode == 0:
        return "no-mode"
    t = mode & S_IFMT
    if t == S_IFDIR:
        return "dir"
    if t == S_IFLNK:
        return "symlink"
    if t == S_IFREG:
        return "file"
    return "type%o" % t


def describe(zf: zipfile.ZipFile, name: str):
    info = zf.getinfo(name)
    data = zf.read(info)
    mode = mode_of(info)
    return {
        "name": name,
        "size": info.file_size,
        "compressed": info.compress_size,
        "method": info.compress_type,
        "create_system": info.create_system,
        "external_attr": info.external_attr,
        "mode": "%o" % mode if mode else "(none)",
        "kind": kind(mode),
        "executable": bool(mode & 0o111) if mode else False,
        "internal_attr": info.internal_attr,
        "flag_bits": info.flag_bits,
        "date_time": list(info.date_time),
        "extra_len": len(info.extra),
        "comment_len": len(info.comment),
        "sha256": hashlib.sha256(data).hexdigest(),
    }


def load(path: str):
    zf = zipfile.ZipFile(path)
    rows = [describe(zf, info.filename) for info in zf.infolist()]
    return rows


def macho_facts(zf: zipfile.ZipFile, name: str):
    if name not in zf.namelist():
        return {"error": "entry missing: %s" % name}
    data = zf.read(name)
    magic = struct.unpack_from("<I", data, 0)[0]
    if magic != 0xFEEDFACF:
        return {"error": "not a 64-bit little-endian Mach-O"}
    cputype, cpusubtype, filetype, ncmds, _sizeof, _flags = struct.unpack_from("<iIIIII", data, 4)
    facts = {"cputype": hex(cputype), "filetype": filetype, "dylibs": [], "rpaths": [],
             "minos": None, "sdk": None, "id_dylib": None}
    off = 32
    for _ in range(ncmds):
        cmd, cmdsize = struct.unpack_from("<II", data, off)
        if cmd in (0xC, 0x8000001F, 0x80000018, 0x80000023):
            name_off = struct.unpack_from("<I", data, off + 8)[0]
            facts["dylibs"].append(data[off + name_off:off + cmdsize].split(b"\x00", 1)[0].decode("utf-8", "replace"))
        elif cmd == 0x8000001C:  # LC_RPATH
            name_off = struct.unpack_from("<I", data, off + 8)[0]
            facts["rpaths"].append(data[off + name_off:off + cmdsize].split(b"\x00", 1)[0].decode("utf-8", "replace"))
        elif cmd == 0x32:  # LC_BUILD_VERSION
            _platform, minos, sdk, _ntools = struct.unpack_from("<IIII", data, off + 8)
            facts["minos"] = "%d.%d.%d" % ((minos >> 16) & 0xFFFF, (minos >> 8) & 0xFF, minos & 0xFF)
            facts["sdk"] = "%d.%d.%d" % ((sdk >> 16) & 0xFFFF, (sdk >> 8) & 0xFF, sdk & 0xFF)
        elif cmd == 0xD:  # LC_ID_DYLIB
            name_off = struct.unpack_from("<I", data, off + 8)[0]
            facts["id_dylib"] = data[off + name_off:off + cmdsize].split(b"\x00", 1)[0].decode("utf-8", "replace")
        off += cmdsize
    return facts


def main() -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("--a", required=True)
    ap.add_argument("--b", required=True)
    ap.add_argument("--macho", default=None, help="entry path to print Mach-O facts for, e.g. Payload/OpenMaid.app/OpenMaid")
    ap.add_argument("--compare-entry", default=None,
                    help="compare one entry side by side (mode/size/sha256), e.g. "
                         "Payload/OpenMaid.app/Frameworks/OME.framework/OME")
    ap.add_argument("--json", default=None)
    args = ap.parse_args()

    a = load(args.a)
    b = load(args.b)
    map_a = {r["name"]: r for r in a}
    map_b = {r["name"]: r for r in b}

    print("A %s: %d entries (dirs %d, symlinks %d, files %d)" %
          (args.a, len(a), sum(r["kind"] == "dir" for r in a),
           sum(r["kind"] == "symlink" for r in a), sum(r["kind"] == "file" for r in a)))
    print("B %s: %d entries (dirs %d, symlinks %d, files %d)" %
          (args.b, len(b), sum(r["kind"] == "dir" for r in b),
           sum(r["kind"] == "symlink" for r in b), sum(r["kind"] == "file" for r in b)))
    print()

    only_a = sorted(set(map_a) - set(map_b))
    only_b = sorted(set(map_b) - set(map_a))
    print("only in A:", only_a or "none")
    print("only in B:", only_b or "none")
    print()

    changed = []
    for name in sorted(set(map_a) & set(map_b)):
        x, y = map_a[name], map_b[name]
        diffs = {}
        for key in ("size", "sha256", "method", "create_system", "mode", "kind", "executable",
                    "internal_attr", "flag_bits", "date_time", "extra_len"):
            if x[key] != y[key]:
                diffs[key] = (x[key], y[key])
        if diffs:
            changed.append((name, diffs))
    print("common entries with metadata/content changes: %d" % len(changed))
    for name, diffs in changed:
        print("  %s" % name)
        for key, (old, new) in diffs.items():
            print("     %-14s A=%s  B=%s" % (key, old, new))
    if not changed:
        print("  (every common entry is byte-identical and carries identical zip metadata)")

    # the executable bit question, explicitly
    print()
    print("executable-bit audit:")
    for label, rows in (("A", a), ("B", b)):
        files = [r for r in rows if r["kind"] == "file"]
        execs = [r["name"] for r in files if r["executable"]]
        print("  %s: %d files, %d with any exec bit %s" % (label, len(files), len(execs), execs[:8]))
        main_exe = next((r for r in files if r["name"].endswith(".app/OpenMaid")), None)
        if main_exe:
            print("     main executable mode=%s executable=%s" % (main_exe["mode"], main_exe["executable"]))

    facts = {}
    if args.compare_entry:
        print()
        print("== one entry, side by side: %s" % args.compare_entry)
        for label, rows in (("A", a), ("B", b)):
            row = next((r for r in rows if r["name"] == args.compare_entry), None)
            if row is None:
                print("  %s: MISSING" % label)
                continue
            print("  %s: mode=%s size=%d sha256=%s method=%d create_system=%d"
                  % (label, row["mode"], row["size"], row["sha256"], row["method"], row["create_system"]))
        ra = next((r for r in a if r["name"] == args.compare_entry), None)
        rb = next((r for r in b if r["name"] == args.compare_entry), None)
        if ra and rb:
            print("  identical bytes: %s | identical mode: %s"
                  % (ra["sha256"] == rb["sha256"], ra["mode"] == rb["mode"]))

    if args.macho:
        with zipfile.ZipFile(args.a) as za, zipfile.ZipFile(args.b) as zb:
            facts["a"] = macho_facts(za, args.macho)
            facts["b"] = macho_facts(zb, args.macho)
        print()
        print("Mach-O facts for %s" % args.macho)
        for label in ("a", "b"):
            print("  %s: %s" % (label.upper(), json.dumps(facts[label], ensure_ascii=False)))

    if args.json:
        with open(args.json, "w", encoding="utf-8") as fh:
            json.dump({"a": a, "b": b, "only_a": only_a, "only_b": only_b,
                       "changed": [{"name": n, "diffs": d} for n, d in changed],
                       "macho": facts}, fh, ensure_ascii=False, indent=2)
        print("json -> %s" % args.json)
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
