#!/usr/bin/env python3
"""Change the Unix mode of one .ipa entry and nothing else (diagnostic A/B packages).

Why this exists: an iOS app launches either way only if its main executable is 0755, and a framework's
binary has the same requirement for dyld to load it. A/B packages that differ in exactly one bit are
the cheapest way to prove or kill that hypothesis, and they are only honest if *nothing else* changes -
so this tool rewrites the archive entry by entry, keeps every other entry's bytes, mode, timestamp and
platform, and then proves it: same names, same content hashes, one mode different.

Usage:
    python tools/ios/local_chmod.py --ipa <base.ipa> --out <dir> --entry <path in zip> --mode 0755
Exit code 0 only when the repack succeeded and the diff is exactly the one entry's mode.
"""
from __future__ import annotations

import argparse
import datetime
import hashlib
import json
import os
import sys
import zipfile


def main(argv: list[str]) -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("--ipa", required=True)
    ap.add_argument("--out", required=True)
    ap.add_argument("--entry", required=True, help="exact zip entry path to chmod")
    ap.add_argument("--mode", default="0755", help="octal mode, e.g. 0755")
    ap.add_argument("--base-info", help="the base build's build-info.json, to emit the release manifest")
    args = ap.parse_args(argv)

    base = os.path.abspath(args.ipa)
    out_dir = os.path.abspath(args.out)
    os.makedirs(out_dir, exist_ok=True)
    out_ipa = os.path.join(out_dir, os.path.basename(base))
    want_mode = int(args.mode, 8)

    with zipfile.ZipFile(base) as src, zipfile.ZipFile(out_ipa, "w", zipfile.ZIP_DEFLATED) as dst:
        entries = src.infolist()
        if args.entry not in {i.filename for i in entries}:
            print(f"error: {args.entry!r} not in the archive", file=sys.stderr)
            return 1
        for info in entries:
            data = b"" if info.is_dir() else src.read(info.filename)
            mode = info.external_attr >> 16
            if info.filename == args.entry:
                mode = want_mode
                print(f"entry mode: 0{info.external_attr >> 16:o} -> 0{mode:o}  {info.filename}")
            fresh = zipfile.ZipInfo(info.filename, date_time=info.date_time)
            fresh.create_system = info.create_system
            fresh.external_attr = mode << 16
            fresh.compress_type = info.compress_type
            dst.writestr(fresh, data)

    # Prove the diff: same entry set, same bytes, exactly one mode changed.
    with zipfile.ZipFile(base) as a, zipfile.ZipFile(out_ipa) as b:
        left = {i.filename: i for i in a.infolist()}
        right = {i.filename: i for i in b.infolist()}
        if set(left) != set(right):
            print(f"error: entry set changed: {set(left) ^ set(right)}", file=sys.stderr)
            return 1
        changed_modes, changed_bytes = [], []
        for name, info in left.items():
            if (info.external_attr >> 16) != (right[name].external_attr >> 16):
                changed_modes.append(name)
            if a.read(name) != b.read(name):
                changed_bytes.append(name)
        print(f"entries={len(left)} content-changed={changed_bytes} mode-changed={changed_modes}")
        if changed_bytes:
            print("error: content changed, this is not a one-bit A/B package", file=sys.stderr)
            return 1
        if changed_modes != [args.entry]:
            print(f"error: expected exactly {args.entry!r} to change mode", file=sys.stderr)
            return 1

    sha = hashlib.sha256(open(out_ipa, "rb").read()).hexdigest()
    print(f"repacked: {out_ipa}")
    print(f"  bytes={os.path.getsize(out_ipa)} sha256={sha}")

    # Release manifest: the base build's record, corrected for this file, plus sums over the whole set.
    if args.base_info:
        base_info = json.load(open(args.base_info, encoding="utf-8"))
        base_info["ipa"] = os.path.basename(out_ipa)
        base_info["ipaBytes"] = os.path.getsize(out_ipa)
        base_info["ipaSha256"] = sha
        base_info.setdefault("localRepack", {})
        base_info["localRepack"].update({
            "tool": "local_chmod/1",
            "at": datetime.datetime.now(datetime.timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ"),
            "baseIpaSha256": hashlib.sha256(open(base, "rb").read()).hexdigest(),
            "changedEntries": [{"path": args.entry, "mode": f"0{want_mode:o}",
                                "contentChanged": False}],
            "note": "Diagnostic A/B package: only this entry's Unix mode differs from the base build.",
        })
        for name in ("build-info.json", "ARTIFACTS.txt"):
            pass
        assets = [os.path.basename(out_ipa), "build-info.json", "ARTIFACTS.txt"]
        base_info["releaseAssets"] = sorted(assets)
        base_info["releaseAssetCount"] = len(assets)
        info_path = os.path.join(out_dir, "build-info.json")
        json.dump(base_info, open(info_path, "w", encoding="utf-8", newline="\n"), indent=2, sort_keys=True)
        open(info_path, "a", encoding="utf-8", newline="\n").write("\n")
        rows = []
        for name in assets:
            if name == "ARTIFACTS.txt":
                continue
            path = os.path.join(out_dir, name)
            rows.append((name, hashlib.sha256(open(path, "rb").read()).hexdigest(), os.path.getsize(path)))
        artifacts_path = os.path.join(out_dir, "ARTIFACTS.txt")
        with open(artifacts_path, "w", encoding="utf-8", newline="\n") as handle:
            handle.write("# openmaid.ios.artifacts/1 - sha256, bytes, file; diagnostic A/B package\n")
            for name, digest, size in rows:
                handle.write(f"{digest}  {size:>10}  {name}\n")
        rows.append(("ARTIFACTS.txt",
                     hashlib.sha256(open(artifacts_path, "rb").read()).hexdigest(),
                     os.path.getsize(artifacts_path)))
        with open(os.path.join(out_dir, "SHA256SUMS.txt"), "w", encoding="utf-8", newline="\n") as handle:
            for name, digest, size in sorted(rows):
                handle.write(f"{digest}  ./{name}\n")
        print("release set:")
        for name, digest, size in sorted(rows):
            print(f"  {digest}  {size:>10}  {name}")
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
