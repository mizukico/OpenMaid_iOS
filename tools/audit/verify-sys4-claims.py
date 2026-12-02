#!/usr/bin/env python3
"""Checks the two byte-level claims made about the SYS4 data, independently of any tool.

Claim 1 (identity): SYSTEM4.BIN carries ASCII "SYS4438" at offset 0x0, and that is its only
                    occurrence; among the script-sized files of the directory it is the only
                    file that names the engine at all.
Claim 2 (text)    : SC0000.BIN, 20 bytes at offset 0x373FC, XOR 0xFF, decodes as GBK to
                    「被鲜红的远海怀抱着」.

    py -3 tools/audit/verify-sys4-claims.py --data F:\\download\\CKDDM

Read-only. Exit code 0 only when every claim holds.
"""

import argparse
import os
import sys

VERSION = b"SYS4438"
SENTENCE = "被鲜红的远海怀抱着"
SC_OFFSET = 0x373FC
XOR_KEY = 0xFF
SMALL_FILE_LIMIT = 8 * 1024 * 1024


def read(path):
    with open(path, "rb") as fh:
        return fh.read()


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--data", required=True)
    args = ap.parse_args()
    root = args.data

    results = []

    def check(name, ok, detail):
        results.append((name, ok, detail))
        print("%s %s\n    %s" % ("PASS" if ok else "FAIL", name, detail))

    # ---- claim 1: version string
    sysbin = os.path.join(root, "SYSTEM4.BIN")
    if not os.path.isfile(sysbin):
        check("SYSTEM4.BIN present", False, sysbin)
    else:
        data = read(sysbin)
        at_zero = data[:len(VERSION)] == VERSION
        occurrences = data.count(VERSION)
        check("SYS4438 at offset 0x0 of SYSTEM4.BIN", at_zero,
              "first bytes: %r (hex %s)" % (data[:8], data[:8].hex()))
        check("SYS4438 occurs exactly once in SYSTEM4.BIN", occurrences == 1,
              "occurrences=%d, size=%d" % (occurrences, len(data)))

    # Not a pass/fail claim: the string is the AGE script header magic, so every .BIN carries it
    # at offset 0. Printed so nobody repeats "SYS4438 only appears in SYSTEM4.BIN".
    naming = []
    for cur, _dirs, files in os.walk(root):
        for name in files:
            path = os.path.join(cur, name)
            try:
                if os.path.getsize(path) > SMALL_FILE_LIMIT:
                    continue
                blob = read(path)
            except OSError:
                continue
            if VERSION in blob:
                naming.append(os.path.relpath(path, root))
    naming.sort()
    print("INFO files <= 8 MiB that contain 'SYS4438': %d\n    e.g. %s"
          % (len(naming), ", ".join(naming[:5]) or "none"))
    print("      ^ the string is the AGE script header magic: 'only in SYSTEM4.BIN' holds inside")
    print("        that file, not across the directory.")

    # ---- claim 2: obfuscated GBK sentence
    sc = os.path.join(root, "SC0000.BIN")
    if not os.path.isfile(sc):
        check("SC0000.BIN present", False, sc)
    else:
        data = read(sc)
        window = data[SC_OFFSET:SC_OFFSET + len(SENTENCE) * 2]
        decoded = bytes(b ^ XOR_KEY for b in window)
        text = decoded.decode("gbk", "replace")
        check("SC0000.BIN 0x%X xor 0xFF -> GBK" % SC_OFFSET,
              text == SENTENCE,
              "raw=%s xor=%s gbk=%r (expected %r)" % (window.hex(), decoded.hex(), text, SENTENCE))
        # cp932 is what OME does today; it must NOT decode this window, or the GBK claim is moot.
        try:
            cp932 = decoded.decode("cp932")
            check("cp932 does not decode the same window", False, "cp932 gave %r" % cp932)
        except UnicodeDecodeError as exc:
            check("cp932 does not decode the same window", True, "UnicodeDecodeError: %s" % exc)

    failed = [name for name, ok, _d in results if not ok]
    print()
    print("pass=%d fail=%d" % (len(results) - len(failed), len(failed)))
    return 0 if not failed else 1


if __name__ == "__main__":
    raise SystemExit(main())
