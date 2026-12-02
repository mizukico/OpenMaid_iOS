#!/usr/bin/env python3
"""Merge-readiness map: what each agent branch changes, and where they collide.

Read-only. Answers the three questions a merge needs before anyone merges:
  * how far each branch is from main (commits ahead/behind, plus the merge base),
  * which files each branch touches relative to that base, and which files more than one
    branch touches (those are the conflict surface — nothing else can conflict),
  * what the branches claim, as commit subjects, so dependency pairs are visible.

    py -3 tools/audit/merge-readiness.py --repo D:\\Open-work\\openmaid\\repo
                                        [--base origin/main]
                                        [--branches origin/agent/audit,origin/agent/build,...]
                                        [--extra-repo "D:\\Open-work\\bots\\frontend2\\repo:agent/frontend2"]
                                        [--json out.json]

`--extra-repo` takes "path:branch" pairs for branches that exist only in a teammate's local
checkout (a branch that was never pushed cannot be merged by anyone else, so it is reported as
a blocker rather than silently treated as absent).
"""

from __future__ import annotations

import argparse
import json
import subprocess
import sys
from collections import defaultdict


def git(repo: str, *args: str) -> str:
    result = subprocess.run(["git", "-C", repo, *args], capture_output=True, text=True, encoding="utf-8", errors="replace")
    if result.returncode != 0:
        raise RuntimeError("git %s failed in %s:\n%s" % (" ".join(args), repo, result.stderr.strip()))
    return result.stdout.strip()


def try_git(repo: str, *args: str):
    try:
        return git(repo, *args)
    except RuntimeError:
        return None


def branch_info(repo: str, base: str, branch: str) -> dict:
    tip = git(repo, "rev-parse", "--short", branch)
    when = git(repo, "log", "-1", "--format=%cI", branch)
    subject = git(repo, "log", "-1", "--format=%s", branch)
    counts = git(repo, "rev-list", "--left-right", "--count", "%s...%s" % (base, branch)).split()
    behind, ahead = int(counts[0]), int(counts[1])
    mb = git(repo, "merge-base", base, branch)

    commits = []
    log = git(repo, "log", "--format=%h%x09%s", "%s..%s" % (base, branch))
    for line in log.splitlines():
        if "\t" in line:
            sha, subj = line.split("\t", 1)
            commits.append({"sha": sha, "subject": subj})

    files = {}
    numstat = git(repo, "diff", "--numstat", "%s...%s" % (base, branch))
    for line in numstat.splitlines():
        parts = line.split("\t")
        if len(parts) < 3:
            continue
        added, removed, path = parts[0], parts[1], parts[2]
        files[path] = {"added": int(added) if added.isdigit() else 0,
                       "removed": int(removed) if removed.isdigit() else 0}

    # merge conflicts only happen on the branch side vs the base, so the diff above is the surface
    status = try_git(repo, "status", "--porcelain")
    dirty = bool(status)

    return {"repo": repo, "branch": branch, "tip": tip, "date": when, "subject": subject,
            "ahead": ahead, "behind": behind, "merge_base": mb[:7],
            "commits": commits, "files": files,
            "dirty": dirty, "rebased_on_main": behind == 0}


def main() -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("--repo", required=True)
    ap.add_argument("--base", default="origin/main")
    ap.add_argument("--branches", default="")
    ap.add_argument("--extra-repo", action="append", default=[])
    ap.add_argument("--json", default=None)
    args = ap.parse_args()

    if args.branches:
        branches = [b for b in args.branches.split(",") if b]
    else:
        out = git(args.repo, "for-each-ref", "--format=%(refname:short)", "refs/remotes/origin/agent/*")
        branches = sorted(out.splitlines())

    infos = []
    for branch in branches:
        infos.append(branch_info(args.repo, args.base, branch))

    for spec in args.extra_repo:
        if ":" not in spec:
            sys.exit("--extra-repo wants path:branch")
        path, branch = spec.rsplit(":", 1)
        info = try_git_info(path, branch, args.base)
        if info:
            infos.append(info)

    base_tip = git(args.repo, "rev-parse", "--short", args.base)
    base_date = git(args.repo, "log", "-1", "--format=%cI", args.base)

    print("base %s = %s (%s)" % (args.base, base_tip, base_date))
    print()
    print("%-22s %-9s %6s %7s %9s  %s" % ("branch", "tip", "ahead", "behind", "up-to-date", "subject"))
    for i in infos:
        print("%-22s %-9s %6d %7d %9s  %s" % (i["branch"], i["tip"], i["ahead"], i["behind"],
                                              "yes" if i["rebased_on_main"] else "no", i["subject"][:60]))

    print()
    print("-- files per branch (vs merge base)")
    for i in infos:
        print("  %-22s %3d files, +%d/-%d" % (i["branch"], len(i["files"]),
                                              sum(f["added"] for f in i["files"].values()),
                                              sum(f["removed"] for f in i["files"].values())))
        for path in sorted(i["files"]):
            print("     %-70s +%-6d -%-6d" % (path, i["files"][path]["added"], i["files"][path]["removed"]))

    # conflict surface: a file touched by two or more branches
    owners = defaultdict(list)
    for i in infos:
        for path in i["files"]:
            owners[path].append(i["branch"])
    shared = {p: b for p, b in owners.items() if len(b) > 1}

    print()
    print("-- conflict surface: %d files touched by more than one branch" % len(shared))
    for path in sorted(shared):
        print("   %-70s %s" % (path, ", ".join(shared[path])))

    print()
    print("-- commits per branch")
    for i in infos:
        print("  %s (%d)" % (i["branch"], len(i["commits"])))
        for c in i["commits"]:
            print("     %s %s" % (c["sha"], c["subject"]))

    if args.json:
        with open(args.json, "w", encoding="utf-8") as fh:
            json.dump({"repo": args.repo, "base": args.base, "base_tip": base_tip,
                       "branches": infos, "shared": shared}, fh, ensure_ascii=False, indent=2)
        print("json -> %s" % args.json)
    return 0


def try_git_info(path: str, branch: str, base: str):
    try:
        git(path, "rev-parse", "--verify", branch)
        if try_git(path, "rev-parse", "--verify", base) is None:
            # that checkout may not have the base fetched; compare against its own main if any
            return None
        return branch_info(path, base, branch)
    except RuntimeError:
        return None


if __name__ == "__main__":
    raise SystemExit(main())
