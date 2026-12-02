#!/usr/bin/env python3
"""Verifies that an exported engine shell is the shape the iOS port needs.

Reads a build product directly -- an unsigned .ipa or a Mach-O dylib -- and checks the facts that used to
need `file`, `nm` and `otool` on a macOS runner, so the check runs on any host with Python 3:

  * the binary is a 64-bit arm64 MH_DYLIB (from the Mach-O header, not from a file-name guess);
  * it exports the nine `ome_movie`/`ome_sound` entry points the managed binding declares (ABI 4) and
    `godotsharp_game_main_init`, which is how Godot enters a NativeAOT image;
  * it links nothing beyond the system (no libdl, no third-party dylib);
  * for an .ipa: DTSDKName is iphoneos27.1, MinimumOSVersion is 27.0, it is unsigned (no _CodeSignature,
    no provisioning profile), and the embedded frameworks and dylibs are listed.

Output is one line per check -- "PASS|FAIL  <check>  <observed>" -- and the exit code is 0 when every
check passed, 1 otherwise (2 for a usage error). The summary goes to stderr, so stdout stays parseable.

Usage:
    python3 tools/ios/verify-engine-shell.py <file.ipa | file.dylib>
    python3 tools/ios/verify-engine-shell.py app.ipa --engine-name OME --verbose

Why it exists: `ENGINE-INTEGRATION.md` §4.1 asks for `file`/`nm`/`otool` evidence after a macOS publish.
Those tools are not on the development host, and a check that only runs inside one workflow is skipped
exactly when a build is being debugged. Mach-O is a documented byte format; this reads it.
"""

from __future__ import annotations

import argparse
import plistlib
import struct
import sys
import zipfile
from pathlib import Path

# --- Mach-O constants (mach-o/loader.h, mach-o/nlist.h, mach-o/fat.h) ---------------------------------

MH_MAGIC_64 = 0xFEEDFACF
MH_CIGAM_64 = 0xCFFAEDFE
FAT_MAGIC = 0xCAFEBABE
FAT_MAGIC_64 = 0xCAFEBABF
MH_DYLIB = 0x6
CPU_TYPE_ARM64 = 0x0100000C

LC_SYMTAB = 0x2
LC_LOAD_DYLIB = 0xC
LC_ID_DYLIB = 0xD
LC_LOAD_WEAK_DYLIB = 0x80000018
LC_REEXPORT_DYLIB = 0x8000001F
LC_LOAD_UPWARD_DYLIB = 0x80000023
LC_DYLD_INFO = 0x22
LC_DYLD_INFO_ONLY = 0x80000022
LC_DYLD_EXPORTS_TRIE = 0x80000033

DEPENDENCY_COMMANDS = (LC_LOAD_DYLIB, LC_LOAD_WEAK_DYLIB, LC_REEXPORT_DYLIB, LC_LOAD_UPWARD_DYLIB)

#: Every dependency the engine image may have. iOS keeps all of its own libraries under /usr/lib,
#: /usr/lib/swift and /System/Library/Frameworks; a third-party library cannot be installed there, so a
#: dependency outside these prefixes is one we produced (or one a package added), and it fails. That is
#: also why a path under Frameworks/, @rpath or @executable_path can never pass: those are our own files.
SYSTEM_DEPENDENCY_PREFIXES = (
    "/usr/lib/",
    "/System/Library/",
)

#: The FFmpeg shim's exported C ABI, version 4: the names the engine's DllImports ask for, without the
#: leading underscore Darwin adds. Kept in step with `native/ios/build-ios.sh` and `FfmpegMovieNative`.
ABI_SYMBOLS = (
    "ome_movie_abi_version",
    "ome_movie_open",
    "ome_movie_seek",
    "ome_movie_decode_video",
    "ome_movie_decode_audio",
    "ome_sound_decode",
    "ome_sound_free",
    "ome_movie_last_error",
    "ome_movie_close",
)

#: Godot's entry into a NativeAOT image (gd_mono.cpp:517 at Godot 4.7-stable).
GODOT_ENTRY_POINT = "godotsharp_game_main_init"

EXPECTED_FILE_TYPE = MH_DYLIB
EXPECTED_DTS_SDK = "iphoneos27.1"
EXPECTED_MINIMUM_OS = "27.0"


class CheckError(Exception):
    """A check could not be evaluated (as opposed to a check that failed)."""


class Verifier:
    """Collects the checks in report order and prints them as it goes."""

    def __init__(self) -> None:
        self.passed = 0
        self.failed = 0

    def check(self, name: str, ok: bool, observed: str) -> bool:
        mark = "PASS" if ok else "FAIL"
        print(f"{mark}  {name}  {observed}")
        if ok:
            self.passed += 1
        else:
            self.failed += 1
        return ok


# --- Mach-O -----------------------------------------------------------------------------------------


def _read_fat_arch(data: bytes) -> tuple[int, int]:
    """(slice offset, slice size) of the arm64 image in a universal binary, or of the thin image itself."""
    if len(data) < 8:
        raise CheckError("the file is shorter than a Mach-O header")
    magic_be = struct.unpack(">I", data[:4])[0]
    if magic_be in (FAT_MAGIC, FAT_MAGIC_64):
        is64 = magic_be == FAT_MAGIC_64
        count = struct.unpack(">I", data[4:8])[0]
        entry_size = 32 if is64 else 20
        offset = 8
        for _ in range(count):
            entry = data[offset:offset + entry_size]
            if len(entry) < entry_size:
                raise CheckError("the universal header is truncated")
            if is64:
                cputype, _sub, fat_off, fat_size = struct.unpack(">iiQQ", entry[:24])
            else:
                cputype, _sub, fat_off, fat_size = struct.unpack(">iiII", entry[:16])
            if cputype == CPU_TYPE_ARM64:
                return fat_off, fat_size
            offset += entry_size
        raise CheckError("the universal binary has no arm64 slice")
    return 0, len(data)


def _uleb(data: bytes, offset: int) -> tuple[int, int]:
    result = 0
    shift = 0
    while True:
        if offset >= len(data):
            raise CheckError("a ULEB128 number runs past the export trie")
        byte = data[offset]
        offset += 1
        result |= (byte & 0x7F) << shift
        if not byte & 0x80:
            return result, offset
        shift += 7
        if shift > 63:
            raise CheckError("a ULEB128 number is too long")


def _export_trie_names(data: bytes, start: int, size: int) -> set[str]:
    """Every name the dyld export trie publishes, including re-exports."""
    trie = data[start:start + size]
    if not trie:
        return set()
    names: set[str] = set()

    def walk(node_offset: int, prefix: str, depth: int) -> None:
        if depth > 64:
            raise CheckError("the export trie is deeper than any real one")
        if node_offset >= len(trie):
            raise CheckError("an export trie child points past the trie")
        terminal_size, cursor = _uleb(trie, node_offset)
        if terminal_size:
            _flags, _after_flags = _uleb(trie, cursor)
            names.add(prefix)
            cursor = cursor + terminal_size
        if cursor >= len(trie):
            return
        children = trie[cursor]
        cursor += 1
        for _ in range(children):
            end = trie.find(b"\x00", cursor)
            if end < 0:
                raise CheckError("an export trie edge is not terminated")
            edge = trie[cursor:end].decode("utf-8", errors="replace")
            child_offset, cursor = _uleb(trie, end + 1)
            walk(child_offset, prefix + edge, depth + 1)

    walk(0, "", 0)
    return names


def _symbol_table_exports(data: bytes, symoff: int, nsyms: int, stroff: int, strsize: int) -> set[str]:
    """Exported, defined names from LC_SYMTAB: n_type says defined-in-section and external."""
    names: set[str] = set()
    strings = data[stroff:stroff + strsize]
    for index in range(nsyms):
        entry = data[symoff + index * 16:symoff + index * 16 + 16]
        if len(entry) < 16:
            break
        str_index, n_type = struct.unpack("<IB", entry[:5])
        if n_type & 0xE0:            # N_STAB: a debugging entry, not a symbol
            continue
        if not n_type & 0x01:        # N_EXT
            continue
        if (n_type & 0x0E) not in (0x02, 0x0E):  # N_ABS or N_SECT: defined here
            continue
        end = strings.find(b"\x00", str_index)
        if str_index < len(strings) and end > str_index:
            names.add(strings[str_index:end].decode("utf-8", errors="replace"))
    return names


class MachO:
    """What the header and load commands of one arm64 slice say."""

    def __init__(self, data: bytes) -> None:
        fat_offset, fat_size = _read_fat_arch(data)
        self.data = data[fat_offset:fat_offset + fat_size]
        if len(self.data) < 32:
            raise CheckError("the arm64 slice is shorter than a Mach-O header")
        magic_le = struct.unpack("<I", self.data[:4])[0]
        if magic_le != MH_MAGIC_64:
            # MH_CIGAM_64 means a big-endian image; iOS never produces one, and guessing would hide a defect.
            if struct.unpack(">I", self.data[:4])[0] != MH_MAGIC_64:
                raise CheckError(f"not a 64-bit Mach-O image (first four bytes {self.data[:4].hex()})")
            raise CheckError("a big-endian Mach-O image is not an iOS build")
        (_magic, self.cputype, _cpusub, self.filetype, ncmds, sizeofcmds, _flags, _reserved) = (
            struct.unpack("<IiiIIIII", self.data[:32])
        )
        if 32 + sizeofcmds > len(self.data):
            raise CheckError("the load commands run past the end of the image")

        self.dependencies: list[str] = []
        self.exported: set[str] = set()
        trie_ranges: list[tuple[int, int]] = []
        symtab: tuple[int, int, int, int] | None = None

        cursor = 32
        for _ in range(ncmds):
            command, command_size = struct.unpack("<II", self.data[cursor:cursor + 8])
            if command_size < 8 or cursor + command_size > len(self.data):
                raise CheckError("a load command has an impossible size")
            body = self.data[cursor:cursor + command_size]
            if command in DEPENDENCY_COMMANDS:
                # dylib_command: cmd, cmdsize, name offset (relative to the command), timestamps, versions.
                name_offset = struct.unpack("<I", body[8:12])[0]
                self.dependencies.append(
                    body[name_offset:].split(b"\x00", 1)[0].decode("utf-8", errors="replace")
                )
            elif command == LC_DYLD_INFO_ONLY:
                fields = struct.unpack("<12I", body[:48])
                export_off, export_size = fields[10], fields[11]
                if export_size:
                    trie_ranges.append((export_off, export_size))
            elif command == LC_DYLD_INFO:
                fields = struct.unpack("<12I", body[:48])
                export_off, export_size = fields[10], fields[11]
                if export_size:
                    trie_ranges.append((export_off, export_size))
            elif command == LC_DYLD_EXPORTS_TRIE:
                _cmd, _size, export_off, export_size = struct.unpack("<IIII", body[:16])
                if export_size:
                    trie_ranges.append((export_off, export_size))
            elif command == LC_SYMTAB:
                symtab = struct.unpack("<IIII", body[8:24])
            cursor += command_size

        for export_off, export_size in trie_ranges:
            self.exported |= _export_trie_names(self.data, export_off, export_size)
        if not self.exported and symtab is not None:
            # A stripped image has no symbol table; a debug one does, and both are worth reading.
            self.exported |= _symbol_table_exports(self.data, *symtab)

        self.exported_bare = {name[1:] if name.startswith("_") else name for name in self.exported}


# --- IPA --------------------------------------------------------------------------------------------


class Ipa:
    """The parts of an unsigned .ipa this verifier needs, read from the zip."""

    def __init__(self, path: Path) -> None:
        self.path = path
        self.zip = zipfile.ZipFile(path)
        self.names = self.zip.namelist()
        apps = {name.split("/")[1] for name in self.names
                if name.startswith("Payload/") and name.count("/") > 1}
        if len(apps) != 1:
            raise CheckError(f"the IPA holds {len(apps)} top-level .app bundles, expected exactly one")
        self.app = next(iter(apps))
        self.bundle = f"Payload/{self.app}/"
        self.info = plistlib.loads(self.zip.read(self.bundle + "Info.plist"))
        self.frameworks = sorted({
            name[len(self.bundle + "Frameworks/"):].split("/")[0]
            for name in self.names
            if name.startswith(self.bundle + "Frameworks/")
            and len(name) > len(self.bundle + "Frameworks/")
        })
        self.dylibs = sorted(name for name in self.names if name.endswith(".dylib"))

    def find_engine(self, engine_name: str) -> tuple[str, bytes] | None:
        """The engine's dylib: Frameworks/<name>.framework/<name>, else a bare <name>.dylib."""
        framework = f"{self.bundle}Frameworks/{engine_name}.framework/{engine_name}"
        if framework in self.names:
            return framework, self.zip.read(framework)
        for name in self.names:
            if name.startswith(self.bundle) and name.endswith(f"/{engine_name}.dylib"):
                return name, self.zip.read(name)
        return None

    def has_code_signature(self) -> bool:
        return any("_CodeSignature/" in name for name in self.names)

    def has_provisioning_profile(self) -> bool:
        return any(name.endswith(".mobileprovision") for name in self.names)

    def close(self) -> None:
        self.zip.close()

    def __enter__(self) -> "Ipa":
        return self

    def __exit__(self, *_exception: object) -> None:
        self.close()


# --- the checks -------------------------------------------------------------------------------------


def verify_macho(verifier: Verifier, macho: MachO | None, source: str) -> None:
    if macho is None:
        reason = f"no {source} to read"
        verifier.check("macho.filetype", False, reason)
        verifier.check("macho.cputype", False, reason)
        for symbol in (GODOT_ENTRY_POINT, *ABI_SYMBOLS):
            verifier.check(f"macho.exports.{symbol}", False, reason)
        verifier.check("macho.deps.no-libdl", False, reason)
        verifier.check("macho.deps.no-third-party", False, reason)
        return

    verifier.check("macho.filetype", macho.filetype == EXPECTED_FILE_TYPE,
                   f"{macho.filetype} (MH_DYLIB={EXPECTED_FILE_TYPE})")
    verifier.check("macho.cputype", macho.cputype == CPU_TYPE_ARM64,
                   f"0x{macho.cputype & 0xFFFFFFFF:08x} (arm64=0x{CPU_TYPE_ARM64:08x})")

    for symbol in (GODOT_ENTRY_POINT, *ABI_SYMBOLS):
        present = symbol in macho.exported_bare
        verifier.check(f"macho.exports.{symbol}", present,
                       "present" if present else "MISSING from the export table")

    libdl = [path for path in macho.dependencies if "libdl" in Path(path).name]
    verifier.check("macho.deps.no-libdl", not libdl,
                   "none" if not libdl else ", ".join(libdl))

    third_party = [path for path in macho.dependencies
                   if not path.startswith(SYSTEM_DEPENDENCY_PREFIXES)]
    verifier.check("macho.deps.no-third-party", not third_party,
                   "system only" if not third_party else ", ".join(third_party))
    verifier.check("macho.deps.list", True, ", ".join(macho.dependencies) or "none")


def verify_ipa(verifier: Verifier, ipa: Ipa, engine_name: str) -> None:
    verifier.check("ipa.info-plist.dts-sdk", ipa.info.get("DTSDKName") == EXPECTED_DTS_SDK,
                   f"{ipa.info.get('DTSDKName')!r} (expected {EXPECTED_DTS_SDK!r})")
    verifier.check("ipa.info-plist.minimum-os", ipa.info.get("MinimumOSVersion") == EXPECTED_MINIMUM_OS,
                   f"{ipa.info.get('MinimumOSVersion')!r} (expected {EXPECTED_MINIMUM_OS!r})")
    verifier.check("ipa.info-plist.bundle-id", bool(ipa.info.get("CFBundleIdentifier")),
                   str(ipa.info.get("CFBundleIdentifier")))
    verifier.check("ipa.unsigned.no-code-signature", not ipa.has_code_signature(),
                   "absent" if not ipa.has_code_signature() else "_CodeSignature/ present")
    verifier.check("ipa.unsigned.no-provisioning-profile", not ipa.has_provisioning_profile(),
                   "absent" if not ipa.has_provisioning_profile()
                   else "embedded.mobileprovision present")
    verifier.check("ipa.frameworks", True, ", ".join(ipa.frameworks) or "none")
    verifier.check("ipa.embedded-dylibs", not ipa.dylibs,
                   "none" if not ipa.dylibs else ", ".join(ipa.dylibs))

    found = ipa.find_engine(engine_name)
    verifier.check("ipa.engine-binary", found is not None,
                   found[0] if found else f"no {engine_name}.framework/{engine_name} or {engine_name}.dylib "
                                          f"under {ipa.bundle}Frameworks/")
    verify_macho(verifier, MachO(found[1]) if found else None, f"{engine_name} image in the IPA")


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(
        description="Verify an unsigned iOS engine shell (IPA or dylib) without macOS tools.")
    parser.add_argument("path", type=Path, help="the .ipa or Mach-O dylib to check")
    parser.add_argument("--engine-name", default="OME",
                        help="the engine binary's name inside the app (default: OME)")
    args = parser.parse_args(argv)

    if not args.path.is_file():
        print(f"error: {args.path} is not a file", file=sys.stderr)
        return 2

    verifier = Verifier()
    try:
        if zipfile.is_zipfile(args.path):
            with Ipa(args.path) as ipa:
                verify_ipa(verifier, ipa, args.engine_name)
        else:
            verify_macho(verifier, MachO(args.path.read_bytes()), args.path.name)
    except (CheckError, KeyError, zipfile.BadZipFile, plistlib.InvalidFileException) as error:
        # A file that cannot even be read is a failure of the input, not a pass by default.
        verifier.check("input.readable", False, f"{type(error).__name__}: {error}")
        print(f"error: {error}", file=sys.stderr)
        print(f"summary: {verifier.passed} passed, {verifier.failed} failed", file=sys.stderr)
        return 1

    print(f"summary: {verifier.passed} passed, {verifier.failed} failed", file=sys.stderr)
    return 0 if verifier.failed == 0 else 1


if __name__ == "__main__":
    sys.exit(main())
