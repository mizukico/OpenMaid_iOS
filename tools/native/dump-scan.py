#!/usr/bin/env python3
"""Find candidate Chinese text in a process memory dump. Read-only; writes nothing but reports.

    python3 tools/native/dump-scan.py dump1.DMP [dump2.DMP ...] [--min-len 4] [--min-count 1]
        [--out candidates.tsv] [--json candidates.json] [--selftest]

The patch (ZodGame.DLL) decrypts its translations into the game process at run time, so a dump is
the only place they exist in plaintext. This scanner reports **candidates**, not translations:

  * a run of GBK double-byte characters whose decoded characters are all in a common-hanzi list
    (random bytes almost never produce such runs — the expected count is printed per file);
  * the same for UTF-16LE, since some Windows text is wide;
  * duplicates are merged and counted; the table is sorted by count, then length.

Nothing here knows any specific game text. The dump and the output stay on the local machine;
they are not part of the repository.
"""

from __future__ import annotations

import argparse
import json
import math
import sys
import random
import tempfile
from collections import Counter
from pathlib import Path

HERE = Path(__file__).resolve().parent
DEFAULT_HANZI = HERE / "common-hanzi-3656.txt"

# Punctuation that may appear inside a text run; it does not count toward the hanzi minimum but does
# not break the run either (a real sentence contains it).
PUNCT = set("，。！？、；：“”‘’（）《》〈〉…—～·「」『』【】〔〕,.!?;:\"'()[]- ")


def load_hanzi(path: Path) -> set[str]:
    text = path.read_text(encoding="utf-8").strip()
    return set(text)


def gbk_density(hanzi: set[str]) -> tuple[float, int]:
    """P(a random byte pair is a valid GBK pair decoding to a common hanzi)."""
    total = 0
    common = 0
    for lead in range(0x81, 0xFF):
        for trail in range(0x40, 0xFF):
            if trail == 0x7F:
                continue
            total += 1
            try:
                if bytes([lead, trail]).decode("gbk") in hanzi:
                    common += 1
            except UnicodeDecodeError:
                pass
    return common / (65536.0), total


def scan_gbk(data: bytes, hanzi: set[str], min_len: int):
    runs = []
    i, n = 0, len(data)
    chars: list[str] = []
    start = 0
    while i < n:
        b = data[i]
        if 0x81 <= b <= 0xFE and i + 1 < n and 0x40 <= data[i + 1] <= 0xFE and data[i + 1] != 0x7F:
            try:
                ch = bytes([b, data[i + 1]]).decode("gbk")
            except UnicodeDecodeError:
                ch = None
            if ch and (ch in hanzi or ch in PUNCT):
                if not chars:
                    start = i
                chars.append(ch)
                i += 2
                continue
        else:
            ch = chr(b) if 0x20 <= b < 0x7F else None
            if ch and ch in PUNCT and chars:
                chars.append(ch)
                i += 1
                continue
        if chars:
            text = "".join(chars)
            if sum(1 for c in text if c in hanzi) >= min_len:
                runs.append((start, text))
            chars = []
        i += 1
    if chars:
        text = "".join(chars)
        if sum(1 for c in text if c in hanzi) >= min_len:
            runs.append((start, text))
    return runs


def scan_utf16le(data: bytes, hanzi: set[str], min_len: int):
    runs = []
    i, n = 0, len(data)
    chars: list[str] = []
    start = 0
    while i + 1 < n:
        ch = data[i] | (data[i + 1] << 8)
        c = chr(ch)
        if ch in (0x4E00, ) or 0x4E00 <= ch <= 0x9FFF or c in PUNCT:
            if not chars:
                start = i
            chars.append(c)
            i += 2
            continue
        if chars:
            text = "".join(chars)
            if sum(1 for x in text if x in hanzi) >= min_len:
                runs.append((start, text))
            chars = []
        i += 2
    return runs


def scan_file(path: Path, hanzi: set[str], min_len: int, density: float):
    data = path.read_bytes()
    expected = len(data) * (density ** min_len)
    found = scan_gbk(data, hanzi, min_len) + scan_utf16le(data, hanzi, min_len)
    return data, found, expected


def selftest() -> int:
    hanzi = load_hanzi(DEFAULT_HANZI)
    density, total = gbk_density(hanzi)
    known = ["这是测试用的中文文本", "装备强化成功率提升", "商店里卖的是药水", "地图北边有隐藏道路"]
    rng = random.Random(1234)
    noise = bytes(rng.randrange(256) for _ in range(200_000))
    blob = bytearray(noise)
    offsets = []
    for text in known:
        offsets.append(len(blob))
        blob += text.encode("gbk") + b"\x00\x00"
    blob += noise
    with tempfile.TemporaryDirectory() as tmp:
        path = Path(tmp) / "fake.DMP"
        path.write_bytes(blob)
        _, found, expected = scan_file(path, hanzi, 4, density)
    texts = {t for _, t in found}
    hit = [t for t in known if t in texts]
    print(f"selftest: p(pair)={density:.5f} over {total} pairs; expected noise runs(>=4)={expected:.3f}")
    print(f"selftest: known found {len(hit)}/{len(known)}; total candidates={len(found)}")
    for _, t in found[:20]:
        print(f"  {t}")
    return 0 if len(hit) == len(known) else 1


def main() -> int:
    ap = argparse.ArgumentParser(description=__doc__)
    ap.add_argument("dumps", nargs="*", type=Path)
    ap.add_argument("--hanzi", type=Path, default=DEFAULT_HANZI)
    ap.add_argument("--min-len", type=int, default=4)
    ap.add_argument("--min-count", type=int, default=1)
    ap.add_argument("--out", type=Path)
    ap.add_argument("--json", type=Path)
    ap.add_argument("--selftest", action="store_true")
    args = ap.parse_args()

    if args.selftest:
        return selftest()
    if not args.dumps:
        ap.error("give at least one .DMP file")

    hanzi = load_hanzi(args.hanzi)
    density, total_pairs = gbk_density(hanzi)

    merged: dict[str, dict] = {}
    for path in args.dumps:
        _, found, expected = scan_file(path, hanzi, args.min_len, density)
        size = path.stat().st_size
        print(f"{path.name}: {size:,} B, candidates={len(found)}, "
              f"random-hit expectation (len>={args.min_len}) ≈ {expected:.2f}")
        for offset, text in found:
            entry = merged.setdefault(text, {"count": 0, "first": [], "len": len(text)})
            entry["count"] += 1
            if len(entry["first"]) < 3:
                entry["first"].append(offset)

    rows = [(v["count"], v["len"], text, v["first"]) for text, v in merged.items()
            if v["count"] >= args.min_count]
    rows.sort(key=lambda r: (-r[0], -r[1], r[2]))

    if args.out:
        with args.out.open("w", encoding="utf-8", newline="") as handle:
            handle.write("count\tlength\ttext\tfirst_offsets\n")
            for count, length, text, firsts in rows:
                handle.write(f"{count}\t{length}\t{text}\t{','.join(str(o) for o in firsts)}\n")
    if args.json:
        args.json.write_text(json.dumps(
            [{"count": c, "length": l, "text": t, "first_offsets": f} for c, l, t, f in rows],
            ensure_ascii=False, indent=1), encoding="utf-8")

    print(f"total candidates: {len(rows)} (min-len {args.min_len}, min-count {args.min_count})")
    for length in (4, 6, 8):
        print(f"random-hit expectation per 1 GB dump at min-len {length}: "
              f"{1_073_741_824 * density ** length:.1f}")
    print("hint: real dumps are mostly noise at min-len 4; use --min-len 6 --min-count 2 "
          "for a reviewable table, or keep 4 and let dump-align.py score.")
    for count, length, text, _ in rows[:30]:
        print(f"  {count:>4}× {length:>3}  {text[:60]}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
