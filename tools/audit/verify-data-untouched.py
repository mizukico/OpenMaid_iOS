#!/usr/bin/env python3
"""Proves the game data directory has not been modified since the audit baseline.

The data directory `F:\\download\\CKDDM` is read-only by project rule. This tool compares the
current state with fingerprints this audit took earlier (sizes and SHA-256 in
`DATA-VALIDATION-2026-12-02.md`, directory totals from `BASELINE-2026-12-02.md`), and it also
checks the cheapest possible signal that catches a write nobody hashed: **no file may carry a
modification or creation time after the moment the data was staged**.

    py -3 tools/audit/verify-data-untouched.py --data F:\\download\\CKDDM [--no-hash] [--json out.json]

Exit code 0 only when every check passes.

Baseline provenance:
  * SHA-256 + exact sizes of SYSTEM4.BIN / SYS4INI.BIN / DATA1-6.ALF / APPEND01-04.ALF were
    recorded by this audit at 19:15 on 2026-12-02 (now in DATA-VALIDATION-2026-12-02.md §2).
  * Directory totals (root 933 files / 5,462,362,395 B / 49 hidden; recursive 1890 /
    5,761,022,595 B) were recorded at 19:05 in BASELINE-2026-12-02.md.
  * The staging cutoff is the last timestamp the copy produced: 2026-12-02 13:49:24 local.
"""

from __future__ import annotations

import argparse
import hashlib
import json
import os
import sys
from datetime import datetime

# file -> (bytes, sha256) as measured on 2026-12-02 19:15
FINGERPRINT = {
    "SYSTEM4.BIN": (14400, "9e14182e50704b8464e5cbc66c38303fe236efa3c696af0e04504339caef342e"),
    "SYS4INI.BIN": (447630, "3b0d7671bf6a0c2b3aebbde4630ae0f143c58e21272202587aa3845491bc0277"),
    "DATA1.ALF": (635742734, "b7a9c2dd255b3f0ee687773964edf522703040bd519b4a9f2cb4797970243ae1"),
    "DATA2.ALF": (1681107129, "bf0561915a3a7ad5899a115a1eb03b8daf06e8a7690f5c2b046026110cc00295"),
    "DATA3.ALF": (242701957, "b1cc4f54dca80c3eba50bcb484e2ba3752caf18b20265ac9934c28aa86ae1dd4"),
    "DATA4.ALF": (851592429, "12c07a95c18f416492b164edc3a224f5eba5ac677e1b5bcfadad49ff953477dc"),
    "DATA5.ALF": (608887316, "24790e6baaf63911318d27cbca45c81410cc382934287defbe40b87dfe59be71"),
    "DATA6.ALF": (625964852, "c3596b84d37681bce2c5f1c2d4b5040347a232ebb0735475940775c5e424998d"),
    "APPEND01.ALF": (113265900, "f40cecddc5b9e5a2fefcc94b9e8a97dc58fd9bcfdc39e990cf1f7965136a7b62"),
    "APPEND02.ALF": (974975, "e2f31064eda381e4e04442517e1af12469c37182146d16354e0cfb4a2b793b02"),
    "APPEND03.ALF": (158335749, "12bf7807b6d5be82881553a0f986303f5e90df0ee8d435abe2e425cbae26e6fa"),
    "APPEND04.ALF": (288089324, "6775e872fa6a4371c66b13ac0a96c1e0791e406e2adbe9b88f57edd83bc847f7"),
}

# Smaller catalog files: only sizes were recorded before, so a size change is a failure and the
# hash is reported as the new reference (no earlier value to compare against).
SIZE_ONLY = {
    "APPEND01.AAI": 18232,
    "APPEND02.AAI": 1514,
    "APPEND03.AAI": 20099,
    "APPEND04.AAI": 37076,
}

# Recorded modification times of the files that had one before staging (the copy preserved them).
MTIME_EXPECT = {
    "SYSTEM4.BIN": "2016-06-29 17:54:06",
    "SYS4INI.BIN": "2012-04-09 21:51:22",
    "APPEND01.AAI": "2012-04-09 21:28:10",
    "APPEND01.ALF": "2012-04-09 21:28:10",
    "APPEND02.AAI": "2012-04-16 17:30:38",
    "APPEND02.ALF": "2012-04-16 17:30:36",
    "APPEND03.AAI": "2012-07-13 17:11:14",
    "APPEND03.ALF": "2012-07-13 17:11:14",
    "APPEND04.AAI": "2012-09-19 12:31:42",
    "APPEND04.ALF": "2012-09-19 12:31:40",
}

# Nothing may be touched after the staging copy finished.
STAGING_CUTOFF = datetime(2026, 12, 2, 13, 50, 0)

TOTALS_ROOT = (933, 5462362395, 49)      # files, bytes, hidden files
TOTALS_RECURSIVE = (1890, 5761022595)    # files, bytes


def sha256_of(path: str) -> str:
    h = hashlib.sha256()
    with open(path, "rb") as fh:
        while True:
            chunk = fh.read(1 << 20)
            if not chunk:
                break
            h.update(chunk)
    return h.hexdigest()


def main() -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("--data", required=True)
    ap.add_argument("--no-hash", action="store_true", help="skip SHA-256 (sizes, mtimes and totals only)")
    ap.add_argument("--json", default=None)
    args = ap.parse_args()

    root = args.data
    if not os.path.isdir(root):
        print("FAIL not a directory: %s" % root)
        return 2

    rows = []
    diffs = []

    def check(name, ok, detail):
        rows.append({"check": name, "ok": bool(ok), "detail": detail})
        print("%-4s %-46s %s" % ("PASS" if ok else "FAIL", name, detail))
        if not ok:
            diffs.append((name, detail))

    # ---- 1. the twelve fingerprinted files: size always, hash unless --no-hash
    for name, (size, digest) in sorted(FINGERPRINT.items()):
        path = os.path.join(root, name)
        if not os.path.isfile(path):
            check("file %s" % name, False, "missing")
            continue
        got_size = os.path.getsize(path)
        check("size %s" % name, got_size == size,
              "%d bytes (baseline %d)" % (got_size, size))
        if not args.no_hash and got_size == size:
            got = sha256_of(path)
            check("sha256 %s" % name, got == digest,
                  "%s…%s (baseline %s…)" % (got[:12], got[-8:], digest[:12]))

    # ---- 2. catalog files: size known, hash recorded now as the new reference
    for name, size in sorted(SIZE_ONLY.items()):
        path = os.path.join(root, name)
        if not os.path.isfile(path):
            check("file %s" % name, False, "missing")
            continue
        got_size = os.path.getsize(path)
        check("size %s" % name, got_size == size, "%d bytes (baseline %d)" % (got_size, size))
        if not args.no_hash:
            print("     sha256 %-16s %s (recorded now; no earlier value)" % (name, sha256_of(path)))

    # ---- 3. mtimes of the files whose original timestamp was recorded
    for name, expect in sorted(MTIME_EXPECT.items()):
        path = os.path.join(root, name)
        if not os.path.isfile(path):
            continue
        got = datetime.fromtimestamp(os.path.getmtime(path)).strftime("%Y-%m-%d %H:%M:%S")
        check("mtime %s" % name, got == expect, "%s (baseline %s)" % (got, expect))

    # ---- 4. nobody wrote anything after staging
    file_count = 0
    byte_count = 0
    hidden = 0
    offenders = []
    root_files = 0
    root_bytes = 0
    for cur, _dirs, files in os.walk(root):
        for name in files:
            path = os.path.join(cur, name)
            try:
                st = os.stat(path)
            except OSError as exc:
                offenders.append((path, "stat failed: %s" % exc, ""))
                continue
            file_count += 1
            byte_count += st.st_size
            attributes = getattr(st, "st_file_attributes", 0)
            in_root = os.path.dirname(os.path.abspath(path)) == os.path.abspath(root)
            if in_root and attributes & 0x2:
                hidden += 1
            if in_root:
                root_files += 1
                root_bytes += st.st_size
            m = datetime.fromtimestamp(st.st_mtime)
            c = datetime.fromtimestamp(st.st_ctime)
            if m > STAGING_CUTOFF:
                offenders.append((path, "mtime %s" % m, "after staging"))
            if c > STAGING_CUTOFF:
                offenders.append((path, "ctime %s" % c, "created/replaced after staging"))

    check("no file modified after %s" % STAGING_CUTOFF.strftime("%Y-%m-%d %H:%M"),
          not offenders, "%d offender(s)" % len(offenders))
    for path, what, why in offenders[:20]:
        print("     %s  %s (%s)" % (os.path.relpath(path, root), what, why))

    # ---- 5. directory totals
    check("root file count", root_files == TOTALS_ROOT[0], "%d (baseline %d)" % (root_files, TOTALS_ROOT[0]))
    check("root byte total", root_bytes == TOTALS_ROOT[1], "%d (baseline %d)" % (root_bytes, TOTALS_ROOT[1]))
    check("root hidden files", hidden == TOTALS_ROOT[2], "%d (baseline %d)" % (hidden, TOTALS_ROOT[2]))
    check("recursive file count", file_count == TOTALS_RECURSIVE[0], "%d (baseline %d)" % (file_count, TOTALS_RECURSIVE[0]))
    check("recursive byte total", byte_count == TOTALS_RECURSIVE[1], "%d (baseline %d)" % (byte_count, TOTALS_RECURSIVE[1]))

    failed = [r for r in rows if not r["ok"]]
    verdict = "PASS" if not failed else "FAIL"
    print()
    print("checks=%d pass=%d fail=%d" % (len(rows), len(rows) - len(failed), len(failed)))
    print("RESULT: %s  data=%s  hash=%s" % (verdict, os.path.abspath(root), "off" if args.no_hash else "on"))
    if diffs:
        print("differences:")
        for name, detail in diffs:
            print("  - %s: %s" % (name, detail))

    if args.json:
        with open(args.json, "w", encoding="utf-8") as fh:
            json.dump({"data": os.path.abspath(root), "verdict": verdict,
                       "checks": rows, "differences": diffs,
                       "totals": {"root_files": root_files, "root_bytes": root_bytes,
                                  "hidden": hidden, "files": file_count, "bytes": byte_count}},
                      fh, ensure_ascii=False, indent=2)
        print("json -> %s" % args.json)

    return 0 if not failed else 1


if __name__ == "__main__":
    raise SystemExit(main())
