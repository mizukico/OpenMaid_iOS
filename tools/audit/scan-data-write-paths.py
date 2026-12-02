#!/usr/bin/env python3
"""Finds team scripts that could write into the read-only game data directory.

The rule is one line: the game data (`F:\\download\\CKDDM`) is opened with "rb" and nothing else.
That rule is easy to state and easy to break — #W80 自查时发现自己的脚本里就出现过一行以 "ab"
打开归档的代码（跑之前删掉了）。This scan makes the rule checkable instead of remembered.

It looks for, in every script under the given roots:

  HARD    a write-mode call whose own line names the data directory ("F:\\\\download", "CKDDM",
          "CKDDM" with any case). Definitely a violation if it ever runs.
  TAINT   a write-mode call whose target uses a variable that this file derived from the data
          directory (e.g. `root = args.data` … `open(os.path.join(root, name), "wb")`).
  REVIEW  a write-mode call in a file that mentions the data directory somewhere else. Not proof
          of a violation (most tools write their own JSON report), but a human should look.

    py -3 tools/audit/scan-data-write-paths.py [--roots "D:\\Open-work\\bots;D:\\Open-work\\openmaid\\internal"]
                                               [--data-marker CKDDM] [--json out.json]

Read-only itself. Exit code 1 when HARD or TAINT is non-empty.
"""

from __future__ import annotations

import argparse
import json
import os
import re
import sys

SUFFIXES = {".py", ".ps1", ".cs", ".sh", ".bat", ".cmd", ".js", ".ts"}

# Ways a script can open something for writing.
WRITE_PATTERNS = [
    re.compile(r"""open\s*\([^)]*["'](?:ab|wb|rb\+|wb\+|w\+|a\+|xb|x\+)["']"""),
    re.compile(r"""Mode\s*=\s*["'](?:ab|wb|w|a|r\+|a\+)["']"""),          # .NET-ish keyword arg
    re.compile(r"""\.write_bytes\s*\("""),
    re.compile(r"""\.write_text\s*\("""),
    re.compile(r"""File\.WriteAll(?:Text|Bytes|Lines)"""),
    re.compile(r"""File\.Open\s*\([^)]*FileMode\.(?:Append|Create|CreateNew|OpenOrCreate|Truncate)"""),
    re.compile(r"""new\s+FileStream\s*\([^)]*FileMode\.(?:Append|Create|CreateNew|OpenOrCreate|Truncate)"""),
    re.compile(r"""FileAccess\.(?:Write|ReadWrite)"""),
    re.compile(r"""FileMode\.(?:Append|Create|CreateNew|OpenOrCreate|Truncate)"""),

    re.compile(r"""shutil\.(?:copy|copy2|copyfile|move)\s*\("""),
    re.compile(r"""os\.(?:remove|unlink|rename|replace|rmdir)\s*\("""),
    re.compile(r"""\.Delete\s*\("""),
    re.compile(r"""Directory\.(?:Delete|Move)\s*\("""),
    re.compile(r"""\b(?:Set-Content|Add-Content|Out-File|Copy-Item|Move-Item|Remove-Item|New-Item)\b"""),
    re.compile(r"""fopen\s*\([^)]*["'](?:ab|wb|w|a)["']"""),
    re.compile(r""">>\s*["']?[^"']*CKDDM"""),
]

DATA_MARKERS = ["F:\\download", "F:/download", "F:\\\\download", "CKDDM"]

# A line that derives a path from the data directory. Used to propagate taint to a variable name.
DERIVE = re.compile(r"""([A-Za-z_][A-Za-z0-9_]*)\s*=\s*(?:os\.path\.abspath\()?\s*(?:args\.data|opts\.data|data_dir|dataDir|gameDir|gamesRoot|args\.game)""")


def scan_file(path: str):
    try:
        with open(path, "r", encoding="utf-8", errors="replace") as fh:
            lines = fh.readlines()
    except OSError:
        return None
    text = "".join(lines)
    mentions_data = any(m.lower() in text.lower() for m in DATA_MARKERS)
    if not mentions_data:
        return None

    tainted = set()
    for line in lines:
        m = DERIVE.search(line)
        if m:
            tainted.add(m.group(1))

    hard, taint, review = [], [], []
    for number, line in enumerate(lines, 1):
        if not any(p.search(line) for p in WRITE_PATTERNS):
            continue
        lowered = line.lower()
        names_data = any(m.lower() in lowered for m in DATA_MARKERS)
        uses_tainted = any(re.search(r"\b%s\b" % re.escape(v), line) for v in tainted)
        entry = {"file": path, "line": number, "code": line.strip()[:200]}
        if names_data:
            hard.append(entry)
        elif uses_tainted:
            taint.append(entry)
        else:
            review.append(entry)
    return {"file": path, "lines": len(lines), "tainted": sorted(tainted),
            "hard": hard, "taint": taint, "review": review}


def main() -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("--roots", default="D:\\Open-work\\bots;D:\\Open-work\\openmaid\\internal")
    ap.add_argument("--json", default=None)
    args = ap.parse_args()

    roots = [r for r in args.roots.split(";") if r]
    results = {}
    scanned = 0
    for root in roots:
        if not os.path.isdir(root):
            print("skip missing root: %s" % root)
            continue
        for cur, dirs, files in os.walk(root):
            dirs[:] = [d for d in dirs if d not in {".git", "bin", "obj", "__pycache__", "node_modules", "stage"}]
            for name in files:
                if os.path.splitext(name)[1].lower() not in SUFFIXES:
                    continue
                scanned += 1
                result = scan_file(os.path.join(cur, name))
                if result:
                    results[result["file"]] = result

    hard = [e for r in results.values() for e in r["hard"]]
    taint = [e for r in results.values() for e in r["taint"]]
    review = [e for r in results.values() for e in r["review"]]

    print("scanned %d script files under %s" % (scanned, ", ".join(roots)))
    print("files mentioning the data directory: %d" % len(results))
    print()
    for label, hits in (("HARD (write call naming the data dir)", hard),
                        ("TAINT (write call on a path derived from the data dir)", taint),
                        ("REVIEW (write call in a file that also mentions the data dir)", review)):
        print("%s: %d" % (label, len(hits)))
        for h in hits:
            print("   %s:%d  %s" % (os.path.relpath(h["file"], os.path.commonpath(roots)) if len(roots) == 1 else h["file"],
                                    h["line"], h["code"]))
    verdict = "PASS" if not (hard or taint) else "FAIL"
    print()
    print("RESULT: %s (hard=%d taint=%d review=%d)" % (verdict, len(hard), len(taint), len(review)))

    if args.json:
        with open(args.json, "w", encoding="utf-8") as fh:
            json.dump({"roots": roots, "scanned": scanned, "verdict": verdict,
                       "hard": hard, "taint": taint, "review": review}, fh, ensure_ascii=False, indent=2)
        print("json -> %s" % args.json)
    return 0 if verdict == "PASS" else 1


if __name__ == "__main__":
    raise SystemExit(main())
