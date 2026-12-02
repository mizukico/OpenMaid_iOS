#!/usr/bin/env python3
"""Checks the zip-level permissions an IPA needs to launch, which a repack can silently destroy.

The one fatal fact: the app's main executable (CFBundleExecutable) must be stored with mode
100755. A repack that writes 100666 (or no Unix metadata at all) produces a package that installs
and then cannot start -- exactly the local-engine-v0.2.2 failure (#W136).

    py -3 tools/audit/check-ipa-permissions.py --ipa a.ipa --ipa b.ipa [--json out.json]

For each package it prints: entry/dir counts, create_system, mode histogram, main-executable mode,
files stored as 100666, and the CFBundleIdentifier/MinimumOSVersion. Exit code 1 if any package
fails the permission rule (main executable not executable, create_system != 3, or any 100666 file).

Read-only.
"""

from __future__ import annotations

import argparse
import json
import plistlib
import sys
import zipfile
from collections import Counter


def inspect(path: str) -> dict:
    z = zipfile.ZipFile(path)
    infos = z.infolist()
    dirs = [i for i in infos if i.filename.endswith("/")]
    files = [i for i in infos if not i.filename.endswith("/")]
    systems = Counter(i.create_system for i in infos)
    modes = Counter((i.external_attr >> 16) & 0xFFFF for i in files)

    app = None
    for i in files:
        parts = i.filename.split("/")
        if len(parts) >= 3 and parts[0] == "Payload" and parts[1].endswith(".app"):
            app = "Payload/" + parts[1] + "/"
            break
    if app is None:
        z.close()
        return {"path": path, "error": "no Payload/*.app"}

    plist = plistlib.loads(z.read(app + "Info.plist"))
    exe = plist.get("CFBundleExecutable")
    main = next((i for i in files if i.filename == app + exe), None)
    main_mode = ((main.external_attr >> 16) & 0xFFFF) if main else None
    bad = [i.filename for i in files if ((i.external_attr >> 16) & 0xFFFF) == 0o100666]
    z.close()

    ok = (main_mode is not None and bool(main_mode & 0o111) and set(systems) == {3} and not bad)
    return {
        "path": path,
        "ok": ok,
        "entries": len(infos),
        "dirs": len(dirs),
        "files": len(files),
        "create_system": dict(systems),
        "modes": {"%o" % m: n for m, n in sorted(modes.items())},
        "bundle_id": plist.get("CFBundleIdentifier"),
        "bundle_executable": exe,
        "main_mode": "%o" % main_mode if main_mode is not None else None,
        "main_executable": bool(main_mode & 0o111) if main_mode is not None else False,
        "bad_100666": bad,
        "minimum_os": plist.get("MinimumOSVersion"),
    }


def main() -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("--ipa", action="append", required=True)
    ap.add_argument("--json", default=None)
    args = ap.parse_args()

    results = []
    failed = False
    for path in args.ipa:
        try:
            r = inspect(path)
        except Exception as exc:  # noqa: BLE001 - report, do not crash the audit
            r = {"path": path, "error": str(exc), "ok": False}
        results.append(r)
        print("== %s" % path)
        if "error" in r:
            print("   ERROR %s" % r["error"])
            failed = True
            continue
        print("   entries=%d dirs=%d files=%d create_system=%s" % (r["entries"], r["dirs"], r["files"], r["create_system"]))
        print("   modes=%s" % r["modes"])
        print("   %s mode=%s executable=%s  bundle=%s minOS=%s"
              % (r["bundle_executable"], r["main_mode"], r["main_executable"], r["bundle_id"], r["minimum_os"]))
        print("   files stored as 100666: %d %s" % (len(r["bad_100666"]), r["bad_100666"][:5]))
        print("   VERDICT: %s" % ("OK -- installable shape" if r["ok"] else "BROKEN -- will not launch"))
        if not r["ok"]:
            failed = True

    if args.json:
        with open(args.json, "w", encoding="utf-8") as fh:
            json.dump(results, fh, ensure_ascii=False, indent=2)
        print("json -> %s" % args.json)
    return 1 if failed else 0


if __name__ == "__main__":
    raise SystemExit(main())
