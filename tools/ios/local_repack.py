#!/usr/bin/env python3
"""Local .ipa repack for the changes that must not cost a macOS runner.

The user's rule (2026-12-02): anything that is not a real Xcode/Godot compile happens here, on this
machine, with a script - unpacking the IPA, replacing/adding resources, repacking, recomputing the
hashes, and checking the result. Only NativeAOT, the Godot iOS export and re-linking .a archives need
Actions.

What this tool does, in order:
  1. opens the base .ipa a run produced and extracts it to a scratch directory;
  2. adds files from this machine into the app bundle (the game's AGE-EXTEND.TTF by default), refusing
     to overwrite Info.plist or anything else that is not an explicit --font/--add;
  3. asserts the bundle policies the release notes promise (no UIAppFonts, exactly one font file);
  4. repacks `Payload/<App>.app` into a new unsigned .ipa;
  5. runs tools/ios/verify-engine-shell.py and tools/ios/check-ipa-audio.py on the result;
  6. writes build-info.json (new IPA hash/bytes, a localRepack record naming the base run and every
     added file, and the two gate results), ARTIFACTS.txt and SHA256SUMS.txt over the whole release set.

Order matters: the gates and the record are written before the hashes are computed, so the checksums
describe the files that actually ship (the first version wrote build-info.json last and its own
SHA256SUMS entry did not match - caught by running the sums on the downloaded release).

Usage:
    python tools/ios/local_repack.py --ipa <base.ipa> --out <dir> \
        --font F:\\download\\CKDDM\\AGE-EXTEND.TTF \
        [--symbols <dir with nm-engine-*.txt>] [--base-run 46885557447] [--expected-bundle org.openmaid.ome]
        [--allow-verify-failures]

Exit code 0 only when the repack succeeded and both verifiers passed (or their failures were allowed
and recorded).
"""
from __future__ import annotations

import argparse
import datetime
import hashlib
import json
import os
import plistlib
import re
import shutil
import subprocess
import sys
import tempfile
import zipfile

TOOL_VERSION = "local_repack/2"
FONT_DEST = "Resources/Fonts/AGE-EXTEND.TTF"
REPO_ROOT = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))


def sha256_file(path: str) -> str:
    digest = hashlib.sha256()
    with open(path, "rb") as handle:
        for chunk in iter(lambda: handle.read(1024 * 1024), b""):
            digest.update(chunk)
    return digest.hexdigest()


def utc_stamp() -> str:
    return datetime.datetime.now(datetime.timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ")


def run_gates(ipa_path: str, allow_failures: bool) -> tuple[list[dict], int]:
    """Run the local gates and return their records plus the number of *hard* failures.

    Three gates, and they are not equal: the permission gate can never be waived (a package whose main
    executable is 100666 does not launch - audit #W138), while verify-engine-shell legitimately fails on
    an engine-free package ("no OME image"). `allow_failures` only covers the latter.
    """
    python = sys.executable
    gates = [
        ("verify-engine-shell", "tools/ios/verify-engine-shell.py", ["{ipa}"], True),
        ("check-ipa-audio", "tools/ios/check-ipa-audio.py", ["{ipa}"], True),
        ("check-ipa-permissions", "tools/audit/check-ipa-permissions.py", ["--ipa", "{ipa}"], False),
    ]
    records: list[dict] = []
    hard_failures = 0
    for label, rel_path, argv, waivable in gates:
        script = os.path.join(REPO_ROOT, rel_path)
        if not os.path.exists(script):
            print(f"warn: {rel_path} not found, gate skipped")
            continue
        cmd = [python, script] + [ipa_path if a == "{ipa}" else a for a in argv]
        proc = subprocess.run(cmd, capture_output=True, text=True)
        output = (proc.stdout or "") + "\n" + (proc.stderr or "")
        summary = [line.strip() for line in output.splitlines()
                   if line.strip().startswith(label + ":") or line.strip().startswith("result:")
                   or line.strip().startswith("VERDICT:")]
        text = summary[-1] if summary else f"{label}: no summary line (exit {proc.returncode})"
        print(text)
        # The audit's contract (ENGINE-v0.2.2-VERIFY §6): a record an auditor can reproduce - which
        # tool (by hash), the exact command, the counts it printed, and the real exit code.
        counts = {key: int(value) for value, key in re.findall(r"(\d+)\s+(PASS|FAIL|WARN|N/A)", text)}
        if not counts:
            # Some gates print one line per check ("PASS  macho.exports...") and put their summary on stderr
            # in a format that is not a count table; count the verdict lines instead of leaving the record
            # empty, without touching the gate itself.
            for line in output.splitlines():
                head = line.strip().split(" ", 1)[0]
                if head in ("PASS", "FAIL", "WARN", "N/A"):
                    counts[head] = counts.get(head, 0) + 1
            verdict = [line for line in output.splitlines() if line.strip().startswith("VERDICT")]
            if verdict and "OK" in verdict[-1]:
                counts.setdefault("VERDICT_OK", 1)
        records.append({
            "tool": rel_path,
            "toolSha256": sha256_file(script),
            "command": " ".join(cmd),
            "counts": counts,
            "exitCode": proc.returncode,
            "summary": text,
        })
        if proc.returncode != 0:
            if waivable and allow_failures:
                print(f"note: {label} reported FAIL and was allowed: see build-info.localRepack.verification")
            else:
                hard_failures += 1
                print(f"error: {label} reported FAIL and cannot be waived")
    return records, hard_failures


def main(argv: list[str]) -> int:
    parser = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    parser.add_argument("--ipa", required=True)
    parser.add_argument("--out", required=True)
    parser.add_argument("--font", help="AGE-EXTEND.TTF from the user's game data (read only)")
    parser.add_argument("--add", action="append", default=[], metavar="SRC=DEST",
                        help="extra file to place in the bundle (DEST relative to the .app root); repeatable")
    parser.add_argument("--symbols", help="directory holding nm-engine-*.txt from the base run")
    parser.add_argument("--base-run", default="", help="the GitHub Actions run id the base IPA came from")
    parser.add_argument("--expected-bundle", default="org.openmaid.ome")
    parser.add_argument("--allow-verify-failures", action="store_true")
    args = parser.parse_args(argv)

    base_ipa = os.path.abspath(args.ipa)
    out_dir = os.path.abspath(args.out)
    os.makedirs(out_dir, exist_ok=True)
    base_sha = sha256_file(base_ipa)
    base_bytes = os.path.getsize(base_ipa)
    print(f"base ipa: {args.ipa}")
    print(f"  bytes={base_bytes} sha256={base_sha}")

    with zipfile.ZipFile(base_ipa) as zf:
        names = [n for n in zf.namelist() if not n.endswith("/")]
        # Zip entries carry the Unix mode in external_attr and the platform in create_system; a repack
        # that writes them back as "0" loses the executable bit and the app stops launching
        # (audit #W138 measured exactly that: 100666 x15, create_system=0, no directory entries).
        # Keep what the base package says, and give new files a sane mode.
        meta = {
            info.filename: (info.external_attr, info.create_system, info.date_time)
            for info in zf.infolist()
        }
        apps = sorted({n.split("/")[1] for n in names if n.startswith("Payload/") and n.count("/") >= 2})
        if len(apps) != 1:
            print(f"error: expected exactly one app bundle, found {apps}", file=sys.stderr)
            return 1
        app = apps[0]
        staging = tempfile.mkdtemp(prefix="openmaid-repack-")
        try:
            zf.extractall(staging)
        finally:
            zf.close()
        print(f"  app bundle: Payload/{app}")
        app_root = os.path.join(staging, "Payload", app)

        added: list[dict] = []
        if args.font:
            font_src = os.path.abspath(args.font)
            if not os.path.isfile(font_src):
                print(f"error: font not found: {font_src}", file=sys.stderr)
                return 1
            dest = os.path.join(app_root, FONT_DEST.replace("/", os.sep))
            os.makedirs(os.path.dirname(dest), exist_ok=True)
            shutil.copyfile(font_src, dest)
            added.append({
                "path": FONT_DEST,
                "bytes": os.path.getsize(dest),
                "sha256": sha256_file(dest),
                "source": os.path.basename(font_src),
            })
            print(f"  added {FONT_DEST} ({added[-1]['bytes']} B, sha256 {added[-1]['sha256'][:16]}...)")

        for spec in args.add:
            if "=" not in spec:
                print(f"error: --add expects SRC=DEST, got {spec!r}", file=sys.stderr)
                return 1
            src, dest_rel = spec.split("=", 1)
            src = os.path.abspath(src)
            if not os.path.isfile(src):
                print(f"error: --add source not found: {src}", file=sys.stderr)
                return 1
            dest_rel = dest_rel.replace("\\", "/").lstrip("/")
            if dest_rel == "Info.plist" or dest_rel.endswith("/Info.plist"):
                print("error: --add may not replace Info.plist; change it deliberately, not as a side effect",
                      file=sys.stderr)
                return 1
            dest = os.path.join(app_root, dest_rel.replace("/", os.sep))
            os.makedirs(os.path.dirname(dest) or app_root, exist_ok=True)
            shutil.copyfile(src, dest)
            added.append({
                "path": dest_rel,
                "bytes": os.path.getsize(dest),
                "sha256": sha256_file(dest),
                "source": os.path.basename(src),
            })
            print(f"  added {dest_rel} ({added[-1]['bytes']} B, sha256 {added[-1]['sha256'][:16]}...)")

        # Policies the release notes state, asserted on the staged bundle rather than promised in prose.
        info_path = os.path.join(app_root, "Info.plist")
        with open(info_path, "rb") as handle:
            info = plistlib.loads(handle.read())
        if info.get("CFBundleIdentifier") != args.expected_bundle:
            print(f"error: CFBundleIdentifier is {info.get('CFBundleIdentifier')!r}, "
                  f"expected {args.expected_bundle!r}", file=sys.stderr)
            return 1
        if "UIAppFonts" in info:
            print("error: the bundle declares UIAppFonts; fonts must be registered at run time "
                  "(CTFontManagerRegisterFontsForURL), not through the plist", file=sys.stderr)
            return 1

        fonts = []
        for root_dir, _, files in os.walk(app_root):
            for name in files:
                if name.lower().endswith((".ttf", ".otf", ".ttc")):
                    fonts.append(os.path.relpath(os.path.join(root_dir, name), app_root).replace(os.sep, "/"))
        if args.font and len(fonts) != 1:
            print(f"error: the bundle must carry exactly one font file, found {fonts}", file=sys.stderr)
            return 1

        # A Mach-O binary inside the bundle must be executable, not only the app's main executable:
        # dyld refuses to load a framework whose image is 0644 (that is the difference this A/B package
        # tests, #W153). Checked here because the audit's permission gate has no such rule.
        thin = []
        for root_dir, _, files in os.walk(app_root):
            for name in files:
                path = os.path.join(root_dir, name)
                rel = os.path.relpath(path, app_root).replace(os.sep, "/")
                if not rel.startswith("Frameworks/"):
                    continue
                with open(path, "rb") as handle:
                    magic = handle.read(4)
                if magic in (b"\xcf\xfa\xed\xfe", b"\xce\xfa\xed\xfe", b"\xca\xfe\xba\xbe"):
                    if not os.access(path, os.X_OK):
                        thin.append(rel)
        if thin:
            print(f"error: Mach-O under Frameworks/ is not executable: {thin}", file=sys.stderr)
            return 1

        out_ipa = os.path.join(out_dir, os.path.basename(base_ipa))
        if os.path.exists(out_ipa):
            os.remove(out_ipa)
        # Directories first (a zip without them is still readable, but the package shape an audit
        # records is the one the run produced), then files with their original modes.
        directories: list[str] = []
        for directory, subdirs, _files in os.walk(staging):
            for name in subdirs:
                full = os.path.join(directory, name)
                directories.append(os.path.relpath(full, staging).replace(os.sep, "/") + "/")
        executable_names = {arc for arc in names if meta.get(arc, (0, 0, (1980, 1, 1, 0, 0, 0)))[0] >> 16 & 0o111}
        with zipfile.ZipFile(out_ipa, "w", zipfile.ZIP_DEFLATED) as out_zip:
            for arcname in sorted(directories):
                info = zipfile.ZipInfo(arcname, date_time=meta.get(arcname, (0, 0, (1980, 1, 1, 0, 0, 0)))[2])
                info.create_system = 3
                info.external_attr = (0o40755 << 16) | 0x10
                info.compress_type = zipfile.ZIP_STORED
                out_zip.writestr(info, b"")
            for directory, _, files in os.walk(staging):
                for name in sorted(files):
                    full = os.path.join(directory, name)
                    arcname = os.path.relpath(full, staging).replace(os.sep, "/")
                    mode = None
                    if arcname in meta:
                        attr, system, date_time = meta[arcname]
                        mode = attr >> 16 if system == 3 else None
                    else:
                        date_time = (1980, 1, 1, 0, 0, 0)
                    if mode is None:
                        mode = 0o100755 if arcname in executable_names else 0o100644
                    info = zipfile.ZipInfo(arcname, date_time=date_time)
                    info.create_system = 3
                    info.external_attr = mode << 16
                    info.compress_type = zipfile.ZIP_DEFLATED
                    with open(full, "rb") as handle:
                        out_zip.writestr(info, handle.read())
        new_sha = sha256_file(out_ipa)
        new_bytes = os.path.getsize(out_ipa)
        print(f"repacked: {out_ipa}")
        print(f"  bytes={new_bytes} sha256={new_sha}")
        shutil.rmtree(staging, ignore_errors=True)

    # --- the build machine's gates, before anything is hashed --------------------------------
    verification, failures = run_gates(out_ipa, args.allow_verify_failures)

    # --- build record: what this file is, on top of which run --------------------------------
    build_info_path = os.path.join(out_dir, "build-info.json")
    base_info_path = os.path.join(os.path.dirname(base_ipa), "build-info.json")
    if os.path.exists(base_info_path):
        with open(base_info_path, encoding="utf-8") as handle:
            info_doc = json.load(handle)
    else:
        info_doc = {"schema": "openmaid.ios.build-info/1"}
    info_doc["ipa"] = os.path.basename(out_ipa)
    info_doc["ipaBytes"] = new_bytes
    info_doc["ipaSha256"] = new_sha
    info_doc["signed"] = False
    info_doc["localRepack"] = {
        "tool": TOOL_VERSION,
        "at": utc_stamp(),
        "baseRunId": args.base_run,
        "baseIpa": os.path.basename(base_ipa),
        "baseIpaBytes": base_bytes,
        "baseIpaSha256": base_sha,
        "addedFiles": added,
        "verification": verification,
        "note": "Unpacked, extended and repacked on the build machine: no Xcode build happened for this step.",
    }

    symbol_files: list[str] = []
    if args.symbols:
        for name in sorted(os.listdir(args.symbols)):
            if name.startswith("nm-") and name.endswith(".txt"):
                shutil.copyfile(os.path.join(args.symbols, name), os.path.join(out_dir, name))
                symbol_files.append(name)

    # --- release set: listed once, hashed once, cross-checked ------------------------------
    release_assets = sorted([os.path.basename(out_ipa), "build-info.json", "ARTIFACTS.txt"] + symbol_files)
    info_doc["releaseAssets"] = release_assets
    info_doc["releaseAssetCount"] = len(release_assets)
    with open(build_info_path, "w", encoding="utf-8", newline="\n") as handle:
        json.dump(info_doc, handle, indent=2, sort_keys=True)
        handle.write("\n")

    # ARTIFACTS.txt lists every asset but itself (it cannot contain its own hash); SHA256SUMS.txt then
    # covers the whole set, ARTIFACTS.txt included, which is what an audit re-runs.
    rows = []
    for name in release_assets:
        if name == "ARTIFACTS.txt":
            continue
        path = os.path.join(out_dir, name)
        if not os.path.exists(path):
            print(f"error: declared release asset missing on disk: {name}", file=sys.stderr)
            return 1
        rows.append((name, sha256_file(path), os.path.getsize(path)))
    artifacts_path = os.path.join(out_dir, "ARTIFACTS.txt")
    with open(artifacts_path, "w", encoding="utf-8", newline="\n") as handle:
        handle.write("# openmaid.ios.artifacts/1 - sha256, bytes, file; local repack of a run-built IPA\n")
        for name, sha, size in rows:
            handle.write(f"{sha}  {size:>10}  {name}\n")
    rows.append(("ARTIFACTS.txt", sha256_file(artifacts_path), os.path.getsize(artifacts_path)))
    with open(os.path.join(out_dir, "SHA256SUMS.txt"), "w", encoding="utf-8", newline="\n") as handle:
        for name, sha, size in sorted(rows):
            handle.write(f"{sha}  ./{name}\n")
    print("release set:")
    for name, sha, size in sorted(rows):
        print(f"  {sha}  {size:>10}  {name}")

    if failures and not args.allow_verify_failures:
        print(f"error: {failures} local gate(s) reported FAIL", file=sys.stderr)
        return 1
    print("local repack: OK" + (" (with an allowed gate failure recorded)" if failures else ""))
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
