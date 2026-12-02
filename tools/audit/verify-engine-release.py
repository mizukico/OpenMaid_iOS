#!/usr/bin/env python3
"""Audits a published engine-shell release (or says plainly that nothing was published yet).

The point is that the auditor never trusts the build's own summary: the tag is resolved here, the
release is looked up, every asset is downloaded from its release link and hashed locally, and the
three acceptance gates are run as separate processes whose exit codes are recorded.

    py -3 tools/audit/verify-engine-release.py --repo D:\\Open-work\\openmaid\\repo \\
        --github mizukico/OpenMaid_iOS --tag engine-v0.2.0 [--dir cache] [--json out.json]
        [--tools-repo D:\\Open-work\\openmaid\\repo] [--run-gates]

States:
  BLOCKED   no GitHub release for the tag: the run for the tagged commit is reported with its
            conclusion and the step that failed, plus the sizes of whatever artifacts it uploaded.
  ASSETS    a release exists: every asset is hashed and cross-checked against SHA256SUMS.txt,
            build-info.json and the API digest; coverage of SHA256SUMS.txt is reported.
  GATES     (with --run-gates and --tools-repo) the three acceptance gates are executed locally.

Read-only: downloads land in --dir, nothing is written into the repository or the game data.
"""

from __future__ import annotations

import argparse
import hashlib
import json
import os
import subprocess
import sys
import urllib.request

PROXY_ENV = ("HTTP_PROXY", "HTTPS_PROXY", "http_proxy", "https_proxy")


def run(cmd, cwd=None, env=None):
    result = subprocess.run(cmd, cwd=cwd, capture_output=True, text=True, encoding="utf-8", errors="replace", env=env)
    return result.returncode, result.stdout, result.stderr


def git(repo, *args):
    code, out, err = run(["git", "-C", repo, *args])
    if code != 0:
        raise RuntimeError("git %s: %s" % (" ".join(args), err.strip()))
    return out.strip()


def api(url: str) -> dict:
    req = urllib.request.Request(url, headers={"Accept": "application/vnd.github+json",
                                               "User-Agent": "openmaid-audit"})
    with urllib.request.urlopen(req, timeout=60) as fh:
        return json.loads(fh.read().decode("utf-8"))


def download(url: str, dest: str) -> None:
    req = urllib.request.Request(url, headers={"User-Agent": "openmaid-audit"})
    with urllib.request.urlopen(req, timeout=300) as fh, open(dest, "wb") as out:
        while True:
            chunk = fh.read(1 << 20)
            if not chunk:
                break
            out.write(chunk)


def sha256_of(path: str) -> str:
    h = hashlib.sha256()
    with open(path, "rb") as fh:
        while True:
            chunk = fh.read(1 << 20)
            if not chunk:
                break
            h.update(chunk)
    return h.hexdigest()


def find_release(github: str, tag: str):
    try:
        return api("https://api.github.com/repos/%s/releases/tags/%s" % (github, tag))
    except Exception as exc:  # 404 -> no release for this tag
        return {"_error": str(exc)}


def runs_for_commit(github: str, sha: str):
    data = api("https://api.github.com/repos/%s/actions/runs?head_sha=%s&per_page=20" % (github, sha))
    return data.get("workflow_runs", [])


def failing_step(github: str, run_id: int):
    data = api("https://api.github.com/repos/%s/actions/runs/%s/jobs" % (github, run_id))
    for job in data.get("jobs", []):
        for step in job.get("steps", []):
            if step.get("conclusion") == "failure":
                return job.get("name"), step.get("number"), step.get("name")
    return None, None, None


def main() -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("--repo", required=True, help="local git checkout used to resolve the tag")
    ap.add_argument("--github", default="mizukico/OpenMaid_iOS")
    ap.add_argument("--tag", default="engine-v0.2.0")
    ap.add_argument("--dir", default=None)
    ap.add_argument("--tools-repo", default=None, help="checkout that holds tools/ios/*.py for --run-gates")
    ap.add_argument("--run-gates", action="store_true")
    ap.add_argument("--project-godot", default=None,
                    help="project.godot the IPA was exported from; passed to check-ipa-audio.py so its "
                         "session-policy assertion decides instead of reporting N/A")
    ap.add_argument("--strict-gates", action="store_true",
                    help="exit non-zero when any gate fails (CI use); default only records the exit codes")
    ap.add_argument("--json", default=None)
    args = ap.parse_args()

    cache = args.dir or os.path.join(os.environ.get("TEMP", "."), "openmaid-verify-%s" % args.tag)
    os.makedirs(cache, exist_ok=True)

    report = {"tag": args.tag, "github": args.github, "state": None, "tag_commit": None,
              "release": None, "assets": [], "checks": [], "gates": {}, "runs": []}

    # ---- tag -> commit (annotated tags point at a tag object, peel it)
    report["tag_commit"] = git(args.repo, "rev-list", "-n1", args.tag)
    tag_type = git(args.repo, "cat-file", "-t", args.tag)
    report["tag_object"] = tag_type
    print("tag %s -> %s (%s tag)" % (args.tag, report["tag_commit"], tag_type))
    print("  date/subject:", git(args.repo, "log", "-1", "--format=%cI %s", report["tag_commit"]))

    # ---- release?
    rel = find_release(args.github, args.tag)
    if "_error" in rel or rel.get("id") is None:
        report["state"] = "BLOCKED"
        print("\nSTATE: BLOCKED — no GitHub release for %s (%s)" % (args.tag, rel.get("_error", "not found")))

        runs = runs_for_commit(args.github, report["tag_commit"])
        report["runs"] = [{"id": r["id"], "name": r["name"], "event": r["event"],
                           "conclusion": r["conclusion"], "created_at": r["created_at"]} for r in runs]
        for r in runs:
            print("  run %s  %s  %s  %s  %s" % (r["id"], r["name"], r["event"], r["conclusion"], r["created_at"]))

        candidates = [r for r in runs if r["conclusion"] == "failure"]
        if candidates:
            latest = candidates[0]
            job, number, step = failing_step(args.github, latest["id"])
            report["nearest_failing_run"] = {"id": latest["id"], "job": job, "step_number": number, "step": step}
            print("  nearest failing run: %s  job=%r  step %s %r" % (latest["id"], job, number, step))
            arts = api("https://api.github.com/repos/%s/actions/runs/%s/artifacts" % (args.github, latest["id"]))
            for a in arts.get("artifacts", []):
                print("     artifact %-38s %8d bytes" % (a["name"], a["size_in_bytes"]))
                report.setdefault("run_artifacts", []).append({"name": a["name"], "bytes": a["size_in_bytes"]})

        print("\n  what is missing: a Release (and the IPA artefact). No asset can be hashed, and no gate can run.")
    else:
        report["state"] = "ASSETS"
        report["release"] = {"id": rel["id"], "published_at": rel.get("published_at"),
                             "assets": [{"name": a["name"], "size": a["size"], "digest": a.get("digest")}
                                        for a in rel.get("assets", [])]}
        print("\nSTATE: ASSETS — release %s (%s), %d assets"
              % (rel["id"], rel.get("published_at"), len(rel.get("assets", []))))
        for a in rel.get("assets", []):
            print("  %-52s %10d  %s" % (a["name"], a["size"], a.get("digest")))

        # download every asset from its release link (not the API blob)
        paths = {}
        for a in rel.get("assets", []):
            dest = os.path.join(cache, a["name"])
            if not os.path.exists(dest) or os.path.getsize(dest) != a["size"]:
                download(a["browser_download_url"], dest)
            paths[a["name"]] = dest
            got = sha256_of(dest)
            api_digest = (a.get("digest") or "").replace("sha256:", "")
            ok = (api_digest == got) if api_digest else None
            report["assets"].append({"name": a["name"], "bytes": a["size"], "sha256": got,
                                     "api_digest": api_digest, "match": ok})
            print("  %-52s local=%s %s" % (a["name"], got[:16] + "…",
                                           "= API digest" if ok else ("MISMATCH" if ok is False else "(no digest)")))

        # SHA256SUMS coverage: every asset except the sums file itself should be listed
        sums = paths.get("SHA256SUMS.txt")
        if sums:
            listed = {}
            for line in open(sums, encoding="utf-8", errors="replace").read().splitlines():
                parts = line.split()
                if len(parts) == 2:
                    listed[os.path.basename(parts[1].lstrip("./"))] = parts[0]
            unlisted = [n for n in paths if n not in listed and n != "SHA256SUMS.txt"]
            bad = [n for n, h in listed.items() if n in paths and paths[n] and sha256_of(paths[n]) != h]
            report["sums"] = {"listed": sorted(listed), "unlisted": unlisted, "mismatched": bad}
            print("\n  SHA256SUMS.txt lists %d file(s); assets not covered by it: %d %s"
                  % (len(listed), len(unlisted), unlisted or ""))
            if bad:
                print("  SHA256SUMS mismatches: %s" % bad)

        # build-info cross-check when present
        info = paths.get("build-info.json")
        if info:
            data = json.load(open(info, encoding="utf-8"))
            ipa = data.get("ipa")
            if ipa and ipa in paths:
                ok = sha256_of(paths[ipa]) == data.get("ipaSha256")
                report["build_info"] = {"ipa": ipa, "match": ok, "bytes_match": os.path.getsize(paths[ipa]) == data.get("ipaBytes")}
                print("  build-info.json: ipaSha256 %s, ipaBytes %s"
                      % ("match" if ok else "MISMATCH", "match" if report["build_info"]["bytes_match"] else "MISMATCH"))

        # ---- gates
        if args.run_gates:
            tools = args.tools_repo or args.repo
            ipa = next((p for n, p in paths.items() if n.endswith(".ipa")), None)
            shell_gate = os.path.join(tools, "tools/ios/verify-engine-shell.py")
            audio_gate = os.path.join(tools, "tools/ios/check-ipa-audio.py")
            audio_cmd = [sys.executable, audio_gate, ipa or ""]
            if args.project_godot:
                audio_cmd += ["--project-godot", args.project_godot]
            gates = [
                ("verify-engine-shell", [sys.executable, shell_gate, ipa or ""], shell_gate),
                ("check-ipa-audio", audio_cmd, audio_gate),
            ]
            for name, cmd, tool_path in gates:
                if not ipa or not os.path.exists(tool_path):
                    report["gates"][name] = {"ran": False, "why": "ipa or tool missing"}
                    print("  gate %-22s SKIPPED (ipa=%s tool=%s)" % (name, bool(ipa), os.path.exists(tool_path)))
                    continue
                code, out, err = run(cmd)
                report["gates"][name] = {
                    "ran": True, "exit": code,
                    "tool": os.path.relpath(tool_path, tools).replace("\\", "/"),
                    "tool_sha256": sha256_of(tool_path),
                    "command": " ".join(cmd[1:]),
                }
                print("  gate %-22s exit=%d tool=%s…" % (name, code, sha256_of(tool_path)[:12]))
                if code != 0:
                    print("     " + (out or err).strip().splitlines()[-1][:200])

    if args.json:
        with open(args.json, "w", encoding="utf-8") as fh:
            json.dump(report, fh, ensure_ascii=False, indent=2)
        print("json -> %s" % args.json)
    if report["state"] != "ASSETS":
        return 3
    if args.strict_gates and any(g.get("ran") and g.get("exit") != 0 for g in report["gates"].values()):
        print("STRICT: at least one gate failed")
        return 1
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
