#!/usr/bin/env python3
"""Tests for tools/ios/verify-engine-shell.py, using fixtures built here rather than a macOS build.

Why fixtures: the only real iOS engine image is produced on a macOS runner, so without one the verifier
could quietly always say "MISSING" and still look useful. These tests build Mach-O images whose export
trie, dependencies and header are exactly what the verifier claims to read, plus the failure shapes it
must catch (a libdl dependency, a missing symbol, an x86_64 slice, a signed bundle), and an unsigned .ipa
around them. `tools/ios/verify-engine-shell.py` is invoked through its CLI so the exit codes are covered
too.

    python3 tools/ios/tests/test_verify_engine_shell.py
"""

from __future__ import annotations

import contextlib
import importlib.util
import io
import plistlib
import struct
import sys
import tempfile
import unittest
import zipfile
from pathlib import Path

TOOLS = Path(__file__).resolve().parent.parent
sys.path.insert(0, str(TOOLS))

_spec = importlib.util.spec_from_file_location("verify_engine_shell", TOOLS / "verify-engine-shell.py")
verify = importlib.util.module_from_spec(_spec)
assert _spec.loader is not None
_spec.loader.exec_module(verify)

MH_MAGIC_64 = 0xFEEDFACF
CPU_TYPE_ARM64 = 0x0100000C
CPU_TYPE_X86_64 = 0x01000007
MH_DYLIB = 0x6
LC_LOAD_DYLIB = 0xC
LC_DYLD_EXPORTS_TRIE = 0x80000033


def _uleb(value: int) -> bytes:
    out = bytearray()
    while True:
        byte = value & 0x7F
        value >>= 7
        if value:
            out.append(byte | 0x80)
        else:
            out.append(byte)
            return bytes(out)


class _TrieNode:
    def __init__(self) -> None:
        self.terminal = False
        self.children: dict[int, "_TrieNode"] = {}


def _build_trie(names: list[str]) -> bytes:
    root = _TrieNode()
    for name in names:
        node = root
        for byte in name.encode():
            node = node.children.setdefault(byte, _TrieNode())
        node.terminal = True

    nodes: list[_TrieNode] = []

    def collect(node: _TrieNode) -> None:
        nodes.append(node)
        for byte in sorted(node.children):
            collect(node.children[byte])

    collect(root)

    # A child's offset is a ULEB, whose width depends on the offset itself, so lay the nodes out, re-measure
    # with those offsets, and repeat until the sizes stop changing (one or two rounds for a trie this small).
    offsets: dict[int, int] = {id(node): 0 for node in nodes}
    sizes: dict[int, int] = {id(node): 0 for node in nodes}
    for _ in range(8):
        changed = False
        offset = 0
        for node in nodes:
            size = _node_size(node, offsets)
            if sizes[id(node)] != size:
                sizes[id(node)] = size
                changed = True
            offsets[id(node)] = offset
            offset += size
        if not changed:
            break

    return b"".join(_emit_node(node, offsets) for node in nodes)


def _node_size(node: _TrieNode, offsets: dict[int, int]) -> int:
    if node.terminal:
        payload = _uleb(0) + _uleb(0)  # flags, address
        total = len(_uleb(len(payload))) + len(payload)
    else:
        total = len(_uleb(0))
    total += 1  # the child-count byte
    for byte in sorted(node.children):
        total += 1 + 1 + len(_uleb(offsets[id(node.children[byte])]))
    return total


def _emit_node(node: _TrieNode, offsets: dict[int, int]) -> bytes:
    out = bytearray()
    if node.terminal:
        payload = _uleb(0) + _uleb(0)  # flags, address
        out += _uleb(len(payload)) + payload
    else:
        out += _uleb(0)
    out.append(len(node.children))
    for byte in sorted(node.children):
        out += bytes([byte]) + b"\x00" + _uleb(offsets[id(node.children[byte])])
    return bytes(out)


def _load_dylib(name: str) -> bytes:
    # dylib_command: cmd, cmdsize, name offset (24: past this command's own header), then three versions.
    payload = struct.pack("<I", 24) + struct.pack("<III", 1, 1, 1) + name.encode() + b"\x00"
    pad = (-(8 + len(payload))) % 8
    body = payload + b"\x00" * pad
    return struct.pack("<II", LC_LOAD_DYLIB, 8 + len(body)) + body


def build_dylib(names: list[str], dependencies: list[str], cputype: int = CPU_TYPE_ARM64) -> bytes:
    trie = _build_trie(names)
    trie_command = struct.pack("<IIII", LC_DYLD_EXPORTS_TRIE, 16, 0, len(trie))  # offset patched below
    dep_commands = b"".join(_load_dylib(dep) for dep in dependencies)

    commands = trie_command + dep_commands
    header_size = 32
    trie_offset = header_size + len(commands)
    trie_command = struct.pack("<IIII", LC_DYLD_EXPORTS_TRIE, 16, trie_offset, len(trie))
    commands = trie_command + dep_commands

    header = struct.pack("<IiiIIIII", MH_MAGIC_64, cputype, 0, MH_DYLIB, 1 + len(dependencies),
                         len(commands), 0x00100085, 0)
    return header + commands + trie


ALL_EXPORTS = [verify.GODOT_ENTRY_POINT, *verify.ABI_SYMBOLS]


class VerifyEngineShellTests(unittest.TestCase):
    def run_cli(self, path: Path) -> tuple[int, list[str]]:
        captured = io.StringIO()
        with contextlib.redirect_stdout(captured):
            code = verify.main([str(path)])
        return code, [line for line in captured.getvalue().splitlines() if line]

    def make_ipa(self, payload: bytes, *, dts_sdk: str = "iphoneos27.1", minimum_os: str = "27.0",
                 signed: bool = False, framework_name: str = "OME") -> Path:
        info = {
            "CFBundleIdentifier": "org.openmaid.test",
            "CFBundleExecutable": "TestApp",
            "DTSDKName": dts_sdk,
            "MinimumOSVersion": minimum_os,
        }
        directory = Path(tempfile.mkdtemp(prefix="verify-engine-shell-"))
        ipa = directory / "Test.ipa"
        with zipfile.ZipFile(ipa, "w") as archive:
            archive.writestr("Payload/TestApp.app/Info.plist", plistlib.dumps(info))
            archive.writestr("Payload/TestApp.app/TestApp", b"\x00" * 16)
            archive.writestr(f"Payload/TestApp.app/Frameworks/{framework_name}.framework/Info.plist",
                             plistlib.dumps({"CFBundleExecutable": framework_name}))
            archive.writestr(f"Payload/TestApp.app/Frameworks/{framework_name}.framework/{framework_name}",
                             payload)
            if signed:
                archive.writestr("Payload/TestApp.app/_CodeSignature/CodeResources", b"<plist/>")
                archive.writestr("Payload/TestApp.app/embedded.mobileprovision", b"profile")
        return ipa

    def test_a_complete_engine_image_passes_every_check(self) -> None:
        directory = Path(tempfile.mkdtemp(prefix="verify-engine-shell-"))
        dylib = directory / "OME"
        dylib.write_bytes(build_dylib(ALL_EXPORTS, ["/usr/lib/libSystem.B.dylib"]))

        code, lines = self.run_cli(dylib)

        self.assertEqual(0, code, "\n".join(lines))
        self.assertTrue(all(line.startswith("PASS") for line in lines), "\n".join(lines))
        self.assertEqual(5 + len(ALL_EXPORTS), len(lines))

    def test_a_libdl_dependency_fails_only_that_check(self) -> None:
        directory = Path(tempfile.mkdtemp(prefix="verify-engine-shell-"))
        dylib = directory / "OME"
        dylib.write_bytes(build_dylib(ALL_EXPORTS, ["/usr/lib/libSystem.B.dylib", "/usr/lib/libdl.dylib"]))

        code, lines = self.run_cli(dylib)

        self.assertEqual(1, code)
        failed = [line for line in lines if line.startswith("FAIL")]
        self.assertEqual(1, len(failed), "\n".join(lines))
        self.assertIn("macho.deps.no-libdl", failed[0])

    def test_a_third_party_dependency_fails(self) -> None:
        directory = Path(tempfile.mkdtemp(prefix="verify-engine-shell-"))
        dylib = directory / "OME"
        dylib.write_bytes(build_dylib(
            ALL_EXPORTS, ["/usr/lib/libSystem.B.dylib", "@rpath/libome_movie_ffmpeg.dylib"]))

        code, lines = self.run_cli(dylib)

        self.assertEqual(1, code)
        failed = [line for line in lines if line.startswith("FAIL")]
        self.assertEqual(1, len(failed), "\n".join(lines))
        self.assertIn("macho.deps.no-third-party", failed[0])

    def test_a_missing_abi_symbol_fails_its_own_row(self) -> None:
        directory = Path(tempfile.mkdtemp(prefix="verify-engine-shell-"))
        dylib = directory / "OME"
        dylib.write_bytes(build_dylib(
            [name for name in ALL_EXPORTS if name != "ome_sound_free"],
            ["/usr/lib/libSystem.B.dylib"]))

        code, lines = self.run_cli(dylib)

        self.assertEqual(1, code)
        failed = [line for line in lines if line.startswith("FAIL")]
        self.assertEqual(1, len(failed), "\n".join(lines))
        self.assertIn("macho.exports.ome_sound_free", failed[0])

    def test_an_x86_64_image_is_not_an_ios_device_build(self) -> None:
        directory = Path(tempfile.mkdtemp(prefix="verify-engine-shell-"))
        dylib = directory / "OME"
        dylib.write_bytes(build_dylib(ALL_EXPORTS, ["/usr/lib/libSystem.B.dylib"], CPU_TYPE_X86_64))

        code, lines = self.run_cli(dylib)

        self.assertEqual(1, code)
        failed = [line for line in lines if line.startswith("FAIL")]
        self.assertEqual(1, len(failed), "\n".join(lines))
        self.assertIn("macho.cputype", failed[0])

    def test_a_universal_binary_is_read_at_its_arm64_slice(self) -> None:
        # dylibs out of an xcframework are thin, but a simulator/device merge can leave a fat file; the verifier
        # must pick the arm64 slice rather than declare the file unreadable.
        arm64 = build_dylib(ALL_EXPORTS, ["/usr/lib/libSystem.B.dylib"])
        x86 = build_dylib(ALL_EXPORTS, ["/usr/lib/libSystem.B.dylib"], CPU_TYPE_X86_64)

        offset_64 = 8 + 2 * 20
        offset_x86 = offset_64 + len(arm64)
        fat = struct.pack(">II", 0xCAFEBABE, 2)
        fat += struct.pack(">iiIII", CPU_TYPE_X86_64, 0, offset_x86, len(x86), 0)
        fat += struct.pack(">iiIII", CPU_TYPE_ARM64, 0, offset_64, len(arm64), 0)
        fat += arm64 + x86

        directory = Path(tempfile.mkdtemp(prefix="verify-engine-shell-"))
        dylib = directory / "OME"
        dylib.write_bytes(fat)

        code, lines = self.run_cli(dylib)

        self.assertEqual(0, code, "\n".join(lines))
        self.assertIn("arm64", "\n".join(line for line in lines if "macho.cputype" in line))

    def test_an_unsigned_ipa_with_a_complete_engine_passes(self) -> None:
        ipa = self.make_ipa(build_dylib(ALL_EXPORTS, ["/usr/lib/libSystem.B.dylib"]))

        code, lines = self.run_cli(ipa)

        self.assertEqual(0, code, "\n".join(lines))
        checks = {line.split("  ")[1]: line.split("  ")[0] for line in lines}
        self.assertEqual("PASS", checks["ipa.info-plist.dts-sdk"])
        self.assertEqual("PASS", checks["ipa.info-plist.minimum-os"])
        self.assertEqual("PASS", checks["ipa.engine-binary"])
        self.assertEqual("PASS", checks["ipa.frameworks"])
        self.assertIn("OME.framework", "\n".join(lines))

    def test_an_ipa_with_a_wrong_sdk_and_a_signature_fails_those_rows(self) -> None:
        ipa = self.make_ipa(build_dylib(ALL_EXPORTS, ["/usr/lib/libSystem.B.dylib"]),
                            dts_sdk="iphoneos26.4", minimum_os="26.0", signed=True)

        code, lines = self.run_cli(ipa)

        self.assertEqual(1, code)
        failed = [line for line in lines if line.startswith("FAIL")]
        names = [line.split("  ")[1] for line in failed]
        self.assertIn("ipa.info-plist.dts-sdk", names)
        self.assertIn("ipa.info-plist.minimum-os", names)
        self.assertIn("ipa.unsigned.no-code-signature", names)
        self.assertIn("ipa.unsigned.no-provisioning-profile", names)

    def test_an_ipa_without_the_engine_fails_every_macho_row(self) -> None:
        # This is the v0.1.6-spike shape: a shell with no engine image yet. Structural checks pass, and the
        # verifier must not report the engine as present just because the shell is well formed.
        directory = Path(tempfile.mkdtemp(prefix="verify-engine-shell-"))
        info = {"CFBundleIdentifier": "org.openmaid.spike", "CFBundleExecutable": "Spike",
                "DTSDKName": "iphoneos27.1", "MinimumOSVersion": "27.0"}
        ipa = directory / "Spike.ipa"
        with zipfile.ZipFile(ipa, "w") as archive:
            archive.writestr("Payload/Spike.app/Info.plist", plistlib.dumps(info))
            archive.writestr("Payload/Spike.app/Spike", b"\x00" * 16)

        code, lines = self.run_cli(ipa)

        self.assertEqual(1, code)
        failed = [line for line in lines if line.startswith("FAIL")]
        self.assertTrue(all("macho." in line or "ipa.engine-binary" in line for line in failed), "\n".join(failed))
        # Fifteen: the engine-binary row, then the file type, the CPU, the ten exports and the two dependency rules.
        self.assertEqual(15, len(failed))

    def test_a_garbage_file_fails_instead_of_passing(self) -> None:
        directory = Path(tempfile.mkdtemp(prefix="verify-engine-shell-"))
        junk = directory / "OME.dylib"
        junk.write_bytes(b"not a mach-o image at all")

        code, lines = self.run_cli(junk)

        self.assertEqual(1, code)
        self.assertTrue(any(line.startswith("FAIL") for line in lines))


if __name__ == "__main__":
    unittest.main(verbosity=2)
