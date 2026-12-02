#!/usr/bin/env python3
"""Counts the SYS4 script layer of an AGE game directory, per directory, read-only.

Why per directory: a translation patch backups or adds files in subdirectories, so a single
recursive count mixes "the game ships these scripts" with "a patch parked copies of them here".
The numbers this prints are meant to replace hand counts in GAME-DATA.md, so every number is
also available as JSON for a diff.

    py -3 tools/audit/count-sys4-bins.py --data F:\\download\\CKDDM [--json out.json]

Read-only by construction: it opens nothing but the directory entries and uses the stat sizes.
"""

import argparse
import json
import os
import re
import sys
from collections import Counter, OrderedDict

PREFIX = re.compile(r"^\$(\d+)\$")


def walk_stats(root, scope):
    """Returns {(relative dir): [(name, size, err, hidden)]} plus file/byte totals.

    scope "root" counts only the files sitting directly in the game directory, "all" also walks
    the patch/backup subdirectories. Hidden files are always counted: the game's own patches mark
    some data files hidden on Windows, and an enumeration that skips them under-counts the game.
    """
    out = OrderedDict()
    total_files = 0
    total_bytes = 0
    hidden_files = 0

    def add_dir(cur):
        nonlocal total_files, total_bytes, hidden_files
        rel = os.path.relpath(cur, root)
        rel = "." if rel == "." else rel.replace(os.sep, "/")
        entries = []
        try:
            names = sorted(os.listdir(cur))
        except OSError:
            names = []
        for name in names:
            path = os.path.join(cur, name)
            if not os.path.isfile(path):
                continue
            hidden = False
            try:
                hidden = bool(getattr(os.stat(path), "st_file_attributes", 0) & 0x2)
            except OSError:
                pass
            try:
                size = os.stat(path).st_size
            except OSError as exc:
                entries.append((name, -1, str(exc), hidden))
                continue
            entries.append((name, size, None, hidden))
            total_files += 1
            total_bytes += size
            if hidden:
                hidden_files += 1
        out[rel] = entries

    if scope == "root":
        add_dir(root)
    else:
        for cur, dirs, _files in os.walk(root):
            dirs.sort()
            add_dir(cur)

    return out, total_files, total_bytes, hidden_files


def ext_of(name):
    base = name.lower()
    if "." not in base:
        return "(none)"
    return base.rsplit(".", 1)[1]


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--data", required=True)
    ap.add_argument("--json", default=None)
    ap.add_argument("--scope", choices=["root", "all"], default="root",
                    help="root = files directly in the game directory (default); all = include patch/backup subdirectories")
    args = ap.parse_args()

    root = args.data
    if not os.path.isdir(root):
        sys.exit("not a directory: " + root)

    tree, total_files, total_bytes, hidden_files = walk_stats(root, args.scope)

    report = {
        "root": os.path.abspath(root),
        "scope": args.scope,
        "total_files": total_files,
        "total_bytes": total_bytes,
        "total_gib": round(total_bytes / 1024 ** 3, 3),
        "hidden_files": hidden_files,
        "by_extension": {},
        "bin_by_directory": {},
        "prefixed_by_directory": {},
    }

    ext_count = Counter()
    ext_bytes = Counter()
    for rel, entries in tree.items():
        for name, size, _err, _hidden in entries:
            ext = ext_of(name)
            ext_count[ext] += 1
            ext_bytes[ext] += max(size, 0)

    for ext, count in sorted(ext_count.items(), key=lambda kv: (-kv[1], kv[0])):
        report["by_extension"][ext] = {"files": count, "bytes": ext_bytes[ext]}

    # .BIN and the $N$ prefix, per directory, with and without the hidden files.
    grand_bin = 0
    grand_prefixed = Counter()
    hidden_bin = 0
    hidden_prefixed = Counter()
    for rel, entries in tree.items():
        bins = [e for e in entries if ext_of(e[0]) == "bin"]
        prefixed = Counter()
        prefixed_hidden = Counter()
        for name, _s, _e, hidden in bins:
            m = PREFIX.match(name)
            if m:
                prefixed["$%s$" % m.group(1)] += 1
                if hidden:
                    prefixed_hidden["$%s$" % m.group(1)] += 1
        report["bin_by_directory"][rel] = {
            "bin_total": len(bins),
            "bin_hidden": sum(1 for e in bins if e[3]),
            "prefixed_total": sum(prefixed.values()),
            "prefixed_hidden": sum(prefixed_hidden.values()),
            "prefixed": dict(sorted(prefixed.items())),
            "prefixed_visible": dict(sorted((k, prefixed[k] - prefixed_hidden.get(k, 0))
                                            for k in prefixed)),
        }
        grand_bin += len(bins)
        hidden_bin += sum(1 for e in bins if e[3])
        grand_prefixed.update(prefixed)
        hidden_prefixed.update(prefixed_hidden)

    report["bin_total_all_dirs"] = grand_bin
    report["bin_hidden_all_dirs"] = hidden_bin
    report["prefixed_all_dirs"] = dict(sorted(grand_prefixed.items()))
    report["prefixed_hidden_all_dirs"] = dict(sorted(hidden_prefixed.items()))
    report["prefixed_all_dirs_total"] = sum(grand_prefixed.values())
    report["prefixed_hidden_all_dirs_total"] = sum(hidden_prefixed.values())

    print("root        : %s  (scope=%s)" % (report["root"], args.scope))
    print("files/bytes : %d / %d (%.3f GiB), hidden files counted: %d"
          % (total_files, total_bytes, report["total_gib"], hidden_files))
    print()
    print("%-12s %8s %12s" % ("ext", "files", "bytes"))
    for ext, d in report["by_extension"].items():
        print("%-12s %8d %12d" % (ext, d["files"], d["bytes"]))
    print()
    print("%-52s %6s %6s  %s" % ("directory", ".BIN", "$N$", "breakdown (hidden in parentheses)"))
    for rel, d in report["bin_by_directory"].items():
        if d["bin_total"] == 0:
            continue
        vis = " ".join("%s=%d" % (k, v) for k, v in d["prefixed_visible"].items())
        print("%-52s %6d %6d  %s  hidden: %d .BIN / %d $N$"
              % (rel, d["bin_total"], d["prefixed_total"], vis,
                 d["bin_hidden"], d["prefixed_hidden"]))
    print()
    print(".BIN all directories : %d (hidden %d)" % (grand_bin, hidden_bin))
    print("$N$  all directories : %d  %s  (hidden %d: %s)"
          % (sum(grand_prefixed.values()),
             " ".join("%s=%d" % kv for kv in sorted(grand_prefixed.items())),
             sum(hidden_prefixed.values()),
             " ".join("%s=%d" % kv for kv in sorted(hidden_prefixed.items()))))
    visible_prefixed = sum(v - hidden_prefixed.get(k, 0) for k, v in grand_prefixed.items())
    print("$N$  visible only    : %d  %s"
          % (visible_prefixed,
             " ".join("%s=%d" % (k, v - hidden_prefixed.get(k, 0))
                      for k, v in sorted(grand_prefixed.items()))))

    if args.json:
        with open(args.json, "w", encoding="utf-8") as fh:
            json.dump(report, fh, ensure_ascii=False, indent=2)
        print("json -> %s" % args.json)

    return 0


if __name__ == "__main__":
    raise SystemExit(main())
