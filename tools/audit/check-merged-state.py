#!/usr/bin/env python3
"""Checks a merged tip against every agent branch: what was really merged, and what was lost.

The three questions a merge review needs, all read-only:

  1. ancestry  - is each branch tip an ancestor of the merged tip? (a merge commit alone proves
                 nothing if the branch advanced afterwards)
  2. per-file  - for every file a branch changed since the base, does the merged tip still carry
                 that content? (a file back at base content, or missing, is a silent revert)
  3. shared conventions - blob equality for files that must be taken from one specific branch

    py -3 tools/audit/check-merged-state.py --repo <repo> --merged origin/main \
        --base origin/main --branches origin/agent/audit,origin/agent/runtime,... \
        [--expect path=blob ...]

Exit code 1 when any ancestry check fails or any file was reverted/missing.
"""

from __future__ import annotations

import argparse
import subprocess
import sys


def git(repo, *args, check=True):
    r = subprocess.run(["git", "-C", repo, *args], capture_output=True, text=True,
                       encoding="utf-8", errors="replace")
    if check and r.returncode != 0:
        raise RuntimeError("git %s: %s" % (" ".join(args), r.stderr.strip()))
    return r.stdout.strip()


def blob(repo, rev, path):
    out = git(repo, "rev-parse", "--verify", "%s:%s" % (rev, path), check=False)
    return out or None


def main() -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("--repo", required=True)
    ap.add_argument("--merged", default="origin/main")
    ap.add_argument("--base", default="origin/main")
    ap.add_argument("--branches", required=True)
    ap.add_argument("--expect", action="append", default=[], metavar="PATH=BLOB")
    ap.add_argument("--expect-file", action="append", default=[], metavar="PATH",
                    help="assert that this path exists at the merged tip (exact path: a wrong "
                         "directory turns 'exists' into 'missing' -- check the real location first)")
    args = ap.parse_args()

    repo, merged, base = args.repo, args.merged, args.base
    branches = [b for b in args.branches.split(",") if b]
    failures = 0

    print("merged tip : %s (%s)" % (merged, git(repo, "rev-parse", "--short", merged)))
    print("base       : %s (%s)" % (base, git(repo, "rev-parse", "--short", base)))
    print()
    print("== ancestry")
    for ref in branches:
        tip = git(repo, "rev-parse", "--short", ref)
        anc = subprocess.run(["git", "-C", repo, "merge-base", "--is-ancestor", ref, merged]).returncode == 0
        ahead = git(repo, "rev-list", "--count", "%s..%s" % (merged, ref))
        print("   %-24s tip=%-9s in-merged=%-5s commits-not-merged=%s" % (ref, tip, anc, ahead))
        if not anc:
            failures += 1

    print()
    print("== files changed by a branch but not carried by the merged tip")
    for ref in branches:
        files = git(repo, "diff", "--name-only", "%s...%s" % (base, ref)).splitlines()
        bad = []
        for f in files:
            want, got = blob(repo, ref, f), blob(repo, merged, f)
            if want != got:
                if got is None:
                    state = "MISSING"
                elif got == blob(repo, base, f):
                    state = "REVERTED-TO-BASE"
                else:
                    # A file edited by more than one branch legitimately carries the later
                    # branch's version; say whose it is instead of calling every difference a problem.
                    owners = [other for other in branches
                              if other != ref and blob(repo, other, f) == got]
                    if owners:
                        state = "EDITED (matches " + ", ".join(o.split("/")[-1] for o in owners) + ")"
                    else:
                        state = "EDITED (unique: review)"
                bad.append((f, want[:9] if want else "-", got[:9] if got else "-", state))
        print("   %-24s changed=%3d broken=%d" % (ref, len(files), len(bad)))
        for f, want, got, state in bad:
            print("      %-70s branch=%s merged=%s %s" % (f, want, got, state))
        failures += len(bad)

    if args.expect:
        print()
        print("== conventions (expected blob per path)")
        for item in args.expect:
            path, want = item.split("=", 1)
            got = blob(repo, merged, path)
            ok = got is not None and got.startswith(want)
            print("   %-4s %-62s expected=%s merged=%s" % ("PASS" if ok else "FAIL", path, want, (got or "-")[:9]))
            if not ok:
                failures += 1

    if args.expect_file:
        print()
        print("== file existence at the merged tip")
        for path in args.expect_file:
            got = blob(repo, merged, path)
            ok = got is not None
            print("   %-4s %-70s %s" % ("PASS" if ok else "FAIL", path, ("blob " + got[:9]) if got else "MISSING"))
            if not ok:
                failures += 1

    print()
    print("RESULT: %s (problems=%d)" % ("PASS" if failures == 0 else "FAIL", failures))
    return 0 if failures == 0 else 1


if __name__ == "__main__":
    raise SystemExit(main())
