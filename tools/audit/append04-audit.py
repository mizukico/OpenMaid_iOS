#!/usr/bin/env python3
"""What is actually inside APPEND04 (the `$4$` layer): reachability proof and content census.

The old conclusion "`$4$` is unreachable" was derived from SYS4INI.BIN, which only indexes
DATA1..6; the append layers are indexed by their own `APPEND0N.AAI`. APPEND04 was additionally
hidden on Windows, so an enumeration without hidden files never saw it. This tool reads the AAI,
cuts every record out of APPEND04.ALF by (offset, size), and identifies each record by its magic,
so "reachable" and "what it holds" are measured rather than argued.

    py -3 tools/audit/append04-audit.py --data F:\\download\\CKDDM [--sample 5] [--json out.json]

Read-only.
"""

from __future__ import annotations

import argparse
import json
import struct
import sys
from collections import Counter
from pathlib import Path

FRAME_SIZE = 0x1000
FRAME_INIT_POS = 0xFEE
ARC_NAME_LEN = 256
FILE_ENTRY_FMT = "<64s4I"
FILE_ENTRY_LEN = struct.calcsize(FILE_ENTRY_FMT)
DATA_OFFSETS = {b"S4AC": 0x114, b"S4IC": 0x134, b"S3IC": 0x134, b"S3IN": 0x12C}

# (magic bytes, what it is). Longest match wins, so put the 8-byte ones first.
MAGICS = [
    (b"SYS4438 ", "SYS4 script (AGE 4.38D)"),
    (b"S4IC", "S4IC catalog"),
    (b"S4AC", "S4AC append catalog"),
    (b"OggS", "Ogg container (audio)"),
    (b"ACGF", "ACGF image"),
    (b"RIFF", "RIFF (WAV/WebP)"),
    (b"\x00\x00\x01\xba", "MPEG program stream"),
    (b"\x00\x00\x01\xb3", "MPEG video"),
    (b"BM", "BMP image"),
    (b"\x89PNG", "PNG image"),
    (b"GST2", "Godot stream texture"),
    (b"AGF", "AGF image (bare)"),
    (b"WALF", "WALF container"),
]

AUDIO_EXT = {".ogg", ".wav", ".wma", ".mp3", ".opus"}
IMAGE_EXT = {".agf", ".png", ".bmp", ".jpg", ".jpeg", ".webp", ".dds"}
SCRIPT_EXT = {".bin"}
TABLE_EXT = {".ini", ".tbl", ".dat", ".cfg", ".txt", ".csv"}
MOVIE_EXT = {".mpg", ".mpeg", ".webm", ".mp4", ".avi"}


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
    raw = path.read_bytes()
    key = raw[:4]
    if key not in DATA_OFFSETS:
        raise SystemExit("%s: unexpected signature %r" % (path.name, raw[:8]))
    at = DATA_OFFSETS[key]
    (packed,) = struct.unpack_from("<I", raw, at)
    blob = lzss_decompress(raw[at + 4: at + 4 + packed])
    p = 0
    (arc_count,) = struct.unpack_from("<I", blob, p)
    p = 4
    arcs = [blob[p + i * ARC_NAME_LEN:p + i * ARC_NAME_LEN + ARC_NAME_LEN].split(b"\x00", 1)[0]
            .decode("cp932", "replace") for i in range(arc_count)]
    p += arc_count * ARC_NAME_LEN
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


def sniff(head: bytes) -> str:
    for magic, label in MAGICS:
        if head.startswith(magic):
            return label
    # The old AGF writer stored no signature: dword 0 = 0, dword 1 = version 1. The rest of the
    # header matches the ACGF layout (flags, width, height), so this is still an image.
    if len(head) >= 8 and head[:4] == b"\x00\x00\x00\x00" and head[4:8] == b"\x01\x00\x00\x00":
        return "AGF v1 image (no signature)"
    return "unknown"


def kind_of(name: str, magic_label: str) -> str:
    ext = ("." + name.rsplit(".", 1)[-1].lower()) if "." in name else ""
    if magic_label.startswith("SYS4"):
        return "script"
    if ext in SCRIPT_EXT:
        return "script (non-SYS4 header)"
    if ext in AUDIO_EXT or "Ogg" in magic_label or "RIFF" in magic_label:
        return "audio"
    if ext in IMAGE_EXT or "image" in magic_label or "texture" in magic_label:
        return "image"
    if ext in MOVIE_EXT or "MPEG" in magic_label:
        return "movie"
    if ext in TABLE_EXT:
        return "table"
    return "other"


def main() -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("--data", required=True, type=Path)
    ap.add_argument("--sample", type=int, default=5)
    ap.add_argument("--json", default=None)
    args = ap.parse_args()

    data: Path = args.data
    aai = data / "APPEND04.AAI"
    arcs, entries = load_catalog(aai)
    if len(arcs) != 1:
        sys.exit("APPEND04.AAI names %d archives, expected 1" % len(arcs))
    alf = data / arcs[0]
    alf_bytes = alf.stat().st_size

    records = []
    with alf.open("rb") as fh:
        for name, _arc_id, _fno, off, size in entries:
            fh.seek(off)
            head = fh.read(min(size, 16))
            label = sniff(head)
            records.append({
                "name": name, "offset": off, "size": size,
                "magic": head[:8].hex(" "), "magic_label": label,
                "kind": kind_of(name, label),
                "end": off + size,
            })

    # Reachability: every record must sit inside the archive, and the layer should tile it.
    outside = [r for r in records if r["end"] > alf_bytes]
    gaps = 0
    cursor = 0
    for r in sorted(records, key=lambda x: x["offset"]):
        if r["offset"] > cursor:
            gaps += 1
        cursor = max(cursor, r["end"])
    covered = sum(r["size"] for r in records)
    tail_free = alf_bytes - max(r["end"] for r in records)

    by_kind = Counter(r["kind"] for r in records)
    by_ext = Counter(("." + r["name"].rsplit(".", 1)[-1].lower()) if "." in r["name"] else "(none)"
                     for r in records)
    by_magic = Counter(r["magic_label"] for r in records)
    brain = Counter(r["kind"] for r in records)
    bytes_by_kind = Counter()
    for r in records:
        bytes_by_kind[r["kind"]] += r["size"]

    print("catalog      : %s -> %s" % (aai.name, arcs[0]))
    print("archive      : %d bytes" % alf_bytes)
    print("records      : %d ; index max end = %d ; outside archive = %d"
          % (len(records), max(r["end"] for r in records), len(outside)))
    print("coverage     : referenced %d bytes (%.2f%% of the archive), gap regions = %d, free tail = %d bytes"
          % (covered, 100.0 * covered / alf_bytes, gaps, tail_free))
    print()
    print("by kind      : %s" % dict(brain))
    print("by extension : %s" % dict(by_ext.most_common()))
    print("by magic     : %s" % dict(by_magic.most_common()))
    print("bytes by kind: %s" % dict(bytes_by_kind.most_common()))
    print()

    # Samples spread across the archive, and with different sizes, so a lucky offset cannot carry the proof.
    ordered = sorted(records, key=lambda r: r["offset"])
    picks = []
    n = args.sample
    if n > 0 and ordered:
        for k in range(n):
            picks.append(ordered[min(len(ordered) - 1, int((k + 0.5) * len(ordered) / n))])
    print("-- %d sampled records (spread over the archive, all cut from %s)" % (len(picks), arcs[0]))
    for r in picks:
        print("  %-26s off=%-9d size=%-8d magic=%-23s %-8s %s"
              % (r["name"], r["offset"], r["size"], r["magic"][:23], r["kind"], r["magic_label"]))
        if r["kind"] == "script":
            print("  %-26s   -> cut the slice and checked it starts with the AGE script magic"
                  % "")

    # The 30 loose $4$ files are separate from these 1767 records; say which is which.
    loose4 = sorted(p.name for p in data.iterdir() if p.name.startswith("$4$") and p.is_file())
    print()
    print("loose $4$ files on disk: %d (these are the same layer's files, loose-first wins at runtime)"
          % len(loose4))
    in_archive = {r["name"] for r in records}
    both = [n for n in loose4 if n in in_archive]
    print("  loose names that also have an archive record: %d" % len(both))

    # One representative per (kind, magic) group: a spread sample can miss a whole type, and the
    # point of sampling is that every type really comes out of the archive.
    groups = {}
    for r in records:
        groups.setdefault((r["kind"], r["magic_label"]), []).append(r)
    print()
    print("-- one representative per (kind, magic) group: %d groups" % len(groups))
    for (kind, label), rs in sorted(groups.items()):
        rs.sort(key=lambda x: x["size"])
        r = rs[len(rs) // 2]
        print("  %-26s off=%-9d size=%-8d magic=%-23s %-6s %s"
              % (r["name"], r["offset"], r["size"], r["magic"][:23], kind, label))

    if args.json:
        with open(args.json, "w", encoding="utf-8") as fh:
            json.dump({"archive": arcs[0], "archive_bytes": alf_bytes,
                       "records": records,
                       "by_kind": dict(brain), "by_extension": dict(by_ext),
                       "by_magic": dict(by_magic), "bytes_by_kind": dict(bytes_by_kind),
                       "loose4": loose4}, fh, ensure_ascii=False, indent=2)
        print("json -> %s" % args.json)
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
