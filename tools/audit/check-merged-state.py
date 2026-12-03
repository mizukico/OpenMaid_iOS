#!/usr/bin/env python3
"""Checks a merged tip against every agent branch: what was really merged, and what was lost.

Read-only. Three questions a merge review needs:

  1. ancestry  - is each branch tip an ancestor of the merged tip? (a merge commit alone proves
                 nothing if the branch advanced afterwards)
  2. per-file  - for every file a branch changed since it diverged from the merged tip, does the
                 merged tip still carry that content? (missing, back at base, or matching no branch
                 is a silent revert)
  3. shared conventions - blob equality for files that must be taken from one specific branch

    py -3 tools/audit/check-merged-state.py --repo <repo> --merged origin/main \
        --branches origin/agent/audit,origin/agent/runtime,... \
        [--expect path=blob ...] [--expect-file path ...]

Base semantics (the part that used to be argued about):

  --base auto   (default)  Each branch is diffed against its own merge-base with the merged tip.
                           This is the only base that answers "did the merge carry this branch's
                           changes". A pass here means problems=0.
  --base <rev>  A fixed revision, e.g. an older main. Useful to see the whole span a round of merges
                covers, but an older base also lists files the branch changed *before* it diverged --
                work that an earlier merge already settled. Those are reported as PRE-MERGE info
                lines, not problems, so the expected result for an old base is still problems=0
                plus M informational lines.

Branch tips that moved after the merge (normal: someone pushed while the merge was running) are
reported as ancestry failures with a hint; audit that snapshot by passing the merge-time sha in
--branches instead of the branch name (a raw sha is accepted anywhere a ref is).

Exit code 1 when any ancestry check fails or any file was reverted/missing/unaccounted for.
"""

from __future__ import annotations

import argparse
import fnmatch
import subprocess

DEFAULT_IGNORE = ["__pycache__/*", "*.pyc"]


def git(repo, *args, check=True):
    r = subprocess.run(["git", "-C", repo, *args], capture_output=True, text=True,
                       encoding="utf-8", errors="replace")
    if check and r.returncode != 0:
        raise RuntimeError("git %s: %s" % (" ".join(args), r.stderr.strip()))
    return r.stdout.strip()


def blob(repo, rev, path):
    out = git(repo, "rev-parse", "--verify", "%s:%s" % (rev, path), check=False)
    return out or None


def is_ancestor(repo, rev, other):
    return subprocess.run(["git", "-C", repo, "merge-base", "--is-ancestor", rev, other]).returncode == 0


def ignored(path, patterns):
    return any(fnmatch.fnmatch(path, p) for p in patterns)


def divergence_base(repo, merged, ref):
    """Where `ref` branched off the main line that `merged` sits on.

    `merge-base merged ref` is useless once the branch is merged: it returns the branch tip itself,
    so "what the branch changed" comes out empty. Walk the merged tip's first-parent chain instead
    and stop at the commit that brought `ref` in; its first parent is the pre-merge main, and the
    branch's own work is everything it changed since it diverged from that.
    """
    if not is_ancestor(repo, ref, merged):
        return git(repo, "merge-base", merged, ref)
    cur = merged
    while True:
        line = git(repo, "rev-list", "--parents", "-n1", cur).split()
        if len(line) < 2:
            return git(repo, "merge-base", merged, ref)
        first_parent = line[1]
        if is_ancestor(repo, ref, first_parent):
            cur = first_parent
            continue
        return git(repo, "merge-base", first_parent, ref)


def merge_side_tips(repo, merged):
    """Commits the merged tip carries on its own side of the merge (parents beyond the first).

    A merge made on top of pushed commits puts content into the merged tip that no branch tip has;
    that content is merged by definition, so it must not be reported as an unaccounted edit.
    """
    line = git(repo, "rev-list", "--parents", "-n1", merged).split()
    return line[2:]


def short(ref):
    return ref.split("/")[-1]


def main() -> int:
    ap = argparse.ArgumentParser(
        formatter_class=argparse.RawDescriptionHelpFormatter,
        epilog="exit 1 on ancestry failure, revert, missing file or unaccounted edit; PRE-MERGE /\n"
               "IGNORED / carried-by-another-branch lines are informational and do not fail the run.")
    ap.add_argument("--repo", required=True)
    ap.add_argument("--merged", default="origin/main")
    ap.add_argument("--base", default="auto",
                    help="auto (default): per-branch merge-base; or a fixed revision to widen the "
                         "span (older files then show as PRE-MERGE info, not problems)")
    ap.add_argument("--branches", required=True)
    ap.add_argument("--expect", action="append", default=[], metavar="PATH=BLOB")
    ap.add_argument("--expect-file", action="append", default=[], metavar="PATH",
                    help="assert that this path exists at the merged tip (exact path: a wrong "
                         "directory turns 'exists' into 'missing' -- check the real location first)")
    ap.add_argument("--sweep", type=int, default=0, metavar="N",
                    help="also list whole-tree differences per branch, N lines each (informational)")
    ap.add_argument("--ignore", action="append", default=[], metavar="GLOB",
                    help="path glob to report as IGNORED (generated artifact) instead of missing; "
                         "defaults: " + " ".join(DEFAULT_IGNORE))
    args = ap.parse_args()

    repo, merged = args.repo, args.merged
    branches = [b for b in args.branches.split(",") if b]
    ignore = DEFAULT_IGNORE + args.ignore
    auto = args.base == "auto"
    base_rev = None if auto else git(repo, "rev-parse", args.base)
    failures = 0
    infos = 0

    print("merged tip : %s (%s)" % (merged, git(repo, "rev-parse", "--short", merged)))
    print("base       : %s" % ("auto (per-branch merge-base)" if auto
                               else "%s (%s)" % (args.base, base_rev[:9])))
    print()
    print("== ancestry")
    for ref in branches:
        tip = git(repo, "rev-parse", "--short", ref)
        anc = is_ancestor(repo, ref, merged)
        ahead = git(repo, "rev-list", "--count", "%s..%s" % (merged, ref))
        print("   %-24s tip=%-9s in-merged=%-5s commits-not-merged=%s" % (ref, tip, anc, ahead))
        if not anc:
            failures += 1
            tip_date = git(repo, "log", "-1", "--format=%ci", ref)
            merged_date = git(repo, "log", "-1", "--format=%ci", merged)
            if tip_date > merged_date:
                print("      hint: this tip was committed %s, after the merged tip %s -- the branch "
                      "advanced after the merge; pass the merge-time sha in --branches to audit that "
                      "snapshot" % (tip_date, merged_date))

    print()
    print("== files changed by a branch but not carried by the merged tip")
    side = merge_side_tips(repo, merged)
    if side:
        print("   merge-side commits counted as owners: %s" % ", ".join(s[:9] for s in side))
    for ref in branches:
        divb = divergence_base(repo, merged, ref)
        own = set(git(repo, "diff", "--name-only", "%s...%s" % (divb, ref)).splitlines())
        wide = set(git(repo, "diff", "--name-only", "%s...%s" % (base_rev, ref)).splitlines()) if not auto else own
        older_base = (not auto) and base_rev != divb and is_ancestor(repo, base_rev, divb)
        files = sorted(wide) if not auto else sorted(own)
        bad = []
        informational = []
        for f in files:
            if f not in own and older_base:
                informational.append((f, "PRE-MERGE (changed before the branch diverged; an earlier "
                                         "merge settled it)"))
                continue
            want, got = blob(repo, ref, f), blob(repo, merged, f)
            if want == got:
                continue
            if ignored(f, ignore):
                informational.append((f, "IGNORED (generated artifact)"))
                continue
            owners = [other for other in branches + side
                      if other != ref and blob(repo, other, f) == got]
            if got is None:
                state = "MISSING" + (" (carried by %s)" % ", ".join(short(o) for o in owners) if owners else "")
                bucket = bad if not owners else informational
            elif got == blob(repo, divb, f) or (not auto and got == blob(repo, base_rev, f)):
                state, bucket = "REVERTED-TO-BASE", bad
            elif owners:
                # A file edited by more than one branch legitimately carries the later branch's
                # version; say whose it is instead of calling every difference a problem. If another
                # branch holds a *different* version, name that too: taking one branch's file can
                # silently drop another branch's newer edit to the same file.
                state = "CARRIED-BY " + ", ".join(short(o) for o in owners)
                divergent = [other for other in branches + side
                             if other != ref and other not in owners and blob(repo, other, f) not in (None, got)]
                if divergent:
                    state += " (differs on %s)" % ", ".join(
                        "%s=%s" % (short(o), (blob(repo, o, f) or "-")[:9]) for o in divergent)
                bucket = informational
            else:
                state, bucket = "EDITED (unique: review)", bad
            bucket.append((f, "branch=%s merged=%s %s" % (want[:9] if want else "-",
                                                         got[:9] if got else "-", state)))
        print("   %-24s diverged-at=%-9s changed=%3d problems=%d info=%d"
              % (ref, divb[:9], len(files), len(bad), len(informational)))
        for f, state in bad:
            print("      %-70s %s" % (f, state))
        for f, state in informational:
            print("      %-70s %s  [info]" % (f, state))
        failures += len(bad)
        infos += len(informational)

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

    if args.sweep:
        print()
        print("== whole-tree differences per branch (informational: a change dropped in an EARLIER merge")
        print("   round leaves no trace in the divergence-point diff, only here)")
        for ref in branches:
            diff = git(repo, "diff", "--name-only", "%s..%s" % (merged, ref)).splitlines()
            lines = []
            for f in diff:
                got, want = blob(repo, merged, f), blob(repo, ref, f)
                if got != want:
                    lines.append((f, "%s merged=%s branch=%s" % (
                        "MISSING" if got is None else "EDITED",
                        (got or "-")[:9], (want or "-")[:9])))
            print("   %-24s files=%3d differing=%d" % (ref, len(diff), len(lines)))
            for f, state in lines[:args.sweep]:
                print("      %-70s %s  [info]" % (f, state))
            if len(lines) > args.sweep:
                print("      ... %d more" % (len(lines) - args.sweep))
        print("   (whole-tree sweeps are informational; they cannot tell 'the merged tree is newer'")
        print("    from 'the merged tree dropped this branch's edit' -- read the blob and decide)")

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
    print("RESULT: %s (problems=%d, info=%d)" % ("PASS" if failures == 0 else "FAIL", failures, infos))
    return 0 if failures == 0 else 1


if __name__ == "__main__":
    raise SystemExit(main())
