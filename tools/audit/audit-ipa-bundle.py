#!/usr/bin/env python3
"""Audits what an IPA says about itself, because the installer reads exactly that.

`IXErrorDomain Code=13 / Missing bundle ID` is not a crash: the installer extracted the archive,
looked for Payload/<name>.app/Info.plist, and found no CFBundleIdentifier (or an unexpected app
directory name). This tool prints, per package, the facts the installer uses and a one-line
install verdict.

    py -3 tools/audit/audit-ipa-bundle.py --ipa a.ipa [--ipa b.ipa ...]

Exit code 1 when any package would fail to install.
"""

from __future__ import annotations

import argparse
import plistlib
import sys
import zipfile

KEYS = ("CFBundleIdentifier", "CFBundleExecutable", "CFBundleName", "CFBundleDisplayName",
        "CFBundlePackageType", "CFBundleShortVersionString", "CFBundleVersion",
        "MinimumOSVersion", "UIFileSharingEnabled")


def audit(path: str) -> dict:
    z = zipfile.ZipFile(path)
    infos = z.infolist()
    names = [i.filename for i in infos if not i.filename.endswith("/")]
    apps = sorted({n.split("/")[1] for n in names if n.startswith("Payload/") and len(n.split("/")) > 1})
    row = {"ipa": path, "bytes": sum(i.file_size for i in infos), "apps": apps, "plist_ok": False,
           "keys": {}, "verdict": "", "notes": []}
    if len(apps) != 1 or not apps[0].endswith(".app"):
        row["verdict"] = "结构异常：Payload 下不是恰好一个 *.app（%s）" % apps
        z.close()
        return row
    app = "Payload/" + apps[0] + "/"
    plist_name = app + "Info.plist"
    row["app_dir"] = app
    if plist_name not in names:
        row["verdict"] = "结构异常：缺 %s" % plist_name
        z.close()
        return row
    try:
        p = plistlib.loads(z.read(plist_name))
    except Exception as exc:  # noqa: BLE001
        row["verdict"] = "结构异常：Info.plist 解析失败 %s" % exc
        z.close()
        return row
    row["plist_ok"] = True
    row["keys"] = {k: p.get(k) for k in KEYS}

    # installer verdict first (bundle id), then launch-shape checks
    if not p.get("CFBundleIdentifier"):
        row["verdict"] = "不可安装：缺 CFBundleIdentifier（IXErrorDomain 13 / Missing bundle ID）"
        z.close()
        return row
    if not p.get("CFBundleExecutable"):
        row["verdict"] = "不可安装：缺 CFBundleExecutable"
        z.close()
        return row
    exe = app + p["CFBundleExecutable"]
    if exe not in names:
        row["verdict"] = "结构异常：CFBundleExecutable=%r 不在包内" % p["CFBundleExecutable"]
        z.close()
        return row
    main_mode = next(((i.external_attr >> 16) & 0xFFFF for i in infos if i.filename == exe), 0)
    bad_100666 = [i.filename for i in infos if not i.filename.endswith("/")
                  and ((i.external_attr >> 16) & 0xFFFF) == 0o100666]
    row["main_mode"] = "%o" % main_mode

    # A signer walks every nested bundle: one framework/appex without CFBundleIdentifier fails the
    # whole install (IXErrorDomain 13), so check each of them, not only the main app.
    nested = {}
    for n in names:
        parts = n.split("/")
        for i, p in enumerate(parts):
            if p.endswith((".framework", ".appex", ".bundle")):
                nested["/".join(parts[:i + 1])] = True
    for bundle in sorted(nested):
        info = bundle + "/Info.plist"
        if info not in names:
            nested[bundle] = "Info.plist MISSING"
            continue
        try:
            p2 = plistlib.loads(z.read(info))
        except Exception as exc:  # noqa: BLE001
            nested[bundle] = "unparseable: %s" % exc
            continue
        cid = p2.get("CFBundleIdentifier")
        nested[bundle] = cid if isinstance(cid, str) and cid.strip() else "MISSING/EMPTY"
    row["nested"] = nested
    nested_bad = [k for k, v in nested.items() if v in ("MISSING/EMPTY",) or str(v).startswith(("Info.plist", "unparseable"))]

    if not main_mode & 0o111:
        row["verdict"] = "不可安装/不可启动：主可执行无 x 位（mode=%o）" % main_mode
        z.close()
        return row
    if nested_bad:
        row["verdict"] = "不可安装：嵌套 bundle 缺 CFBundleIdentifier（%s）" % ", ".join(nested_bad)
        z.close()
        return row
    if bad_100666:
        row["notes"].append("有 %d 个 100666 文件" % len(bad_100666))
    row["verdict"] = "可安装" if not bad_100666 else "可安装（结构告警）"
    z.close()
    return row


def main() -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("--ipa", action="append", required=True)
    args = ap.parse_args()
    rows = [audit(p) for p in args.ipa]
    bad = 0
    print("%-32s %-14s %-34s %-16s %s" % ("ipa", "app dir", "CFBundleIdentifier", "main mode", "verdict"))
    for r in rows:
        print("%-32s %-14s %-34s %-16s %s" % (
            r["ipa"].rstrip("/").split("\\")[-2] if "\\" in r["ipa"] else r["ipa"],
            (r.get("app_dir") or "-").replace("Payload/", "").rstrip("/"),
            str(r["keys"].get("CFBundleIdentifier")), str(r.get("main_mode", "-")), r["verdict"]))
        if r["verdict"] != "可安装" and r["verdict"] != "可安装（结构告警）":
            bad += 1
    print()
    for r in rows:
        print("==", r["ipa"])
        print("   app dir :", r.get("app_dir"), "| apps under Payload:", r["apps"])
        for k, v in r["keys"].items():
            print("   %-26s %r" % (k, v))
        if r["notes"]:
            print("   notes   :", r["notes"])
        for bundle, value in (r.get("nested") or {}).items():
            print("   nested %-44s id=%r" % (bundle.split("/")[-1], value))
        print("   VERDICT :", r["verdict"])
    print()
    print("RESULT: %s (%d package(s) not installable)" % ("PASS" if bad == 0 else "FAIL", bad))
    return 0 if bad == 0 else 1


if __name__ == "__main__":
    raise SystemExit(main())
