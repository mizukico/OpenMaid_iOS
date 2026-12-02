#!/usr/bin/env python3
"""Prove an exported iOS IPA contains the audio decoders and the *expected* audio session policy.

    python3 tools/ios/check-ipa-audio.py OpenMaidSpike-release.ipa [--json out.json]
        [--expect-background-audio {no,yes,auto}] [--project-godot path/to/project.godot]

A module can be missing from an export template while every screen still looks right, and an app
can ship with the dummy audio driver while the game "runs fine", so nothing short of the shipped
binary decides this. Checks are byte searches for strings that only exist when the code was
compiled in, plus Info.plist and project-setting facts:

  * ``vorbis_synthesis_idheader`` — called from modules/vorbis/audio_stream_ogg_vorbis.cpp, so the
    string exists only if libvorbis and the module objects are linked into the app;
  * ``AudioStreamOggVorbis`` / ``OggPacketSequence`` / ``AudioStreamWAV`` — ClassDB class names;
  * the same class names in the managed framework binary — the exported C# bindings;
  * ``AudioDriverCoreAudio`` / ``CoreAudio: output sampling rate`` — the real iOS driver, not Dummy;
  * ``Audio interruption began`` / ``ended`` — the AVAudioSession interruption observer;
  * ``AVAudioSessionCategoryPlayback`` / ``Ambient`` — both session-category code paths are
    compiled (which one *runs* comes from the project setting, not from the binary);
  * **session policy is the reverse assertion**: Info.plist and the export project must NOT ask
    for Playback or ``session_category=3``. The product decision is the Godot default Ambient,
    which follows the hardware silent switch; the game must stay silenceable that way.
  * Info.plist ``UIBackgroundModes`` — background audio is opt-in and must match the intent
    (default: absent, because the game pauses when backgrounded).

Statuses are PASS / FAIL / N/A. N/A is used only where the IPA cannot carry the fact (the session
category value lives in the exported project settings, so pass ``--project-godot`` to check it).
Exit code 0 means no FAIL.
"""

from __future__ import annotations

import argparse
import json
import plistlib
import re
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
    (b"AVAudioSessionCategoryPlayback", "session category Playback code path"),
    (b"AVAudioSessionCategoryAmbient", "session category Ambient code path"),
]
MANAGED_NEEDLES = [
    (b"AudioStreamOggVorbis", "managed binding for Ogg/Vorbis"),
    (b"AudioStreamWAV", "managed binding for WAV"),
]
INTERRUPTION_NEEDLES = [b"Audio interruption began", b"Audio interruption ended"]
SESSION_KEY = "general/ios/session_category"


def read_zip_member(archive: zipfile.ZipFile, name: str) -> bytes:
    with archive.open(name) as handle:
        return handle.read()


def app_root(names: list[str]) -> str:
    roots = {n.split("/")[1] for n in names if n.startswith("Payload/") and "/" in n[len("Payload/") :]}
    candidates = [r for r in roots if r.endswith(".app")]
    if not candidates:
        raise SystemExit("no Payload/*.app in the IPA")
    return f"Payload/{candidates[0]}"


def project_session_category(text: str) -> int | None:
    """The value of audio/general/ios/session_category in a project.godot text, if set."""
    in_audio = False
    for raw in text.splitlines():
        line = raw.strip()
        if line.startswith("["):
            in_audio = line.lower() == "[audio]"
            continue
        if not in_audio or line.startswith(";") or "=" not in line:
            continue
        key, _, value = line.partition("=")
        if key.strip() == SESSION_KEY:
            try:
                return int(value.strip())
            except ValueError:
                return -1
    return None


def session_policy(plist, project_text: str | None):
    """Return (status, detail): FAIL if anything asks for Playback; N/A if the project file is absent."""
    problems = []
    plist_blob = json.dumps(plist, default=str)
    if "Playback" in plist_blob:
        problems.append("Info.plist mentions Playback")
    if SESSION_KEY in plist_blob:
        problems.append("Info.plist carries session_category")
    if project_text is not None:
        value = project_session_category(project_text)
        if value == 3:
            problems.append(f"{SESSION_KEY}=3 (Playback) in project.godot")
        if re.search(r"Playback", project_text):
            problems.append("project.godot mentions Playback")
        if problems:
            return "FAIL", "; ".join(problems)
        return "PASS", f"{SESSION_KEY} unset (Ambient default); no Playback anywhere"
    if problems:
        return "FAIL", "; ".join(problems)
    return "N/A", "no --project-godot given; the category value lives in exported project settings"


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("ipa", type=Path)
    parser.add_argument("--json", type=Path)
    parser.add_argument("--project-godot", type=Path,
                        help="the project.godot the IPA was exported from; lets the session policy "
                             "assertion decide instead of reporting N/A")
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

    project_text = args.project_godot.read_text(encoding="utf-8", errors="replace") \
        if args.project_godot else None

    results = []

    def add(check: str, binary: str, needle: str, count: int, status: str, detail: str = "") -> None:
        results.append({"check": check, "binary": binary, "needle": needle, "count": count,
                        "status": status, "detail": detail})

    for needle, label in NATIVE_NEEDLES:
        count = engine_bytes.count(needle)
        add(label, engine, needle.decode(), count, "PASS" if count else "FAIL")

    interruption = all(engine_bytes.count(n) > 0 for n in INTERRUPTION_NEEDLES)
    counts = ", ".join(f"{n.decode()}={engine_bytes.count(n)}" for n in INTERRUPTION_NEEDLES)
    add("AVAudioSession interruption observer", engine,
        "|".join(n.decode() for n in INTERRUPTION_NEEDLES),
        sum(engine_bytes.count(n) for n in INTERRUPTION_NEEDLES),
        "PASS" if interruption else "FAIL", counts)

    for needle, label in MANAGED_NEEDLES:
        for name, data in managed_bytes.items():
            count = data.count(needle)
            add(label, name, needle.decode(), count, "PASS" if count else "FAIL")

    status, detail = session_policy(plist, project_text)
    add("session policy: Ambient only (no Playback / session_category=3)",
        f"{root}/Info.plist" + ("+project.godot" if project_text else ""),
        "Playback|session_category=3", 0, status, detail)

    background = plist.get("UIBackgroundModes") or []
    background_audio = "audio" in background
    if args.expect_background_audio == "auto":
        add("Info.plist UIBackgroundModes (reported, not asserted)", f"{root}/Info.plist",
            "UIBackgroundModes", len(background), "PASS", f"{background}")
    else:
        want = args.expect_background_audio == "yes"
        add(f"Info.plist UIBackgroundModes audio expected {'yes' if want else 'no'}",
            f"{root}/Info.plist", "audio", len(background),
            "PASS" if background_audio == want else "FAIL", f"{background}")

    for item in results:
        extra = f"  [{item['detail']}]" if item["detail"] else ""
        print(f"{item['status']:<4}  {item['check']:<56} {item['count']:>4}x  "
              f"{item['binary']}{extra}")

    passed = sum(1 for r in results if r["status"] == "PASS")
    failed = sum(1 for r in results if r["status"] == "FAIL")
    na = len(results) - passed - failed
    ok = failed == 0 and passed > 0
    print(f"result: {'PASS' if ok else 'FAIL'} ({passed} PASS, {na} N/A, {failed} FAIL of {len(results)})")
    if not ok:
        missing = [r["needle"] for r in results if r["status"] == "FAIL"]
        print("failed or missing: " + ", ".join(sorted(set(missing))), file=sys.stderr)

    if args.json:
        args.json.write_text(json.dumps({
            "ipa": str(args.ipa), "engine": engine, "managed": list(managed_bytes),
            "uibackgroundmodes": background, "project_godot": str(args.project_godot or ""),
            "results": results, "ok": ok,
        }, indent=2), encoding="utf-8")
    return 0 if ok else 1


if __name__ == "__main__":
    sys.exit(main())
