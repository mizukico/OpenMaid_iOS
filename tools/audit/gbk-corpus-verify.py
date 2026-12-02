#!/usr/bin/env python3
"""Independent recount of the GBK-vs-CP932 corpus statistics over the SYS4 scripts.

This is the auditor's own implementation of the measurement the frontend reported (58,604
strings, GBK 100.00%, CP932 47.88%). It is written from the format, not from their script, so a
number that matches is a number two implementations agree on.

It also answers two questions their report cannot:
  * what the append layer (`APPEND01..04.AAI`, i.e. `$1$`.. `$4$` scripts, the layer the
    translation patch actually rewrites) contributes -- their corpus reads SYS4INI only;
  * why the 87 archive-only scripts yield no strings -- here every candidate is counted at every
    stage (type-2 operands, raw strings, strings passing each filter), so "no text" can be told
    apart from "our extractor found nothing".

    py -3 tools/audit/gbk-corpus-verify.py --data F:\\download\\CKDDM [--scope base|all]
                                           [--dump-archive STRING] [--examples N]

Read-only: opens files for reading only.
"""

from __future__ import annotations

import argparse
import struct
import sys
from pathlib import Path

FRAME_SIZE = 0x1000
FRAME_INIT_POS = 0xFEE
ARC_NAME_LEN = 256
FILE_ENTRY_FMT = "<64s4I"
FILE_ENTRY_LEN = struct.calcsize(FILE_ENTRY_FMT)
DATA_OFFSETS = {b"S4AC": 0x114, b"S4IC": 0x134, b"S3IC": 0x134, b"S3IN": 0x12C}

CJK_RANGES = ((0x3040, 0x30FF), (0x3400, 0x4DBF), (0x4E00, 0x9FFF), (0xF900, 0xFAFF), (0xFF66, 0xFF9F))
KANA_RANGES = ((0x3040, 0x30FF), (0xFF66, 0xFF9F))
MARKERS = "▼▲■●★☆◆◇※→←▶◀"


def lzss_decompress(src: bytes) -> bytes:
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


def load_catalog(path: Path):
    data = path.read_bytes()
    key = data[:4]
    if key not in DATA_OFFSETS:
        raise SystemExit("%s: unexpected signature %r" % (path.name, data[:8]))
    at = DATA_OFFSETS[key]
    (packed,) = struct.unpack_from("<I", data, at)
    blob = lzss_decompress(data[at + 4: at + 4 + packed])
    p = 0
    (arc_count,) = struct.unpack_from("<I", blob, p)
    p += 4
    arcs = []
    for _ in range(arc_count):
        arcs.append(blob[p:p + ARC_NAME_LEN].split(b"\x00", 1)[0].decode("cp932", "replace"))
        p += ARC_NAME_LEN
    (file_count,) = struct.unpack_from("<I", blob, p)
    p += 4
    entries = []
    for _ in range(file_count):
        name, arc_id, fno, off, size = struct.unpack_from(FILE_ENTRY_FMT, blob, p)
        p += FILE_ENTRY_LEN
        n = name.split(b"\x00", 1)[0].decode("cp932", "replace")
        if n != "@":
            entries.append((n, arc_id, fno, off, size))
    return arcs, entries


def operands(blob: bytes):
    """Every type-2 inline string operand, exactly as Sys4StringCodec stores it."""
    if len(blob) < 0x3C or blob[:4] != b"SYS4" or len(blob) % 4:
        return []
    count = (len(blob) - 0x3C) // 4
    dwords = struct.unpack_from("<%dI" % count, blob, 0x3C)
    out = []
    for i in range(count - 1):
        if dwords[i] != 2 or dwords[i + 1] >= count:
            continue
        j = dwords[i + 1]
        raw = bytearray()
        while j < count:
            x = dwords[j] ^ 0xFFFFFFFF
            raw += bytes((x & 0xFF, (x >> 8) & 0xFF, (x >> 16) & 0xFF, (x >> 24) & 0xFF))
            if 0 in raw[-4:]:
                break
            j += 1
        if b"\x00" in raw:
            raw = raw[: raw.index(0)]
        if raw:
            out.append(bytes(raw))
    return out


def is_cjk(ch: str) -> bool:
    o = ord(ch)
    return any(a <= o <= b for a, b in CJK_RANGES)


def kana_share(text: str) -> float:
    chars = [c for c in text if ord(c) >= 0x80]
    if not chars:
        return 0.0
    return sum(1 for c in chars if any(a <= ord(c) <= b for a, b in KANA_RANGES)) / len(chars)


def read_archive(arc: str, off: int, size: int, data: Path, cache):
    if arc in cache:
        blob = cache[arc][off:off + size] if cache[arc] else b""
    else:
        path = data / arc
        blob = path.read_bytes() if path.stat().st_size < (16 << 20) else b""
        cache[arc] = blob
    if not blob:
        with (data / arc).open("rb") as fh:
            fh.seek(off)
            blob = fh.read(size)
    return blob


def main() -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("--data", required=True, type=Path)
    ap.add_argument("--scope", choices=["base", "all"], default="base",
                    help="base = SYS4INI only (the frontend's corpus); all = also the four AAI append layers")
    ap.add_argument("--examples", type=int, default=5)
    ap.add_argument("--dump-archive", default=None,
                    help="print the per-stage counts of every archive-only script whose name contains this")
    args = ap.parse_args()

    data: Path = args.data
    loose = {p.name.lower(): p for p in data.iterdir() if p.is_file()}
    cache: dict[str, bytes] = {}

    catalogs = [("SYS4INI.BIN", load_catalog(data / "SYS4INI.BIN")[0], load_catalog(data / "SYS4INI.BIN")[1])]
    if args.scope == "all":
        for aai in ("APPEND01.AAI", "APPEND02.AAI", "APPEND03.AAI", "APPEND04.AAI"):
            path = data / aai
            if path.exists():
                arcs, entries = load_catalog(path)
                catalogs.append((aai, arcs, entries))

    st = dict(scripts=0, loose=0, archive=0, non_sys4=0,
              operands=0, raw_strings=0, short_ascii=0, control=0, junk_ff=0, strings=0,
              loose_str=0, archive_str=0, gbk_ok=0, gbk_cjk=0, cp932_ok=0, cp932_cjk=0,
              gbk_only=0, cp932_only=0, both_fail=0, forced_gbk_damaged=0, forced_cp932_damaged=0)
    strict = dict(total=0, gbk_ok=0, cp932_ok=0, gbk_only=0, cp932_only=0)
    per_file: dict[str, int] = {}
    kana_sum = {"gbk": 0.0, "cp932": 0.0}
    both_n = 0
    examples = []
    seen = set()
    archive_only = []          # (name, size, operands, raw, kept)
    layer_stats = {}           # catalog -> [scripts, strings, gbk_ok, cp932_ok]

    for cat_name, arcs, entries in catalogs:
        layer = layer_stats.setdefault(cat_name, [0, 0, 0, 0])
        for name, arc_id, _fno, off, size in entries:
            if not name.lower().endswith(".bin"):
                continue
            if name.lower() in loose:
                src = "loose"
                blob = loose[name.lower()].read_bytes()
                st["loose"] += 1
            else:
                src = "archive"
                blob = read_archive(arcs[arc_id], off, size, data, cache)
                st["archive"] += 1
            if not blob.startswith(b"SYS4"):
                st["non_sys4"] += 1
                continue
            st["scripts"] += 1
            layer[0] += 1
            ops = operands(blob)
            kept_before = st["strings"]
            for raw in ops:
                st["operands"] += 1
                st["raw_strings"] += 1
                if len(raw) < 2 or not any(b >= 0x80 for b in raw):
                    st["short_ascii"] += 1
                    continue
                if any(b < 0x20 or b == 0x7F for b in raw):
                    st["control"] += 1
                    continue
                if b"\xff" in raw:
                    st["junk_ff"] += 1
                    continue
                st["strings"] += 1
                st["loose_str" if src == "loose" else "archive_str"] += 1
                per_file[name] = per_file.get(name, 0) + 1
                layer[1] += 1
                try:
                    gbk = raw.decode("gbk")
                    g_ok = True
                except UnicodeDecodeError:
                    gbk = raw.decode("gbk", "replace")
                    g_ok = False
                try:
                    cp = raw.decode("cp932")
                    c_ok = True
                except UnicodeDecodeError:
                    cp = raw.decode("cp932", "replace")
                    c_ok = False
                g_cjk = any(is_cjk(c) for c in gbk)
                c_cjk = any(is_cjk(c) for c in cp)
                st["gbk_ok"] += g_ok
                st["gbk_cjk"] += g_ok and g_cjk
                st["cp932_ok"] += c_ok
                st["cp932_cjk"] += c_ok and c_cjk
                st["gbk_only"] += g_ok and not c_ok
                st["cp932_only"] += c_ok and not g_ok
                st["both_fail"] += (not g_ok) and (not c_ok)
                st["forced_gbk_damaged"] += "\ufffd" in gbk
                st["forced_cp932_damaged"] += "\ufffd" in cp
                layer[2] += g_ok
                layer[3] += c_ok
                if g_ok and c_ok:
                    both_n += 1
                    kana_sum["gbk"] += kana_share(gbk)
                    kana_sum["cp932"] += kana_share(cp)
                if g_cjk and not gbk.startswith(tuple(MARKERS)) and sum(is_cjk(c) for c in gbk) >= 2:
                    strict["total"] += 1
                    strict["gbk_ok"] += g_ok
                    strict["cp932_ok"] += c_ok
                    strict["gbk_only"] += g_ok and not c_ok
                    strict["cp932_only"] += c_ok and not g_ok
                if g_ok and not c_ok and len(examples) < args.examples and g_cjk and len(gbk) >= 6 and gbk not in seen:
                    seen.add(gbk)
                    examples.append((name, raw[:8].hex(" "), gbk, cp))

            if src == "archive":
                archive_only.append((name, size, len(ops), len(ops) and True,
                                     st["strings"] - kept_before))

    n = st["strings"] or 1
    print("scope=%s" % args.scope)
    print("scripts_total=%d (loose=%d archive=%d) non_sys4=%d"
          % (st["scripts"], st["loose"], st["archive"], st["non_sys4"]))
    print("operands=%d raw_strings=%d  excluded: short/ascii=%d control=%d junk_ff=%d"
          % (st["operands"], st["raw_strings"], st["short_ascii"], st["control"], st["junk_ff"]))
    print("strings=%d (loose=%d archive=%d)" % (st["strings"], st["loose_str"], st["archive_str"]))
    print("gbk_ok=%d (%.2f%%)  gbk_ok_and_cjk=%d (%.2f%%)"
          % (st["gbk_ok"], 100.0 * st["gbk_ok"] / n, st["gbk_cjk"], 100.0 * st["gbk_cjk"] / n))
    print("cp932_ok=%d (%.2f%%)  cp932_ok_and_cjk=%d (%.2f%%)"
          % (st["cp932_ok"], 100.0 * st["cp932_ok"] / n, st["cp932_cjk"], 100.0 * st["cp932_cjk"] / n))
    print("gbk_only=%d cp932_only=%d both_fail=%d"
          % (st["gbk_only"], st["cp932_only"], st["both_fail"]))
    print("forced_gbk_damaged=%d (%.2f%%)  forced_cp932_damaged=%d (%.2f%%)"
          % (st["forced_gbk_damaged"], 100.0 * st["forced_gbk_damaged"] / n,
             st["forced_cp932_damaged"], 100.0 * st["forced_cp932_damaged"] / n))
    if both_n:
        print("kana_share(both decodable, n=%d): gbk=%.1f%% cp932=%.1f%%"
              % (both_n, 100 * kana_sum["gbk"] / both_n, 100 * kana_sum["cp932"] / both_n))
    print("strict_tier: total=%d gbk_ok=%d cp932_ok=%d gbk_only=%d cp932_only=%d"
          % (strict["total"], strict["gbk_ok"], strict["cp932_ok"], strict["gbk_only"], strict["cp932_only"]))
    print("files_with_text=%d" % len(per_file))
    for cat_name in layer_stats:
        s = layer_stats[cat_name]
        print("layer %-12s scripts=%4d strings=%6d gbk_ok=%6d cp932_ok=%6d"
              % (cat_name, s[0], s[1], s[2], s[3]))

    if args.dump_archive:
        needle = args.dump_archive.lower()
        rows = [r for r in archive_only if needle in r[0].lower()]
        print("\n-- archive-only scripts matching %r: %d" % (args.dump_archive, len(rows)))
        for name, size, ops, _a, kept in sorted(rows, key=lambda r: -r[1])[:40]:
            print("   %-24s %8d bytes  type2_operands=%4d  strings_kept=%4d" % (name, size, ops, kept))

    print("\n-- GBK ok / CP932 not ok examples")
    for name, head, gbk, cp in examples:
        print("%s\n  hex8=%s\n  gbk=%s\n  cp932=%s" % (name, head, gbk, cp))
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
