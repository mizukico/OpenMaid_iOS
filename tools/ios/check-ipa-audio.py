#!/usr/bin/env python3
"""Prove an exported iOS IPA really contains the audio decoders and the CoreAudio session path.

    python3 tools/ios/check-ipa-audio.py OpenMaidSpike-release.ipa [--json out.json]
        [--expect-background-audio {no,yes,auto}]

A module can be missing from an export template while every screen still looks right, and an app
can ship with the dummy audio driver while the game "runs fine", so nothing short of the shipped
binary decides this. Checks are byte searches for strings that only exist when the code was
compiled in, plus Info.plist facts:

  * ``vorbis_synthesis_idheader`` — called from modules/vorbis/audio_stream_ogg_vorbis.cpp, so the
    string exists only if libvorbis and the module objects are linked into the app;
  * ``AudioStreamOggVorbis`` / ``OggPacketSequence`` / ``AudioStreamWAV`` — ClassDB class names;
  * the same class names in the managed framework binary — the exported C# bindings;
  * ``AudioDriverCoreAudio`` / ``CoreAudio: output sampling rate`` — the real iOS driver, not Dummy;
  * ``Audio interruption began`` / ``ended`` — the AVAudioSession interruption observer;
  * ``AVAudioSessionCategoryPlayback`` / ``Ambient`` and ``audio/general/ios/session_category`` —
    the session-category code path and its project setting;
  * Info.plist ``UIBackgroundModes`` — background audio is opt-in and must match the intent.

Exit code 0 means every check passed. No network, no game data: only the IPA you already built.
"""

from __future__ import annotations

import argparse
import json
import plistlib
import sys
import zipfile
from pathlib import Path

NATIVE_NEEDLES = [
    (b"vorbis_synthesis_idheader", "vorbis module C++ (libvorbis + module objects)"),
    (b"AudioStreamOggVorbis", "Ogg/Vorbis class registered in ClassDB"),
    (b"OggPacketSequence", "Ogg demuxer class registered in ClassDB"),
    (b"AudioStreamWAV", "WAV class (core) registered in ClassDB"),
    (b"AudioDriverCoreAudio", "CoreAudio output driver linked (not Dummy)"),
    (b"CoreAudio: output sampling rate", "CoreAudio driver start-up path compiled in"),
    (b"audio/general/ios/session_category", "iOS session-category project setting registered"),
    (b"AVAudioSessionCategoryPlayback", "session category Playback code path"),
    (b"AVAudioSessionCategoryAmbient", "session category Ambient code path"),
]
MANAGED_NEEDLES = [
    (b"AudioStreamOggVorbis", "managed binding for Ogg/Vorbis"),
    (b"AudioStreamWAV", "managed binding for WAV"),
]
INTERRUPTION_NEEDLES = [b"Audio interruption began", b"Audio interruption ended"]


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
    parser.add_argument(
        "--expect-background-audio",
        choices=("no", "yes", "auto"),
        default="no",
        help="whether Info.plist UIBackgroundModes should carry 'audio' (default: no, the game "
             "pauses when backgrounded). 'auto' only reports.",
    )
    args = parser.parse_args()

    with zipfile.ZipFile(args.ipa) as archive:
        names = archive.namelist()
        root = app_root(names)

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
        plist = plistlib.loads(read_zip_member(archive, f"{root}/Info.plist"))

    results = []

    def add(check: str, binary: str, needle: str, count: int, passed: bool, detail: str = "") -> None:
        results.append({"check": check, "binary": binary, "needle": needle, "count": count,
                        "pass": passed, "detail": detail})

    for needle, label in NATIVE_NEEDLES:
        count = engine_bytes.count(needle)
        add(label, engine, needle.decode(), count, count > 0)

    interruption = all(engine_bytes.count(n) > 0 for n in INTERRUPTION_NEEDLES)
    counts = ", ".join(f"{n.decode()}={engine_bytes.count(n)}" for n in INTERRUPTION_NEEDLES)
    add("AVAudioSession interruption observer", engine, "|".join(n.decode() for n in INTERRUPTION_NEEDLES),
        sum(engine_bytes.count(n) for n in INTERRUPTION_NEEDLES), interruption, counts)

    for needle, label in MANAGED_NEEDLES:
        for name, data in managed_bytes.items():
            count = data.count(needle)
            add(label, name, needle.decode(), count, count > 0)

    background = plist.get("UIBackgroundModes") or []
    background_audio = "audio" in background
    if args.expect_background_audio == "auto":
        add("Info.plist UIBackgroundModes (reported, not asserted)", f"{root}/Info.plist",
            "UIBackgroundModes", len(background), True, f"{background}")
    else:
        want = args.expect_background_audio == "yes"
        add(f"Info.plist UIBackgroundModes audio expected {'yes' if want else 'no'}",
            f"{root}/Info.plist", "audio", len(background), background_audio == want, f"{background}")

    for item in results:
        extra = f"  [{item['detail']}]" if item["detail"] else ""
        print(f"{'PASS' if item['pass'] else 'FAIL'}  {item['check']:<56} {item['count']:>4}x  "
              f"{item['binary']}{extra}")

    passed = sum(1 for r in results if r["pass"])
    ok = passed == len(results) and passed > 0
    print(f"result: {'PASS' if ok else 'FAIL'} ({passed}/{len(results)})")
    if not ok:
        missing = [r["needle"] for r in results if not r["pass"]]
        print("missing: " + ", ".join(sorted(set(missing))), file=sys.stderr)

    if args.json:
        args.json.write_text(json.dumps({
            "ipa": str(args.ipa), "engine": engine, "managed": list(managed_bytes),
            "uibackgroundmodes": background, "results": results, "ok": ok,
        }, indent=2), encoding="utf-8")
    return 0 if ok else 1


if __name__ == "__main__":
    sys.exit(main())
