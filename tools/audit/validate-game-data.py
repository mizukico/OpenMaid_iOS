#!/usr/bin/env python3
"""Validates a game directory as 《創刻のアテリアル》 / AGE 4.38D (SYS4438), to the point where an
import flow can decide "this is the right data" without trusting a file name.

Why not "does it hold the string SYS4438": that string is the AGE script header magic, so 998
script files carry it (tools/audit/verify-sys4-claims.py prints the count). Recognising the game
needs the identity file, the index, every archive the index names, and the index's own record
count to agree.

Two modes, because hashing 5.2 GiB on a phone is something the user waits for:
  default   structure only: presence, exact byte sizes, catalog parsing, record counts, and every
            catalog offset inside the archive it belongs to. Seconds.
  --deep    adds SHA-256 of the identity file, the index and every archive against the fingerprints
            recorded for this release. Minutes; use it for "the data may be damaged" cases.

    py -3 tools/audit/validate-game-data.py --data F:\\download\\CKDDM [--deep] [--json out.json]

Read-only: opens files for reading, never writes inside --data. Exit code 0 only when every
required check passes.
"""

from __future__ import annotations

import argparse
import hashlib
import json
import os
import struct
import sys

# ---------------------------------------------------------------- what this release looks like

IDENTITY = "SYSTEM4.BIN"
INDEX = "SYS4INI.BIN"

BASE_ARCS = ["DATA1.ALF", "DATA2.ALF", "DATA3.ALF", "DATA4.ALF", "DATA5.ALF", "DATA6.ALF"]
APPENDS = [  # (catalog, archive, records, required)
    ("APPEND01.AAI", "APPEND01.ALF", 888, True),
    ("APPEND02.AAI", "APPEND02.ALF", 57, True),
    ("APPEND03.AAI", "APPEND03.ALF", 996, True),
    ("APPEND04.AAI", "APPEND04.ALF", 1767, False),
]

SIZE = {
    "SYSTEM4.BIN": 14400,
    "SYS4INI.BIN": 447630,
    "DATA1.ALF": 635742734,
    "DATA2.ALF": 1681107129,
    "DATA3.ALF": 242701957,
    "DATA4.ALF": 851592429,
    "DATA5.ALF": 608887316,
    "DATA6.ALF": 625964852,
    "APPEND01.ALF": 113265900,
    "APPEND02.ALF": 974975,
    "APPEND03.ALF": 158335749,
    "APPEND04.ALF": 288089324,
}

SHA256 = {
    "SYSTEM4.BIN": "9e14182e50704b8464e5cbc66c38303fe236efa3c696af0e04504339caef342e",
    "SYS4INI.BIN": "3b0d7671bf6a0c2b3aebbde4630ae0f143c58e21272202587aa3845491bc0277",
    "DATA1.ALF": "b7a9c2dd255b3f0ee687773964edf522703040bd519b4a9f2cb4797970243ae1",
    "DATA2.ALF": "bf0561915a3a7ad5899a115a1eb03b8daf06e8a7690f5c2b046026110cc00295",
    "DATA3.ALF": "b1cc4f54dca80c3eba50bcb484e2ba3752caf18b20265ac9934c28aa86ae1dd4",
    "DATA4.ALF": "12c07a95c18f416492b164edc3a224f5eba5ac677e1b5bcfadad49ff953477dc",
    "DATA5.ALF": "24790e6baaf63911318d27cbca45c81410cc382934287defbe40b87dfe59be71",
    "DATA6.ALF": "c3596b84d37681bce2c5f1c2d4b5040347a232ebb0735475940775c5e424998d",
    "APPEND01.ALF": "f40cecddc5b9e5a2fefcc94b9e8a97dc58fd9bcfdc39e990cf1f7965136a7b62",
    "APPEND02.ALF": "e2f31064eda381e4e04442517e1af12469c37182146d16354e0cfb4a2b793b02",
    "APPEND03.ALF": "12bf7807b6d5be82881553a0f986303f5e90df0ee8d435abe2e425cbae26e6fa",
    "APPEND04.ALF": "6775e872fa6a4371c66b13ac0a96c1e0791e406e2adbe9b88f57edd83bc847f7",
}

IDENTITY_MAGIC = b"SYS4438 "      # 8 bytes: "SYS4438" + space
IDENTITY_TITLE = b"SYS4438 \x0b"   # the identity file continues with 0x0b 00 00 00
BASE_FILE_COUNT = 21501           # records incl. 152 "@" placeholders
BASE_REAL_ENTRIES = 21349         # records with a real name

DATA_OFFSETS = {b"S4AC": 0x114, b"S4IC": 0x134, b"S3IC": 0x134, b"S3IN": 0x12C}
FRAME_SIZE = 0x1000
FRAME_INIT_POS = 0xFEE
ARC_NAME_LEN = 256
FILE_ENTRY_LEN = 80
PLACEHOLDER = "@"


# ---------------------------------------------------------------- S4IC/S4AC reading

def lzss_decompress(src: bytes) -> bytes:
    """GARbro-compatible LZSS: 0x1000 ring, init 0xFEE, length 3+low nibble."""
    frame = bytearray(FRAME_SIZE)
    fpos = FRAME_INIT_POS
    out = bytearray()
    i, n = 0, len(src)
    while i < n:
        ctl = src[i]
        i += 1
        for bit in (1, 2, 4, 8, 0x10, 0x20, 0x40, 0x80):
            if ctl & bit:
                if i >= n:
                    return bytes(out)
                b = src[i]
                i += 1
                out.append(b)
                frame[fpos] = b
                fpos = (fpos + 1) & 0xFFF
            else:
                if i + 1 >= n:
                    return bytes(out)
                lo, hi = src[i], src[i + 1]
                i += 2
                off = ((hi & 0xF0) << 4) | lo
                for _ in range(3 + (hi & 0x0F)):
                    b = frame[off & 0xFFF]
                    off += 1
                    out.append(b)
                    frame[fpos] = b
                    fpos = (fpos + 1) & 0xFFF
    return bytes(out)


def read_catalog(path: str):
    """(signature, archive names, records[(name, arc_id, file_number, offset, size)])."""
    with open(path, "rb") as fh:
        raw = fh.read()
    sig4 = raw[:4]
    if sig4 not in DATA_OFFSETS:
        raise ValueError("unknown catalog signature %r (not an S4IC/S4AC catalog)" % raw[:8])
    doff = DATA_OFFSETS[sig4]
    (packed,) = struct.unpack_from("<I", raw, doff)
    if doff + 4 + packed > len(raw):
        raise ValueError("packed stream truncated: %d of %d bytes" % (len(raw) - doff - 4, packed))
    blob = lzss_decompress(raw[doff + 4:doff + 4 + packed])
    if len(blob) < 8:
        raise ValueError("decompressed catalog is empty")
    (arc_count,) = struct.unpack_from("<I", blob, 0)
    if arc_count > 64:
        raise ValueError("implausible archive count %d" % arc_count)
    arcs = []
    p = 4
    for _ in range(arc_count):
        arcs.append(blob[p:p + ARC_NAME_LEN].split(b"\x00", 1)[0].decode("cp932", "replace"))
        p += ARC_NAME_LEN
    (file_count,) = struct.unpack_from("<I", blob, p)
    p += 4
    if file_count > 1_000_000:
        raise ValueError("implausible record count %d" % file_count)
    records = []
    for i in range(file_count):
        off = p + i * FILE_ENTRY_LEN
        name = blob[off:off + 64].split(b"\x00", 1)[0].decode("cp932", "replace")
        arc_id, file_number, file_off, size = struct.unpack_from("<4I", blob, off + 64)
        records.append((name, arc_id, file_number, file_off, size))
    return sig4, arcs, records


# ---------------------------------------------------------------- checks

class Report:
    def __init__(self) -> None:
        self.rows = []          # (ok, name, detail, required)
        self.notes = []

    def add(self, ok: bool, name: str, detail: str, required: bool = True) -> bool:
        self.rows.append((ok, name, detail, required))
        return ok

    def note(self, text: str) -> None:
        self.notes.append(text)

    @property
    def failed(self):
        return [r for r in self.rows if r[3] and not r[0]]

    @property
    def failed_optional(self):
        return [r for r in self.rows if not r[3] and not r[0]]


def file_size(path: str):
    try:
        return os.path.getsize(path)
    except OSError:
        return None


def sha256_of(path: str) -> str:
    h = hashlib.sha256()
    with open(path, "rb") as fh:
        while True:
            chunk = fh.read(1 << 20)
            if not chunk:
                break
            h.update(chunk)
    return h.hexdigest()


def validate(root: str, deep: bool) -> Report:
    r = Report()
    root = os.path.abspath(root)

    # ---- identity: exactly one file, exact size, exact magic
    ident = os.path.join(root, IDENTITY)
    size = file_size(ident)
    size_ok = r.add(size == SIZE[IDENTITY], "identity.system4.bytes",
                    "%s 字节（期望 %d）" % (size, SIZE[IDENTITY]) if size is not None
                    else "文件不存在", required=True)
    magic_ok = False
    if size_ok:
        with open(ident, "rb") as fh:
            head = fh.read(len(IDENTITY_TITLE))
        magic_ok = r.add(head == IDENTITY_TITLE, "identity.system4.magic",
                         "头 12 字节 %r（期望 %r）" % (head, IDENTITY_TITLE))
        if not magic_ok:
            r.note("头不是 SYS4438：可能是别的 AGE 作品（例如 SYS4443 的《魔导巧壳》），不是本移植目标。")

    # ---- index: present, parses, names exactly the base archives, holds the expected records
    index = os.path.join(root, INDEX)
    idx_records = None
    idx_arcs = None
    isize = file_size(index)
    if r.add(isize is not None, "index.sys4ini.present",
             "%s 字节" % isize if isize is not None else "SYS4INI.BIN 不存在"):
        if r.add(isize == SIZE[INDEX], "index.sys4ini.bytes",
                 "%s 字节（期望 %d）" % (isize, SIZE[INDEX])):
            try:
                sig4, arcs, records = read_catalog(index)
                idx_arcs, idx_records = arcs, records
                r.add(True, "index.sys4ini.parses",
                      "签名 %r，解压后 %d 个档案名 / %d 条记录" % (sig4, len(arcs), len(records)))
                r.add(arcs == BASE_ARCS, "index.sys4ini.arcs",
                      "%s（期望 %s）" % (arcs, BASE_ARCS))
                real = [x for x in records if x[0] != PLACEHOLDER]
                r.add(len(records) == BASE_FILE_COUNT, "index.sys4ini.records",
                      "%d 条（期望 %d）" % (len(records), BASE_FILE_COUNT))
                r.add(len(real) == BASE_REAL_ENTRIES, "index.sys4ini.real_entries",
                      "%d 条具名记录（期望 %d），占位符 %d 条"
                      % (len(real), BASE_REAL_ENTRIES, len(records) - len(real)))
            except (ValueError, struct.error) as exc:
                r.add(False, "index.sys4ini.parses", "解析失败：%s" % exc)

    # ---- packs: every archive the index names, exact size, and the index must fit inside them
    arc_sizes = {}
    for name in BASE_ARCS:
        path = os.path.join(root, name)
        got = file_size(path)
        arc_sizes[name] = got
        r.add(got == SIZE[name], "packs.%s.bytes" % name.lower(),
              "%s 字节（期望 %d）" % (got, SIZE[name]) if got is not None else "文件不存在")

    if idx_arcs and idx_records:
        worst = {}
        bad = []
        for name, arc_id, _num, off, size in idx_records:
            if name == PLACEHOLDER:
                continue
            if not (0 <= arc_id < len(idx_arcs)):
                bad.append((name, "档案号越界 %d" % arc_id))
                continue
            arc = idx_arcs[arc_id]
            end = off + size
            if end > worst.get(arc, 0):
                worst[arc] = end
            have = arc_sizes.get(arc)
            if have is not None and end > have:
                bad.append((name, "%s: 偏移 %d + %d 超过档案 %d 字节" % (arc, off, size, have)))
        for arc in idx_arcs:
            have = arc_sizes.get(arc)
            if have and have > 0:
                r.add(worst.get(arc, 0) <= have, "packs.%s.index_fits" % arc.lower(),
                      "索引最大末端 %d / 档案 %d" % (worst.get(arc, 0), have))
        r.add(not bad, "packs.index_offsets",
              "全部记录落在档案范围内" if not bad else "%d 条记录越界，例：%s" % (len(bad), bad[:3]))

    # ---- append catalogs: each mounts its own archive and lists the expected number of scripts
    for aai, alf, count, required in APPENDS:
        apath = os.path.join(root, aai)
        present = file_size(apath) is not None
        if not present and not required:
            r.add(True, "append.%s.absent" % aai.lower().replace(".", "_"),
                  "%s 不存在（可选层：缺它则 v2.0 的 `$4$` 内容不可用）" % aai, required=False)
            continue
        if not r.add(present, "append.%s.present" % aai.lower().replace(".", "_"),
                     "存在" if present else "%s 不存在" % aai, required=required):
            continue
        try:
            _sig, arcs, records = read_catalog(apath)
        except (ValueError, struct.error) as exc:
            r.add(False, "append.%s.parses" % aai.lower().replace(".", "_"), "解析失败：%s" % exc)
            continue
        real = [x for x in records if x[0] != PLACEHOLDER]
        r.add(arcs == [alf], "append.%s.arcs" % aai.lower().replace(".", "_"), "%s（期望 [%r]）" % (arcs, alf))
        r.add(len(real) == count, "append.%s.records" % aai.lower().replace(".", "_"),
              "%d 条（期望 %d）" % (len(real), count))
        got = file_size(os.path.join(root, alf))
        r.add(got == SIZE[alf], "append.%s.bytes" % alf.lower().replace(".", "_"),
              "%s 字节（期望 %d）" % (got, SIZE[alf]) if got is not None else "%s 不存在" % alf)
        if got:
            end = max((off + size for _n, _a, _f, off, size in real), default=0)
            r.add(end <= got, "append.%s.index_fits" % alf.lower().replace(".", "_"),
                  "索引最大末端 %d / 档案 %d" % (end, got))

    # ---- deep: byte identity against the recorded fingerprints. A hash mismatch is a failure in
    # this mode: --deep is how a caller asks "is this the exact release", not a hint.
    if deep:
        for name in [IDENTITY, INDEX] + BASE_ARCS + [a for _c, a, _n, _r in APPENDS]:
            path = os.path.join(root, name)
            label = "deep.%s.sha256" % name.lower().replace(".", "_")
            if file_size(path) is None:
                r.add(False, label, "文件不存在，无法比对哈希")
                continue
            got = sha256_of(path)
            want = SHA256[name]
            r.add(got == want, label,
                  "%s（期望 %s）" % (got[:16] + "…", want[:16] + "…"))

    return r


def main() -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("--data", required=True, help="game directory to validate")
    ap.add_argument("--deep", action="store_true", help="also compare SHA-256 of every file (minutes)")
    ap.add_argument("--json", default=None)
    args = ap.parse_args()

    if not os.path.isdir(args.data):
        print("FAIL not a directory: %s" % args.data)
        return 2

    report = validate(args.data, args.deep)

    width = max(len(row[1]) for row in report.rows)
    for ok, name, detail, required in report.rows:
        tag = "PASS" if ok else ("FAIL" if required else "WARN")
        print("%-4s %-*s  %s" % (tag, width, name, detail))
    for text in report.notes:
        print("NOTE %s" % text)

    failed = report.failed
    verdict = "PASS" if not failed else "FAIL"
    print()
    print("checks=%d pass=%d fail=%d warn=%d"
          % (len(report.rows), len(report.rows) - len(failed) - len(report.failed_optional),
             len(failed), len(report.failed_optional)))
    print("RESULT: %s  data=%s deep=%s" % (verdict, os.path.abspath(args.data), "on" if args.deep else "off"))

    if args.json:
        with open(args.json, "w", encoding="utf-8") as fh:
            json.dump({"data": os.path.abspath(args.data), "deep": args.deep, "verdict": verdict,
                       "checks": [{"ok": o, "name": n, "detail": d, "required": q}
                                  for o, n, d, q in report.rows],
                       "notes": report.notes}, fh, ensure_ascii=False, indent=2)
        print("json -> %s" % args.json)

    return 0 if not failed else 1


if __name__ == "__main__":
    raise SystemExit(main())
