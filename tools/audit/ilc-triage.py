#!/usr/bin/env python3
"""Groups the ILC / trim-analysis diagnostics of a build log by code, so an AOT failure can be
triaged instead of re-run hopefully.

    py -3 tools/audit/ilc-triage.py --log run.log [--json out.json]
    gh run view <id> --repo <owner/repo> --log-failed | py -3 tools/audit/ilc-triage.py --stdin

Output: per code, the number of lines, the distinct members that triggered it, and one raw line
each (the log line is kept verbatim so the build team can grep for it in their own run).

Read-only.
"""

from __future__ import annotations

import argparse
import json
import re
import sys
from collections import OrderedDict

DIAG = re.compile(r"(IL\d{4})\s*:\s*(.+)$")


def parse(lines):
    rows = []
    for line in lines:
        m = DIAG.search(line)
        if not m:
            continue
        code, rest = m.group(1), m.group(2)
        project = ""
        pm = re.search(r"\[([^\]]+\.csproj)\]\s*$", rest)
        if pm:
            project = pm.group(1)
            rest = rest[:pm.start()].rstrip()
        member = re.split(r": (?:Using|Call to|'this'|'type'|Unrecognized)", rest)[0].strip()
        rows.append({"code": code, "member": member, "project": project, "raw": rest.strip()})
    return rows


def main() -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("--log", default=None)
    ap.add_argument("--stdin", action="store_true")
    ap.add_argument("--json", default=None)
    args = ap.parse_args()

    if args.stdin:
        lines = sys.stdin.read().splitlines()
    elif args.log:
        with open(args.log, encoding="utf-8", errors="replace") as fh:
            lines = fh.read().splitlines()
    else:
        sys.exit("give --log FILE or --stdin")

    rows = parse(lines)
    groups = OrderedDict()
    for row in rows:
        groups.setdefault(row["code"], []).append(row)

    print("diagnostic lines: %d ; distinct codes: %d" % (len(rows), len(groups)))
    print("%-8s %5s %5s  %s" % ("code", "lines", "dist", "members"))
    for code, items in groups.items():
        members = OrderedDict()
        for it in items:
            members.setdefault(it["member"], 0)
            members[it["member"]] += 1
        print("%-8s %5d %5d  %s" % (code, len(items), len(members),
                                    "; ".join("%s%s" % (m, "" if n == 1 else " ×%d" % n) for m, n in members.items())))
    print()
    for code, items in groups.items():
        print("== %s" % code)
        seen = set()
        for it in items:
            if it["member"] in seen:
                continue
            seen.add(it["member"])
            print("   %s" % it["member"])
            print("     raw: %s" % it["raw"][:220])

    if args.json:
        with open(args.json, "w", encoding="utf-8") as fh:
            json.dump({"lines": len(rows),
                       "codes": {c: [{"member": m, "project": v[0]["project"]}
                                     for m, v in OrderedDict((i["member"], i) for i in items).items()]
                                 for c, items in groups.items()},
                       "rows": rows}, fh, ensure_ascii=False, indent=2)
        print("json -> %s" % args.json)
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
