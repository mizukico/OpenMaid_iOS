#!/usr/bin/env python3
"""Audits an IPA's launch-time linkage: what dyld must load before main() runs, and whether it is there.

A package that installs and then exits at launch is usually decided before any of our code runs:
the main executable names dylibs with LC_LOAD_DYLIB, dyld resolves them through LC_RPATH inside the
bundle, and a missing or improperly signed entry ends the process with no UI. This tool prints:

  * entry modes (the main executable, every nested framework/dylib binary)
  * the main executable's LC_LOAD_DYLIB / LC_LOAD_WEAK_DYLIB / LC_RPATH, each dependency resolved
    against the bundle ("system" for /usr/lib and /System/Library, else exists/missing)
  * each nested framework's Info.plist (CFBundleExecutable/Identifier/PackageType/MinimumOSVersion)
    and Mach-O facts (filetype, LC_ID_DYLIB, non-system dependencies)
  * signature artefacts (_CodeSignature / CodeResources / SC_Info)

    py -3 tools/audit/audit-ipa-load-commands.py --ipa a.ipa [--ipa b.ipa]

Read-only. Exit code 1 if any dependency cannot be resolved inside the bundle.
"""

from __future__ import annotations

import argparse
import plistlib
import struct
import sys
import zipfile

LC_LOAD = {0xC: "LC_LOAD_DYLIB", 0x80000018: "LC_LOAD_WEAK_DYLIB",
           0x8000001F: "LC_REEXPORT_DYLIB", 0x80000023: "LC_LOAD_UPWARD_DYLIB"}
LC_BUILD_VERSION, LC_RPATH, LC_ID_DYLIB, LC_CODE_SIGNATURE = 0x32, 0x8000001C, 0xD, 0x1D


def macho(data: bytes) -> dict:
    if struct.unpack_from("<I", data, 0)[0] != 0xFEEDFACF:
        return {"error": "not a 64-bit Mach-O"}
    cputype, _sub, filetype, ncmds, _size, flags = struct.unpack_from("<iIIIII", data, 4)
    out = {"cputype": hex(cputype), "filetype": filetype, "flags": flags,
           "loads": [], "rpaths": [], "id": None, "minos": None, "codesig": None}
    off = 32
    for _ in range(ncmds):
        cmd, cmdsize = struct.unpack_from("<II", data, off)
        if cmd in LC_LOAD:
            no = struct.unpack_from("<I", data, off + 8)[0]
            out["loads"].append((LC_LOAD[cmd], data[off + no:off + cmdsize].split(b"\x00", 1)[0].decode("utf-8", "replace")))
        elif cmd == LC_RPATH:
            no = struct.unpack_from("<I", data, off + 8)[0]
            out["rpaths"].append(data[off + no:off + cmdsize].split(b"\x00", 1)[0].decode("utf-8", "replace"))
        elif cmd == LC_ID_DYLIB:
            no = struct.unpack_from("<I", data, off + 8)[0]
            out["id"] = data[off + no:off + cmdsize].split(b"\x00", 1)[0].decode("utf-8", "replace")
        elif cmd == LC_BUILD_VERSION:
            _p, minos, sdk, _n = struct.unpack_from("<IIII", data, off + 8)
            out["minos"] = "%d.%d.%d" % ((minos >> 16) & 0xFFFF, (minos >> 8) & 0xFF, minos & 0xFF)
        elif cmd == LC_CODE_SIGNATURE:
            out["codesig"] = struct.unpack_from("<II", data, off + 8)
        off += cmdsize
    return out


def resolve(dep: str, app: str, names: set) -> str:
    if dep.startswith("/usr/lib/") or dep.startswith("/System/"):
        return "system"
    if dep.startswith("@rpath/"):
        cand = app + "Frameworks/" + dep[len("@rpath/"):]
        return cand if cand in names else "MISSING " + cand
    if dep.startswith("@executable_path/"):
        cand = app + dep[len("@executable_path/"):]
        return cand if cand in names else "MISSING " + cand
    if dep.startswith("@loader_path/"):
        return "loader-relative (not resolved here)"
    return dep if dep in names else "MISSING " + dep


def audit(path: str) -> int:
    problems = 0
    print("=" * 100)
    print(path)
    z = zipfile.ZipFile(path)
    infos = z.infolist()
    names = {i.filename for i in infos if not i.filename.endswith("/")}
    app = None
    for n in names:
        parts = n.split("/")
        if len(parts) >= 3 and parts[0] == "Payload" and parts[1].endswith(".app"):
            app = "Payload/" + parts[1] + "/"
            break
    if not app:
        print("  no Payload/*.app")
        z.close()
        return 1

    plist = plistlib.loads(z.read(app + "Info.plist"))
    exe = app + plist["CFBundleExecutable"]
    print("  bundle id      :", plist.get("CFBundleIdentifier"), "| executable:", plist.get("CFBundleExecutable"))

    print("  -- entry modes")
    for i in infos:
        if i.filename.endswith("/"):
            continue
        mode = (i.external_attr >> 16) & 0xFFFF
        interesting = (i.filename == exe or ".framework/" in i.filename or i.filename.endswith(".dylib"))
        if interesting:
            print("     %-64s mode=%o%s" % (i.filename, mode, " EXEC" if mode & 0o111 else ""))

    facts = macho(z.read(exe))
    print("  -- %s: cputype=%s filetype=%d flags=%#x minos=%s codesig=%s"
          % (plist["CFBundleExecutable"], facts.get("cputype"), facts.get("filetype"),
             facts.get("flags", 0), facts.get("minos"), facts.get("codesig")))
    print("     rpaths:", facts.get("rpaths"))
    for kind, dep in facts.get("loads", []):
        target = resolve(dep, app, names)
        bad = target.startswith("MISSING")
        problems += 1 if bad else 0
        print("     %-22s %-58s -> %s" % (kind, dep, target))

    frameworks = sorted({n.split("/Frameworks/")[1].split("/")[0] for n in names if "/Frameworks/" in n})
    for fw in frameworks:
        fwbin = app + "Frameworks/" + fw + "/" + fw.replace(".framework", "")
        fwinfo = app + "Frameworks/" + fw + "/Info.plist"
        print("  -- framework", fw)
        if fwinfo in names:
            p = plistlib.loads(z.read(fwinfo))
            print("     Info.plist: bundle=%r executable=%r type=%r minOS=%r"
                  % (p.get("CFBundleIdentifier"), p.get("CFBundleExecutable"),
                     p.get("CFBundlePackageType"), p.get("MinimumOSVersion")))
        else:
            print("     Info.plist: MISSING")
            problems += 1
        if fwbin in names:
            fm = macho(z.read(fwbin))
            non_system = [d for _k, d in fm.get("loads", []) if not (d.startswith("/usr/lib/") or d.startswith("/System/"))]
            print("     binary: filetype=%d id=%r minos=%s codesig=%s non-system deps=%s"
                  % (fm.get("filetype"), fm.get("id"), fm.get("minos"), fm.get("codesig"), non_system or "none"))
            problems += 1 if non_system else 0
        else:
            print("     binary: MISSING", fwbin)
            problems += 1

    arts = [n for n in names if "_CodeSignature" in n or "CodeResources" in n or "SC_Info" in n]
    print("  -- signature artefacts:", arts or "none")
    z.close()
    return problems


def main() -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("--ipa", action="append", required=True)
    args = ap.parse_args()
    problems = 0
    for path in args.ipa:
        problems += audit(path)
    print()
    print("RESULT: %s (problems=%d)" % ("PASS" if problems == 0 else "REVIEW", problems))
    return 0 if problems == 0 else 1


if __name__ == "__main__":
    raise SystemExit(main())
