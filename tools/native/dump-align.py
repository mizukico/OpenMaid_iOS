#!/usr/bin/env python3
"""Align candidate Chinese strings (from a memory dump) to the Japanese source strings.

    python3 tools/native/dump-align.py --candidates candidates.tsv --jp-bin SC0010.BIN [SC0200.BIN ...]
        --sys4load upstream/tools/sys4load.py --out translation.tsv [--low 0.55]

The dump scanner reports candidates in no particular order; this tool guesses which Japanese line
each candidate translates by combining four signals:

  * length similarity (Chinese and Japanese render the same line at similar length);
  * shared tokens — digit runs, punctuation, and proper-noun kanji that survive translation;
  * order — both sides are read in file order, so a candidate near the matching rank is likelier.

Output is a TSV with a confidence per row; rows below ``--low`` are written to a second file for
human review. It never invents text: an unmatched Japanese line stays empty.
"""

from __future__ import annotations

import argparse
import math
import re
import subprocess
import sys
from pathlib import Path

CJK = re.compile(r"[\u4e00-\u9fff\u3400-\u4dbf]")
KANA = re.compile(r"[\u3040-\u30ff]")
DIGITS = re.compile(r"\d+")
PUNCT = set("，。！？、；：“”‘’（）《》〈〉…—～·「」『』【】〔〕,.!?;:\"'()[]-")
STRING_LINE = re.compile(r"\[0x[0-9a-f]+ @file 0x([0-9a-f]+)\] \(\d+dw\) '(.*)'\s*$")


def read_candidates(path: Path) -> list[str]:
    """Texts ordered by where they first appear in the dump (the TSV keeps the offsets)."""
    rows = []
    for position, line in enumerate(path.read_text(encoding="utf-8").splitlines()):
        if not line.strip():
            continue
        parts = line.split("\t")
        if len(parts) >= 4 and parts[0].isdigit():
            offsets = parts[3].split(",")
            try:
                first = int(offsets[0])
            except ValueError:
                first = position
            rows.append((first, position, parts[2].strip()))
        else:
            rows.append((position, position, line.strip()))
    rows.sort()
    return [text for _, _, text in rows]


def read_japanese(bins: list[Path], sys4load: Path) -> list[tuple[str, str, str]]:
    """(file, offset, text) in file order."""
    rows: list[tuple[str, str, str]] = []
    for path in bins:
        result = subprocess.run(
            [sys.executable, str(sys4load), str(path), "--strings"],
            capture_output=True, text=True, encoding="utf-8", errors="replace")
        if result.returncode != 0:
            raise SystemExit(f"sys4load failed for {path}: {result.stderr[:400]}")
        for line in result.stdout.splitlines():
            m = STRING_LINE.search(line)
            if not m:
                continue
            text = m.group(2)
            if len(CJK.findall(text)) < 4:
                continue
            rows.append((path.name, m.group(1), text))
    return rows


def norm_rank(index: int, total: int) -> float:
    return index / max(1, total - 1)


def score(jp: str, zh: str, jp_rank: float, zh_rank: float) -> float:
    len_sim = math.exp(-abs(len(zh) - len(jp)) / max(1, len(jp)))
    d1, d2 = DIGITS.findall(jp), DIGITS.findall(zh)
    if d1 or d2:
        inter = len(set(d1) & set(d2))
        union = len(set(d1) | set(d2)) or 1
        digit_sim = inter / union
    else:
        digit_sim = 1.0
    p1 = sum(1 for c in jp if c in PUNCT)
    p2 = sum(1 for c in zh if c in PUNCT)
    punct_sim = 1.0 - abs(p1 - p2) / max(1, p1 + p2) if (p1 or p2) else 0.5
    k1, k2 = set(CJK.findall(jp)), set(CJK.findall(zh))
    kanji_sim = len(k1 & k2) / len(k1 | k2) if (k1 | k2) else 0.0
    rank_sim = 1.0 - abs(jp_rank - zh_rank)
    return (0.35 * len_sim + 0.15 * digit_sim + 0.10 * punct_sim
            + 0.20 * kanji_sim + 0.20 * rank_sim)


def align(jp_rows, candidates, window: int, low: float):
    used = [False] * len(candidates)
    total = len(jp_rows)
    out = []
    for index, (name, offset, jp) in enumerate(jp_rows):
        jp_rank = norm_rank(index, total)
        expected = round(jp_rank * max(0, len(candidates) - 1))
        lo = max(0, expected - window)
        hi = min(len(candidates) - 1, expected + window)
        best = None
        spread = 0.0
        for ci in range(lo, hi + 1):
            if used[ci]:
                continue
            zh_rank = norm_rank(ci, len(candidates))
            value = score(jp, candidates[ci], jp_rank, zh_rank)
            if best is None or value > best[0]:
                if best is not None:
                    spread = max(spread, best[0] - value)
                best = (value, ci)
        if best is None:
            out.append((name, offset, jp, "", 0.0))
            continue
        value, ci = best
        used[ci] = True
        out.append((name, offset, jp, candidates[ci], value))
    return out


def selftest() -> int:
    # 10 synthetic pairs: deliberately different lengths/tokens; decoys are other plausible lines.
    pairs = [
        ("「そう簡単に突破できると思わないで下さい！」", "「别以为这么容易就能突破！」"),
        ("魔導兵器の光が空を裂いた", "魔导兵器的光撕裂了天空"),
        ("ヴァイスハイト様、ご報告いたします", "维伊斯海特大人，向您报告"),
        ("薬草を3つ集めてきてください", "请收集3株药草"),
        ("北の森には危険な魔物がいる", "北边的森林里有危险的魔物"),
        ("この剣は攻撃力が+12される", "这把剑攻击力+12"),
        ("街の東にある鍛冶屋へ行こう", "去城镇东边的铁匠铺吧"),
        ("皇帝陛下からの条件を受け入れる", "接受皇帝陛下的条件"),
        ("「なぜここにいるのですか？」", "「你为什么在这里？」"),
        ("戦闘終了後、報酬を確認してください", "战斗结束后请确认报酬"),
    ]
    decoys = ["道具店里卖的", "今天天气不错", "再试着搭话一次",
              "打开地图确认", "读取存档"]
    candidates = []
    for jp, zh in pairs:
        candidates.append(zh)
    for i, d in enumerate(decoys):
        candidates.insert((i + 1) * 2, d)
    jp_rows = [(f"SC{i:04d}.BIN", "0x0", jp) for i, (jp, _) in enumerate(pairs)]
    result = align(jp_rows, candidates, window=6, low=0.55)
    correct = sum(1 for (_, _, _, zh, _), (_, expect) in zip(result, pairs) if zh == expect)
    print(f"selftest: {correct}/{len(pairs)} aligned to the intended translation")
    for (name, off, jp, zh, conf), (_, expect) in zip(result, pairs):
        mark = "OK " if zh == expect else "BAD"
        print(f"  {mark} {conf:.3f} {jp[:22]:<24} -> {zh}")
    return 0 if correct == len(pairs) else 1


def main() -> int:
    ap = argparse.ArgumentParser(description=__doc__)
    ap.add_argument("--candidates", type=Path)
    ap.add_argument("--jp-bin", nargs="*", type=Path, default=[])
    ap.add_argument("--sys4load", type=Path, default=Path("upstream/tools/sys4load.py"))
    ap.add_argument("--out", type=Path)
    ap.add_argument("--low", type=float, default=0.55)
    ap.add_argument("--window", type=int, default=60)
    ap.add_argument("--selftest", action="store_true")
    args = ap.parse_args()

    if args.selftest:
        return selftest()
    if not args.candidates or not args.jp_bin:
        ap.error("need --candidates and at least one --jp-bin")

    candidates = read_candidates(args.candidates)
    jp_rows = read_japanese(args.jp_bin, args.sys4load)
    result = align(jp_rows, candidates, args.window, args.low)

    good = [r for r in result if r[4] >= args.low]
    low = [r for r in result if 0 < r[4] < args.low]
    none = [r for r in result if r[4] == 0]
    if args.out:
        args.out.write_text(
            "".join(f"{n}\t{o}\t{jp}\t{zh}\t{c:.3f}\n" for n, o, jp, zh, c in good),
            encoding="utf-8")
        args.out.with_suffix(".low.tsv").write_text(
            "".join(f"{n}\t{o}\t{jp}\t{zh}\t{c:.3f}\n" for n, o, jp, zh, c in low),
            encoding="utf-8")
    print(f"aligned: {len(good)} confident (>= {args.low}), {len(low)} low-confidence, "
          f"{len(none)} unmatched of {len(result)} Japanese lines, {len(candidates)} candidates")
    for n, o, jp, zh, c in good[:5]:
        print(f"  {c:.3f} {jp[:30]} -> {zh[:30]}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
