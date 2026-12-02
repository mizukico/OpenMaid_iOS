#!/usr/bin/env python3
"""Check the engine-launch evidence rule against a device log, and show what the naive rule misses.

The device criterion under review is:

    grep '\\[engine\\] aot=True'  &&  grep '\\[engine\\] launch=started'

That rule is satisfied by *any* line anywhere in the file. The app log is `FileMode.Append` with a
stable name (PlatformLog: ome-ios.log), so it accumulates across launches and across sessions, and
every tap appends another `launch=` line. A log where session 1 started the engine and session 2
failed still satisfies both greps.

This tool implements both readings:

    py -3 tools/audit/check-engine-launch-log.py --log ome-ios.log
    # 1) naive:  any aot=True AND any launch=started            -> what grep does
    # 2) strict: the LAST launch line in the log is started, and it comes after the LAST aot= line
    #    (i.e. the newest attempt in the newest session)          -> what a device report should mean

Exit code 0 when the strict reading passes, 1 when it fails, 2 when the log has no evidence.

It also counts `aot=` duplicates and `launch=` attempts, because "unique" matters to the person
grepping: a criterion that matches four lines cannot tell which attempt is being certified.

Read-only.
"""

from __future__ import annotations

import argparse
import re
import sys

# 2026-12-02T12:00:00.123Z [INFO] [engine] aot=True runtime=...
LINE = re.compile(r"^(?P<ts>\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}\.\d{3}Z) \[(?P<level>[A-Z]+)\] \[(?P<channel>[^\]]+)\] (?P<text>.*)$")
LAUNCH = re.compile(r"launch=(started|failed|not-available)\b")


def main() -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("--log", required=True)
    ap.add_argument("--verbose", action="store_true")
    args = ap.parse_args()

    lines = []
    with open(args.log, encoding="utf-8", errors="replace") as fh:
        for number, raw in enumerate(fh, 1):
            m = LINE.match(raw.rstrip("\n"))
            if m:
                lines.append((number, m.group("ts"), m.group("channel"), m.group("text")))
            elif args.verbose:
                print("  (unparsed line %d: %r)" % (number, raw[:120]))

    aot = [(n, ts, txt) for n, ts, ch, txt in lines if ch == "engine" and "aot=" in txt]
    launches = [(n, ts, LAUNCH.search(txt).group(1)) for n, ts, ch, txt in lines
                if ch == "engine" and LAUNCH.search(txt)]

    print("log %s" % args.log)
    print("  engine aot= lines : %d %s" % (len(aot), [("line %d %s" % (n, t.split()[0])) for n, _, t in aot[:4]]))
    print("  launch= attempts  : %d %s" % (len(launches), [("line %d %s" % (n, s)) for n, _, s in launches]))

    naive = bool(aot) and any(s == "started" for _, _, s in launches)
    print("\nnaive (grep both, anywhere): %s" % ("PASS" if naive else "FAIL"))

    if launches:
        last = launches[-1]
        strict = last[2] == "started" and aot and last[0] > aot[-1][0]
        print("strict (last launch after last aot=, and it is started): %s  [last launch line %d = %s; last aot line %d]"
              % ("PASS" if strict else "FAIL", last[0], last[2], aot[-1][0] if aot else -1))
    else:
        strict = False
        print("strict: FAIL  [no launch= line at all]")

    if naive and not strict:
        print("\nThe naive rule passes on a log whose newest attempt did not start the engine.")
    return 0 if strict else (1 if launches or aot else 2)


if __name__ == "__main__":
    raise SystemExit(main())
