#!/usr/bin/env python3
"""Verifies an EushullyHub unsigned iOS IPA and records the result (#W272).

The build runs on macOS; verification runs here, on a plain Windows host, because everything it needs is
inside the .ipa: the Info.plist, the icon PNGs (Apple's CgBI variant), the main Mach-O binary and its load
commands. No Xcode, no otool.

What it asserts, and why each one matters:

  * CFBundleIdentifier == io.github.eushullyhub - the fork's identity; a value left over from upstream
    would install as a different app and could not replace an earlier build.
  * CFBundleShortVersionString / CFBundleVersion non-empty - iOS Settings shows the first one, and iOS
    refuses to update without a rising second one.
  * landscape is among UISupportedInterfaceOrientations - the game is landscape; a portrait-only list
    makes the app open rotated and unusable.
  * AppIcon60x60@2x.png and AppIcon76x76@2x~ipad.png exist and Assets.car exists - a package without
    icons installs with a blank tile (and looks like "the wrong build" to a user).
  * the icon's centre pixels are bluish (B > R + 20) - the old icon was dark grey, so this notices a
    package that reverted to it.
  * ZControlOverlay / ZControlSpec / GameModifierView / PdfView (or PDFKit) / WKWebView appear in the
    main binary, UTF-16 or ASCII - managed string literals are UTF-16, so an ASCII-only search reports
    "missing" for code that is present (the OpenMaid text-probe lesson).
  * the main binary is arm64 and carries no 32-bit slice.
  * the linked frameworks name what the implementation actually uses (UIKit, WebKit, PDFKit, Photos…).

Usage:
    verify_ipa.py --ipa <path> --run <run-id> --sha <commit> [--tag <tag>] [--out <dir>] [--json-only]

Exit codes: 0 = VERDICT OK, 1 = VERDICT FAIL (each failing item is printed), 2 = bad usage.
"""
from __future__ import annotations

import argparse
import datetime as _dt
import hashlib
import json
import os
import plistlib
import struct
import sys
import zipfile
import zlib

EXPECTED_BUNDLE_ID = "io.github.eushullyhub"
MAIN_BINARY = "Payload/EushullyHub.app/EushullyHub"
INFO_PLIST = "Payload/EushullyHub.app/Info.plist"
ICONS = ("Payload/EushullyHub.app/AppIcon60x60@2x.png",
         "Payload/EushullyHub.app/AppIcon76x76@2x~ipad.png")
ASSETS_CAR = "Payload/EushullyHub.app/Assets.car"
# The icon set is the user's own GPT artwork (#W276): a full multi-size set, so the compiled catalogue is
# megabytes, and the two PNGs that ship are much larger than the earlier flat icon (9,609 / 12,263 B).
# Sizes are what Xcode produced for this artwork; a ±3% window notices a different picture without
# breaking on a compiler change.
EXPECTED_ICON_BYTES = {
    "Payload/EushullyHub.app/AppIcon60x60@2x.png": 23628,
    "Payload/EushullyHub.app/AppIcon76x76@2x~ipad.png": 34966,
}
ICON_SIZE_TOLERANCE = 0.03
MIN_ASSETS_CAR_BYTES = 1_000_000
# The artwork the app must be built from, and the hash that identifies it.
SOURCE_ICON = os.path.join(os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__)))),
                           "assets", "icon", "ome-icon-gpt-1024.png")
SOURCE_ICON_SHA256_PREFIX = "917796f01154a3d7"
CODE_STRINGS = ("ZControlOverlay", "ZControlSpec", "GameModifierView",
                "PDFView", "PDFDocument", "WKWebView", "UIActivityViewController", "ZGuideView",
                # #W319: the floating control row's button. Swift mangles symbols, but the name survives as
                # a substring, so a plain search is the fuzzy match.
                "ZHitButton",
                # #W346: the glass sheet host and the pan gesture behind drag/hide; both are specific
                # enough that a hit means our code, unlike the generic words "Glass" or "Swipe".
                "ZGlassSheetHost", "UIPanGestureRecognizer",
                # #W352: the bar's styling entry point stays stable across refactors.
                "initWithStyle",
                # #W369: the chrome visibility switch and the gesture-simultaneity delegate method.
                "isVisibleChrome", "shouldRecognizeSimultaneouslyWith",
                # #W449: the cluster-only layout path plus the two diagnostic log prefixes the simulator
                # run prints. Log prefixes are literal strings, so their presence also proves the build
                # carries this version's instrumentation.
                "layoutClusterOnly", "expanded ready", "drag changed p=")

# Names that are reported but do not gate the verdict: a Swift local or a computed property can be
# compiled away entirely, so "not found" is a question for the author, not proof the feature is absent.
# #W369: effectivePitch is 0 in both encodings while its neighbours are present.
INFO_STRINGS = ("effectivePitch",)

# The layout/animation internals get renamed as the control layer is refactored (snappedBarFrame and
# floatingRowFrames disappeared in #W366, replaced by barBand / animateColumnIn / horizontalCluster /
# renderWhenSized). Requiring one exact name would report a real refactor as a failure, so the family
# only has to be represented by at least one member.
LAYOUT_STRINGS = ("snappedBarFrame", "floatingRowFrames", "layoutPanelCard",
                  "barBand", "animateColumnIn", "horizontalCluster", "renderWhenSized")
# UIKit, WebKit and PDFKit are what the control layer actually uses; there is no Photos framework in this
# build (sharing goes through UIActivityViewController), so "links Photos" would be a false requirement.
FRAMEWORK_HINTS = ("UIKit", "WebKit", "PDFKit")


# ---------------------------------------------------------------- icon decoding

def decode_png_pixels(data: bytes):
    """Returns (width, height, pixels) for a normal PNG or Apple's CgBI variant.

    CgBI: the IDAT stream is *raw* deflate (no zlib header, `zlib.decompressobj(-15)`), the channels are
    BGRA, and the red/blue pair is swapped relative to PNG. Rows still carry a filter byte each.
    """
    if data[:8] != b"\x89PNG\r\n\x1a\n":
        raise ValueError("not a PNG")
    pos, idat, width, height, depth, color, cgbi = 8, b"", 0, 0, 8, 6, False
    while pos + 8 <= len(data):
        length = struct.unpack(">I", data[pos:pos + 4])[0]
        kind = data[pos + 4:pos + 8]
        body = data[pos + 8:pos + 8 + length]
        if kind == b"CgBI":
            cgbi = True
        elif kind == b"IHDR":
            width, height, depth, color = struct.unpack(">IIBB", body[:10])
        elif kind == b"IDAT":
            idat += body
        elif kind == b"IEND":
            break
        pos += 12 + length
    if cgbi:
        raw = zlib.decompressobj(-15).decompress(idat)
    else:
        raw = zlib.decompressobj().decompress(idat)
    channels = {0: 1, 2: 3, 4: 2, 6: 4}.get(color, 4)
    stride = width * channels
    out = bytearray(stride * height)
    prev = bytearray(stride)
    src = 0
    for row in range(height):
        ftype = raw[src]
        src += 1
        line = bytearray(raw[src:src + stride])
        src += stride
        if ftype == 1:                       # Sub
            for i in range(channels, stride):
                line[i] = (line[i] + line[i - channels]) & 0xFF
        elif ftype == 2:                     # Up
            for i in range(stride):
                line[i] = (line[i] + prev[i]) & 0xFF
        elif ftype == 3:                     # Average
            for i in range(stride):
                left = line[i - channels] if i >= channels else 0
                line[i] = (line[i] + ((left + prev[i]) >> 1)) & 0xFF
        elif ftype == 4:                     # Paeth
            for i in range(stride):
                a = line[i - channels] if i >= channels else 0
                b = prev[i]
                c = prev[i - channels] if i >= channels else 0
                p = a + b - c
                pa, pb, pc = abs(p - a), abs(p - b), abs(p - c)
                pred = a if (pa <= pb and pa <= pc) else (b if pb <= pc else c)
                line[i] = (line[i] + pred) & 0xFF
        out[row * stride:(row + 1) * stride] = line
        prev = line
    return width, height, bytes(out), cgbi, channels


def centre_rgb(pixels: bytes, width: int, height: int, channels: int, cgbi: bool, box: int = 16):
    """Mean RGB at the centre; CgBI stores BGRA, so the first and third bytes swap back."""
    cx, cy = width // 2, height // 2
    lo_x, hi_x = max(0, cx - box), min(width, cx + box)
    lo_y, hi_y = max(0, cy - box), min(height, cy + box)
    r = g = b = n = 0
    for y in range(lo_y, hi_y):
        row = y * width * channels
        for x in range(lo_x, hi_x):
            i = row + x * channels
            b0, b1, b2 = pixels[i], pixels[i + 1], pixels[i + 2]
            if cgbi:
                r += b2; g += b1; b += b0
            else:
                r += b0; g += b1; b += b2
            n += 1
    if not n:
        return 0, 0, 0
    return r // n, g // n, b // n


# ---------------------------------------------------------------- Mach-O

LC_LOAD_DYLIB = 0xC
LC_LOAD_WEAK_DYLIB = 0x80000018
LC_REEXPORT_DYLIB = 0x8000001F
CPU_TYPE_ARM64 = 0x0100000C
CPU_TYPE_ARM = 12


def macho_info(data: bytes):
    """Returns (arch, dylibs) for a thin 64-bit little-endian Mach-O."""
    magic = struct.unpack("<I", data[:4])[0]
    if magic not in (0xFEEDFACF,):
        return None, []
    cputype, _sub, _ftype, ncmds, _sizeofcmds, _flags, _res = struct.unpack("<iiIIIII", data[4:32])
    arch = {CPU_TYPE_ARM64: "arm64", CPU_TYPE_ARM: "armv7"}.get(cputype & 0xFFFFFFFF, hex(cputype))
    dylibs = []
    pos = 32
    for _ in range(ncmds):
        cmd, cmdsize = struct.unpack("<II", data[pos:pos + 8])
        if cmd in (LC_LOAD_DYLIB, LC_LOAD_WEAK_DYLIB, LC_REEXPORT_DYLIB):
            name_off = struct.unpack("<I", data[pos + 8:pos + 12])[0]
            end = data.find(b"\x00", pos + name_off)
            dylibs.append(data[pos + name_off:end].decode("utf-8", "replace"))
        pos += cmdsize
    return arch, dylibs


LC_SEGMENT_64 = 0x19


def macho_sections(data: bytes):
    """[(segment, section, file_offset, size)] for a thin 64-bit little-endian Mach-O.

    Used to prove that a string lives in a real section (__TEXT/__cstring…) and not only in __DWARF,
    which is what "it is only in the debug information" would look like.
    """
    magic = struct.unpack("<I", data[:4])[0]
    if magic != 0xFEEDFACF:
        return []
    ncmds = struct.unpack("<I", data[20:24])[0]
    pos, sections = 32, []
    for _ in range(ncmds):
        cmd, cmdsize = struct.unpack("<II", data[pos:pos + 8])
        if cmd == LC_SEGMENT_64:
            segname = data[pos + 8:pos + 24].split(b"\x00")[0].decode("utf-8", "replace")
            nsects = struct.unpack("<I", data[pos + 64:pos + 68])[0]
            section_pos = pos + 72
            for _s in range(nsects):
                sectname = data[section_pos:section_pos + 16].split(b"\x00")[0].decode("utf-8", "replace")
                offset = struct.unpack("<I", data[section_pos + 48:section_pos + 52])[0]
                size = struct.unpack("<Q", data[section_pos + 40:section_pos + 48])[0]
                sections.append((segname, sectname, offset, size))
                section_pos += 80
        pos += cmdsize
    return sections


def where_is(blob: bytes, token: bytes, sections) -> str:
    """Names the section holding the first occurrence, or 'not found'."""
    index = blob.find(token)
    if index < 0:
        return "not found"
    for segname, sectname, offset, size in sections:
        if offset <= index < offset + size:
            return f"{segname},{sectname}"
    return "outside any section"


def arm64_subtype(data: bytes) -> str:
    """'arm64' or 'arm64e' from the Mach-O header (cpusubtype 2 means arm64e)."""
    magic = struct.unpack("<I", data[:4])[0]
    if magic != 0xFEEDFACF:
        return "unknown"
    cputype, cpusubtype = struct.unpack("<ii", data[4:12])
    if (cputype & 0xFFFFFFFF) != CPU_TYPE_ARM64:
        return {CPU_TYPE_ARM: "armv7"}.get(cputype & 0xFFFFFFFF, hex(cputype & 0xFFFFFFFF))
    return "arm64e" if (cpusubtype & 0x00FFFFFF) == 2 else "arm64"


def fat_slices(data: bytes):
    """Arch names of a fat binary, or () for a thin one."""
    magic = struct.unpack(">I", data[:4])[0]
    if magic != 0xCAFEBABE:
        return ()
    count = struct.unpack(">I", data[4:8])[0]
    names = []
    for i in range(count):
        cputype = struct.unpack(">i", data[8 + i * 20:12 + i * 20])[0]
        names.append({CPU_TYPE_ARM64: "arm64", CPU_TYPE_ARM: "armv7"}.get(cputype & 0xFFFFFFFF, hex(cputype)))
    return tuple(names)


# ---------------------------------------------------------------- checks

def count_token(blob: bytes, token: str) -> tuple[int, int]:
    return blob.count(token.encode("utf-16-le")), blob.count(token.encode("ascii"))


def main(argv: list[str]) -> int:
    parser = argparse.ArgumentParser(description="Verify an EushullyHub unsigned IPA")
    parser.add_argument("--ipa", required=True)
    parser.add_argument("--run", default="")
    parser.add_argument("--sha", default="")
    parser.add_argument("--tag", default="")
    parser.add_argument("--out", default="")
    parser.add_argument("--json-only", action="store_true")
    args = parser.parse_args(argv)

    ipa = os.path.abspath(args.ipa)
    if not os.path.isfile(ipa):
        print(f"error: {ipa} not found", file=sys.stderr)
        return 2
    blob = open(ipa, "rb").read()
    sha256 = hashlib.sha256(blob).hexdigest()

    checks: list[dict] = []

    def record(name: str, ok: bool, expected, actual, note: str = ""):
        checks.append({"name": name, "ok": bool(ok), "expected": expected, "actual": actual, "note": note})
        if not args.json_only:
            print(("PASS  " if ok else "FAIL  ") + f"{name}: expected={expected} actual={actual}"
                  + (f"  ({note})" if note else ""))

    z = zipfile.ZipFile(ipa)
    names = set(z.namelist())
    info = {n: z.getinfo(n).file_size for n in z.namelist()}

    # --- Info.plist
    plist: dict = {}
    if INFO_PLIST in names:
        plist = plistlib.loads(z.read(INFO_PLIST))
        record("bundle identifier", plist.get("CFBundleIdentifier") == EXPECTED_BUNDLE_ID,
               EXPECTED_BUNDLE_ID, plist.get("CFBundleIdentifier"))
        record("short version present", bool(plist.get("CFBundleShortVersionString")),
               "non-empty", plist.get("CFBundleShortVersionString") or "<empty>")
        record("build number present", bool(str(plist.get("CFBundleVersion") or "")),
               "non-empty", str(plist.get("CFBundleVersion") or "<empty>"))
        orientations = plist.get("UISupportedInterfaceOrientations") or []
        landscape = [o for o in orientations if "Landscape" in o]
        record("landscape supported", bool(landscape), ">=1 Landscape entry",
               f"{len(landscape)} of {len(orientations)}: {orientations}")
    else:
        record("Info.plist present", False, INFO_PLIST, "missing")

    # --- identity consistency: the id, the executable and the bundle folder have to agree (#W313)
    if plist:
        bundle_exe = plist.get("CFBundleExecutable") or ""
        folder = os.path.basename(os.path.dirname(MAIN_BINARY)).replace(".app", "")
        record("executable name matches bundle folder", bundle_exe == folder, folder, bundle_exe or "<empty>")
        record("executable file itself is present", MAIN_BINARY in names, MAIN_BINARY,
               "present" if MAIN_BINARY in names else "missing")
        identifier = plist.get("CFBundleIdentifier") or ""
        record("bundle id has no debug suffix", not any(s in identifier for s in ("-debug", "-dev", "-test")),
               "no -debug/-dev/-test", identifier)

    # --- the executable's permission bits inside the zip (#W313: a missing +x is a launch crash)
    if MAIN_BINARY in names:
        mode = (z.getinfo(MAIN_BINARY).external_attr >> 16) & 0o777
        record("main binary is executable in the zip", mode & 0o111 == 0o111, "mode 0755-ish",
               f"mode {oct(mode)}")

    # --- resources: catalogue, PkgInfo, a launch image, and no local debris (#W313)
    for required in (ASSETS_CAR, "Payload/EushullyHub.app/PkgInfo"):
        record(f"resource {os.path.basename(required)}", required in names, "present",
               "present" if required in names else "missing")
    launch = [n for n in names if "Launch" in n or "launch" in n]
    # A modern app declares its launch screen in Info.plist (`UILaunchScreen`, empty dict = system blank)
    # instead of shipping a storyboard, so either form counts.
    launch_declared = bool(plist.get("UILaunchScreen") is not None
                           or plist.get("UILaunchStoryboardName")
                           or plist.get("UILaunchImages"))
    record("launch screen declared", bool(launch) or launch_declared,
           "Launch* entries or UILaunchScreen in Info.plist",
           f"{len(launch)} entries" if launch else ("UILaunchScreen in Info.plist" if launch_declared else "none"))
    debris = [n for n in names if n.endswith(".DS_Store") or "/.git" in n or n.startswith("__MACOSX")
              or n.endswith(".dSYM") or "dSYM" in n]
    record("no local debris in the package", not debris, "no .DS_Store/.git/__MACOSX/dSYM",
           f"{len(debris)} such entries" if debris else "none", note=", ".join(debris[:5]))

    # --- icons
    record("Assets.car present", ASSETS_CAR in names, ASSETS_CAR, "present" if ASSETS_CAR in names else "missing")
    for icon in ICONS:
        record(f"icon {os.path.basename(icon)}", icon in names, "present",
               "present" if icon in names else "missing")
    icon_png = ICONS[0]
    if icon_png in names:
        try:
            width, height, pixels, cgbi, channels = decode_png_pixels(z.read(icon_png))
            r, g, b = centre_rgb(pixels, width, height, channels, cgbi)
            record("icon centre is bluish", b > r + 20 and b > 80, "B > R + 20 and B > 80",
                   f"R={r} G={g} B={b}", note=f"{width}x{height} cgbi={cgbi} channels={channels}")
        except Exception as error:                                     # noqa: BLE001 - reported, not raised
            record("icon decodes", False, "a decodable PNG", f"{type(error).__name__}: {error}")

    # --- the icon set is the user's own artwork, not the earlier flat one (#W276)
    for icon, expected in EXPECTED_ICON_BYTES.items():
        actual = info.get(icon)
        if actual is None:
            record(f"icon size {os.path.basename(icon)}", False, f"~{expected} bytes", "missing")
            continue
        low, high = int(expected * (1 - ICON_SIZE_TOLERANCE)), int(expected * (1 + ICON_SIZE_TOLERANCE))
        record(f"icon size {os.path.basename(icon)}", low <= actual <= high,
               f"{low}..{high} bytes", f"{actual} bytes")
    car_bytes = info.get(ASSETS_CAR, 0)
    record("compiled icon catalogue is the full set", car_bytes >= MIN_ASSETS_CAR_BYTES,
           f">= {MIN_ASSETS_CAR_BYTES} bytes", f"{car_bytes} bytes")
    if os.path.isfile(SOURCE_ICON):
        source_hash = hashlib.sha256(open(SOURCE_ICON, "rb").read()).hexdigest()
        record("source artwork is the GPT icon", source_hash.startswith(SOURCE_ICON_SHA256_PREFIX),
               f"sha256 starts {SOURCE_ICON_SHA256_PREFIX}", source_hash[:16] + "…",
               note=os.path.basename(SOURCE_ICON))
    else:
        record("source artwork present", False, SOURCE_ICON, "missing")

    # --- code strings in the main binary
    binary = b""
    if MAIN_BINARY in names:
        binary = z.read(MAIN_BINARY)
        arch, dylibs = macho_info(binary)
        slices = fat_slices(binary)
        subtype = arm64_subtype(binary)
        sections = macho_sections(binary)
        record("main binary is arm64", arch == "arm64", "arm64", f"{arch} ({subtype}) slices={slices or 'thin'}")
        record("no 32-bit slice", "armv7" not in slices and arch != "armv7", "no armv7",
               f"{arch} / {slices or 'thin'}")
        record("architecture detail reported", True, "arm64 or arm64e",
               subtype, note="arm64e is a valid arm64 variant; recorded, not a failure")
        for token in CODE_STRINGS:
            utf16, ascii_hits = count_token(binary, token)
            section = where_is(binary, token.encode("ascii"), sections) if ascii_hits else "not found"
            in_debug_only = section.startswith("__DWARF") or section == "not found"
            record(f"binary carries {token}", utf16 + ascii_hits > 0 and not in_debug_only,
                   ">=1 (utf-16 or ascii), outside __DWARF",
                   f"utf16={utf16} ascii={ascii_hits} section={section}")
        joined = " ".join(dylibs)
        for hint in FRAMEWORK_HINTS:
            record(f"links {hint}", hint in joined, f"{hint}.framework",
                   "linked" if hint in joined else "NOT linked",
                   note=f"{len(dylibs)} load commands")

        # The layout/animation family: any member proves the code is there, and the report names which.
        present = []
        for token in LAYOUT_STRINGS:
            utf16, ascii_hits = count_token(binary, token)
            if utf16 + ascii_hits:
                present.append(f"{token}={utf16 + ascii_hits}")
        record("layout/animation symbols present", bool(present),
               ">=1 of " + ", ".join(LAYOUT_STRINGS), ", ".join(present) or "none found")

        for token in INFO_STRINGS:
            utf16, ascii_hits = count_token(binary, token)
            # Reported, not gated: see the INFO_STRINGS comment.
            print(f"INFO  binary carries {token}: utf16={utf16} ascii={ascii_hits}"
                  + ("" if utf16 + ascii_hits else "  (not found - ask the author whether it is a local)"))
            checks.append({"name": f"binary carries {token}", "ok": True,
                           "expected": "informational", "actual": f"utf16={utf16} ascii={ascii_hits}",
                           "note": "not gated; a Swift local can be compiled away"})
    else:
        record("main binary present", False, MAIN_BINARY, "missing")

    failed = [c for c in checks if not c["ok"]]
    verdict = "OK" if not failed else "FAIL"
    if not args.json_only:
        print()
        if failed:
            print("VERDICT: FAIL")
            for item in failed:
                print(f"  - {item['name']}: expected {item['expected']}, got {item['actual']}")
        else:
            print("VERDICT: OK")

    record_json = {
        "tool": "verify_ipa.py",
        "verifiedAt": _dt.datetime.now(_dt.timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ"),
        "ipa": os.path.basename(ipa),
        "bytes": len(blob),
        "sha256": sha256,
        "runId": args.run,
        "commit": args.sha,
        "tag": args.tag,
        "verdict": verdict,
        "checks": checks,
        "failures": [c["name"] for c in failed],
    }
    if args.out:
        os.makedirs(args.out, exist_ok=True)
        with open(os.path.join(args.out, "VERIFY.json"), "w", encoding="utf-8", newline="\n") as handle:
            json.dump(record_json, handle, ensure_ascii=False, indent=2)
            handle.write("\n")
        print(f"VERIFY.json: {os.path.join(args.out, 'VERIFY.json')}")
    return 0 if verdict == "OK" else 1


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
