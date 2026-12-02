#!/usr/bin/env python3
"""Prove an exported iOS IPA really contains Godot's Ogg/Vorbis (and WAV) decoders.

    python3 tools/ios/check-ipa-audio.py OpenMaidSpike-release.ipa [--json out.json]

A module can be missing from an export template while every screen still looks right, so nothing
short of the shipped binary decides this. The checks are byte searches for strings that only exist
when the corresponding code was compiled in:

  * ``vorbis_synthesis_idheader`` — called from modules/vorbis/audio_stream_ogg_vorbis.cpp, so the
    string exists only if libvorbis and the module object files are linked into the app;
  * ``AudioStreamOggVorbis`` / ``OggPacketSequence`` — the registered class names, written by
    ClassDB when the module registers its types;
  * the same class names in the managed framework binary — the exported C# bindings.

``AudioStreamWAV`` is core (scene/resources/audio_stream_wav.cpp), so its string only proves the
class is registered, which is what we need for RIFF audio.

Exit code 0 means every check passed. No network, no game data: only the IPA you already built.
"""

from __future__ import annotations

import argparse
import json
import sys
import zipfile
from pathlib import Path

NATIVE_NEEDLES = [
    (b"vorbis_synthesis_idheader", "vorbis module C++ (libvorbis + module objects)"),
    (b"AudioStreamOggVorbis", "Ogg/Vorbis class registered in ClassDB"),
    (b"OggPacketSequence", "Ogg demuxer class registered in ClassDB"),
    (b"AudioStreamWAV", "WAV class (core) registered in ClassDB"),
]
MANAGED_NEEDLES = [
    (b"AudioStreamOggVorbis", "managed binding for Ogg/Vorbis"),
    (b"AudioStreamWAV", "managed binding for WAV"),
]


def read_zip_member(archive: zipfile.ZipFile, name: str) -> bytes:
    with archive.open(name) as handle:
        return handle.read()


def app_root(names: list[str]) -> str:
    roots = {n.split("/")[1] for n in names if n.startswith("Payload/") and "/" in n[len("Payload/") :]}
    candidates = [r for r in roots if r.endswith(".app")]
    if not candidates:
        raise SystemExit("no Payload/*.app in the IPA")
    return f"Payload/{candidates[0]}"


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("ipa", type=Path)
    parser.add_argument("--json", type=Path)
    args = parser.parse_args()

    with zipfile.ZipFile(args.ipa) as archive:
        names = archive.namelist()
        root = app_root(names)

        # The engine executable sits directly inside the .app; frameworks live under Frameworks/.
        depth2 = [n for n in names if n.startswith(root + "/") and n.count("/") == root.count("/") + 1]
        executables = [n for n in depth2 if not n.endswith("/") and not Path(n).suffix]
        if not executables:
            raise SystemExit(f"no app executable under {root}")
        engine = max(executables, key=lambda n: archive.getinfo(n).file_size)
        managed = [
            n
            for n in names
            if n.startswith(root + "/Frameworks/") and ".framework/" in n
            and not n.endswith("/")
            and n.rsplit("/", 1)[-1] not in ("Info.plist",)
        ]

        engine_bytes = read_zip_member(archive, engine)
        managed_bytes = {n: read_zip_member(archive, n) for n in managed}

    results = []
    for needle, label in NATIVE_NEEDLES:
        found = engine_bytes.count(needle)
        results.append({"check": label, "binary": engine, "needle": needle.decode(), "count": found,
                        "pass": found > 0})
    for needle, label in MANAGED_NEEDLES:
        for name, data in managed_bytes.items():
            found = data.count(needle)
            results.append({"check": label, "binary": name, "needle": needle.decode(), "count": found,
                            "pass": found > 0})

    for item in results:
        print(f"{'PASS' if item['pass'] else 'FAIL'}  {item['check']:<48} {item['count']:>4}x  {item['binary']}")

    # The managed checks are only meaningful when a framework binary exists.
    passed = sum(1 for r in results if r["pass"])
    ok = passed == len(results) and passed > 0
    print(f"result: {'PASS' if ok else 'FAIL'} ({passed}/{len(results)})")
    if not ok:
        missing = [r["needle"] for r in results if not r["pass"]]
        print("missing: " + ", ".join(sorted(set(missing))), file=sys.stderr)

    if args.json:
        args.json.write_text(json.dumps({"ipa": str(args.ipa), "engine": engine,
                                         "managed": list(managed_bytes), "results": results,
                                         "ok": ok}, indent=2), encoding="utf-8")
    return 0 if ok else 1


if __name__ == "__main__":
    sys.exit(main())
