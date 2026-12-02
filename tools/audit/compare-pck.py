#!/usr/bin/env python3
"""Compares two Godot pck files: entries, project settings, fonts, dangling references, placeholders.

Built for the "the older package draws, the newer one is black" class of question: it prints what the
two packs differ in, and specifically whether any font resource is packed (a UI that relies on a
runtime theme font but ships no font file can draw nothing but the (black) clear colour).

    py -3 tools/audit/compare-pck.py --a old.pck --b new.pck [--json out.json]

Read-only.
"""

from __future__ import annotations

import argparse
import hashlib
import importlib.util
import json
import re
import struct
import sys

KEYS = [
    b"application/run/main_scene",
    b"application/config/name",
    b"display/window/size/viewport_width",
    b"display/window/size/viewport_height",
    b"rendering/environment/defaults/default_clear_color",
]
FONT_EXT = (".ttf", ".otf", ".fontdata", ".woff", ".woff2")
PLACEHOLDERS = (b"__APP_NAME__", b"__BUNDLE_ID__", b"__TEAM_ID__")
REF = re.compile(rb"res://[A-Za-z0-9_/\.\-]+")


def load_inspector():
    here = __file__.rsplit("\\", 1)[0] if "\\" in __file__ else "."
    spec = importlib.util.spec_from_file_location("inspect_pck", here + "/inspect-pck.py")
    mod = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(mod)
    return mod


def settings(pb: bytes):
    out = {}
    for key in KEYS:
        idx = pb.find(key)
        if idx < 0:
            out[key.decode()] = None
            continue
        end = pb.find(b"\x00", idx)
        tail = pb[end + 1:end + 1 + 60]
        # value is a variant: a 4-byte length-prefixed string or a 4-byte number after a type tag
        as_text = None
        m = re.search(rb"res://[A-Za-z0-9_/\.\-]+", tail)
        if m:
            as_text = m.group().decode()
        (first,) = struct.unpack_from("<i", tail, 0) if len(tail) >= 4 else (None,)
        (second,) = struct.unpack_from("<i", tail, 4) if len(tail) >= 8 else (None,)
        colour = struct.unpack_from("<4f", pb, idx)[0] if False else None
        out[key.decode()] = {"text": as_text, "u32_0": first, "u32_1": second,
                             "hex": tail[:20].hex()}
    return out


def describe(path: str):
    pc = load_inspector()
    info = pc.read_entries(path)
    names = [e["path"] for e in info["entries"]]
    pb = next((e["data"] for e in info["entries"] if e["path"] == "project.binary"), b"")
    blob = b"".join(e["data"] for e in info["entries"])
    refs = sorted({m.group().rstrip(b"\x00").decode("latin-1") for m in REF.finditer(blob)})
    missing = [r for r in refs if r[len("res://"):] not in names and not r.startswith("res://.godot")]
    fonts = [n for n in names if n.lower().endswith(FONT_EXT)]
    placeholders = {p.decode(): blob.count(p) for p in PLACEHOLDERS}
    return {
        "path": path,
        "bytes": sum(e["size"] for e in info["entries"]),
        "entries": len(names),
        "names": names,
        "project_binary_sha256": hashlib.sha256(pb).hexdigest(),
        "settings": settings(pb),
        "fonts": fonts,
        "placeholders": placeholders,
        "missing_refs": missing,
        "scenes": [n for n in names if n.endswith(".scn")],
        "remaps": [n for n in names if n.endswith(".remap")],
    }


def main() -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("--a", required=True)
    ap.add_argument("--b", required=True)
    ap.add_argument("--json", default=None)
    args = ap.parse_args()

    a, b = describe(args.a), describe(args.b)
    print("A %s: %d entries, project.binary sha256=%s" % (a["path"], a["entries"], a["project_binary_sha256"][:16]))
    print("B %s: %d entries, project.binary sha256=%s" % (b["path"], b["entries"], b["project_binary_sha256"][:16]))
    print("project.binary identical:", a["project_binary_sha256"] == b["project_binary_sha256"])
    print()
    print("entries only in A:", sorted(set(a["names"]) - set(b["names"])) or "none")
    print("entries only in B:", sorted(set(b["names"]) - set(a["names"])) or "none")
    print()
    print("fonts packed:")
    print("   A:", a["fonts"] or "NONE")
    print("   B:", b["fonts"] or "NONE")
    print("placeholders:", {"A": {k: v for k, v in a["placeholders"].items() if v},
                          "B": {k: v for k, v in b["placeholders"].items() if v}})
    print()
    print("scenes/remaps:")
    for label, d in (("A", a), ("B", b)):
        print("   %s scn=%d remap=%d missing_refs=%s" % (label, len(d["scenes"]), len(d["remaps"]), d["missing_refs"]))
    print()
    print("settings (A vs B):")
    for key in a["settings"]:
        va, vb = a["settings"][key], b["settings"][key]
        same = va == vb
        print("   %-52s %s" % (key, "same" if same else "DIFF"))
        if not same:
            print("      A=%s" % va)
            print("      B=%s" % vb)

    if args.json:
        with open(args.json, "w", encoding="utf-8") as fh:
            json.dump({"a": a, "b": b}, fh, ensure_ascii=False, indent=2)
        print("json -> %s" % args.json)
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
