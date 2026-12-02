#!/usr/bin/env python3
"""Local audio-policy check for an OpenMaid iOS .ipa (no runner, no macOS tools).

The policy (user decision, 2026-12-02): the audio session stays at Godot's default **Ambient** and
follows the phone's silent switch; audio stops on lock screen and in the background; no
`UIBackgroundModes`; nobody writes `session_category = 3` / Playback.

What can and cannot be proven from an .ipa, so this checker stays honest:
  * Info.plist keys are authoritative - absence of `UIBackgroundModes` and of an `audio` capability is
    a real PASS.
  * The category *strings* (`AVAudioSessionCategoryPlayback`, ...) are compiled into Godot's engine
    binary whether or not anyone selects them (measured: 2 occurrences of each in the app executable
    of engine-v0.2.1), so finding them there proves nothing and this script does not fail on them.
  * What does prove a selection is the exported project's setting: with the default Ambient the pck
    (project.binary) carries no `session_category` key at all. That is the reverse assertion used here.
  * It scans every plist in the bundle, not only the app's, so a framework cannot smuggle a background
    mode in.

Usage: python tools/ios/check-ipa-audio.py <ipa>
Exit code 0 only when no check FAILed.
"""
from __future__ import annotations

import plistlib
import sys
import zipfile

BACKGROUND_FORBIDDEN = ("audio", "voip", "fetch", "processing", "remote-notification", "location")

results: list[tuple[int, str, str]] = []


def check(index: int, name: str, ok: bool, detail: str, warn: bool = False) -> None:
    results.append((index, name, "WARN" if (warn and not ok) else ("PASS" if ok else "FAIL"), detail))


def main(argv: list[str]) -> int:
    if len(argv) != 1:
        print("usage: check-ipa-audio.py <ipa>")
        return 2
    ipa = argv[0]
    try:
        zf = zipfile.ZipFile(ipa)
    except Exception as exc:  # noqa: BLE001
        print(f"FAIL 01 ipa-readable: {exc}")
        return 1
    check(1, "ipa is a readable zip", True, ipa)
    check(2, "zip has no corrupt member", zf.testzip() is None, "testzip")

    names = zf.namelist()
    apps = sorted({n.split("/")[1] for n in names if n.startswith("Payload/") and n.count("/") >= 2})
    if len(apps) != 1:
        check(3, "Payload/<app>.app is unique", False, ", ".join(apps) or "none")
        print_report()
        return 1
    app = apps[0]
    root = f"Payload/{app}/"

    plist_name = root + "Info.plist"
    has_plist = plist_name in names
    check(3, "Payload/<app>.app is unique", True, app)
    check(4, "Info.plist present", has_plist, plist_name)
    info: dict = {}
    if has_plist:
        try:
            info = plistlib.loads(zf.read(plist_name))
            check(5, "Info.plist parses", True, f"{len(info)} keys")
        except Exception as exc:  # noqa: BLE001
            check(5, "Info.plist parses", False, str(exc))
    check(6, "CFBundleIdentifier present", bool(info.get("CFBundleIdentifier")),
          str(info.get("CFBundleIdentifier", "")))

    modes = info.get("UIBackgroundModes")
    check(7, "no UIBackgroundModes at all", modes is None, repr(modes))
    mode_list = [str(m).lower() for m in (modes or [])]
    check(8, "UIBackgroundModes carries no audio", "audio" not in mode_list, repr(modes))
    forbidden = [m for m in mode_list if m in BACKGROUND_FORBIDDEN]
    check(9, "UIBackgroundModes carries no background capability", not forbidden,
          ", ".join(forbidden) or "none")

    capabilities = [str(c).lower() for c in (info.get("UIRequiredDeviceCapabilities") or [])]
    check(10, "UIRequiredDeviceCapabilities carries no audio", "audio" not in capabilities,
          ", ".join(capabilities) or "none")

    # Ambient default: the exported project must not carry a session_category override. With a default
    # build the key is absent from project.binary, which ships inside the pck.
    pc = [n for n in names if n.startswith(root) and n.endswith(".pck")]
    overrides = []
    for pck in pc:
        data = zf.read(pck)
        if b"session_category" in data:
            overrides.append(pck)
    check(11, "project settings carry no session_category override (Ambient default)",
          not overrides, ", ".join(overrides) or ", ".join(pc) or "no pck")

    framework_plists = [n for n in names if n.startswith(root) and n.endswith("Info.plist") and n != plist_name]
    framework_modes = []
    for name in framework_plists:
        try:
            fw = plistlib.loads(zf.read(name))
        except Exception:  # noqa: BLE001 - a framework plist that does not parse is not an audio issue
            continue
        if fw.get("UIBackgroundModes") is not None:
            framework_modes.append(name)
    check(12, "embedded frameworks carry no UIBackgroundModes", not framework_modes,
          ", ".join(framework_modes) or f"{len(framework_plists)} framework plist(s) clean")

    # Reverse assertion on the plists (not on the binary): no plist anywhere selects Playback.
    playback = []
    for name in [plist_name] + framework_plists:
        try:
            raw = zf.read(name)
        except KeyError:
            continue
        if b"Playback" in raw:
            playback.append(name)
    check(13, "no bundle plist mentions Playback", not playback, ", ".join(playback) or "none")

    zf.close()
    return print_report()


def print_report() -> int:
    passes = sum(1 for r in results if r[2] == "PASS")
    warns = sum(1 for r in results if r[2] == "WARN")
    fails = sum(1 for r in results if r[2] == "FAIL")
    for index, name, verdict, detail in results:
        print(f"{verdict:4} {index:02d} {name}: {detail}")
    print(f"check-ipa-audio: {passes} PASS / {warns} WARN / {fails} FAIL of {len(results)} checks")
    return 0 if fails == 0 else 1


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
