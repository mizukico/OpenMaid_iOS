#!/usr/bin/env python3
"""Unit tests for sys4-bake.py (synthetic scripts; no game data touched).

Covers the four required behaviours: equal-length replacement, longer replacement, miss keeps the original, and
an over-long translation is rejected instead of truncated.

Run: py -3 -m unittest discover -s tools/native -p "test_sys4_bake.py" -v
"""

from __future__ import annotations

import json
import struct
import sys
import tempfile
import unittest
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
import importlib.util

SPEC = importlib.util.spec_from_file_location("sys4_bake", Path(__file__).resolve().parent / "sys4-bake.py")
bake_mod = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(bake_mod)


def make_script(text: str, encoding: str = "gbk") -> bytes:
    """A minimal SYS4 script: a string operand, a nop, the padded string, and an empty table."""
    raw = text.encode(encoding) + b"\x00"
    while len(raw) % 4:
        raw += b"\x00"
    string_dwords = list(struct.unpack("<%dI" % (len(raw) // 4), bytes(b ^ 0xFF for b in raw)))
    body = [0x2, 0x2, 4, 0x1] + string_dwords
    fields = [0] * 13
    fields[8] = 4 + len(string_dwords)   # F8 = T1 offset = end of strings
    fields[10] = fields[8]               # F10 = T2 offset
    fields[12] = fields[8]               # F12 = T3 offset
    header = bytearray(b"SYS4438 ")
    header += struct.pack("<13I", *fields)
    return bytes(header) + struct.pack("<%dI" % len(body), *body)


def make_opcodes(path: Path) -> None:
    path.write_text(json.dumps({"meta": {"arg_types": {"0x2": "string"}},
                                "opcodes": [{"op": "0x2", "label": "show-text", "argc": 1},
                                            {"op": "0x1", "label": "nop", "argc": 0}]}), encoding="utf-8")


class BakeTests(unittest.TestCase):
    def setUp(self) -> None:
        self.tmp = tempfile.TemporaryDirectory()
        self.dir = Path(self.tmp.name)
        self.opcodes = self.dir / "opcodes.json"
        make_opcodes(self.opcodes)
        self.opcodes_map = bake_mod.load_opcodes(self.opcodes)

    def tearDown(self) -> None:
        self.tmp.cleanup()

    def _bake(self, script_text: str, table: dict[str, str], max_bytes: int = 4096):
        source = self.dir / "T.BIN"
        source.write_bytes(make_script(script_text))
        out, report = bake_mod.bake(source, table, self.opcodes_map, "gbk", max_bytes)
        return source, out, report

    def test_equal_length_replacement(self):
        _, out, report = self._bake("取消", {"取消": "确定"})
        self.assertTrue(report["integrity_clean"])
        self.assertEqual(1, len(report["replaced"]))
        self.assertFalse(report["replaced"][0]["length_changed"])
        fields, body, starts, _ = bake_mod.parse_script_bytes(out, self.opcodes_map)
        self.assertEqual("确定", bake_mod.decode_string(body, starts[0]).decode("gbk"))
        self.assertEqual(0, report["delta_dwords"])

    def test_longer_replacement(self):
        _, out, report = self._bake("取消", {"取消": "确定要退出游戏吗？"})
        self.assertTrue(report["integrity_clean"])
        self.assertGreater(report["delta_dwords"], 0)
        _, body, starts, _ = bake_mod.parse_script_bytes(out, self.opcodes_map)
        self.assertEqual("确定要退出游戏吗？", bake_mod.decode_string(body, starts[0]).decode("gbk"))
        self.assertEqual(report["old_fields"][8] + report["delta_dwords"], report["new_fields"][8])

    def test_miss_keeps_the_original(self):
        source, out, report = self._bake("取消", {"不一致": "无关"})
        self.assertTrue(report["integrity_clean"])
        self.assertEqual(0, len(report["replaced"]))
        self.assertEqual(1, len(report["misses"]))
        self.assertEqual(out, source.read_bytes())          # byte-identical file when nothing matches
        _, body, starts, _ = bake_mod.parse_script_bytes(out, self.opcodes_map)
        self.assertEqual("取消", bake_mod.decode_string(body, starts[0]).decode("gbk"))

    def test_over_long_translation_is_rejected_not_truncated(self):
        _, out, report = self._bake("取消", {"取消": "确定要退出游戏吗？请确认"}, max_bytes=8)
        self.assertTrue(report["integrity_clean"])
        self.assertEqual(1, len(report["rejected"]))
        self.assertEqual(0, len(report["replaced"]))
        _, body, starts, _ = bake_mod.parse_script_bytes(out, self.opcodes_map)
        self.assertEqual("取消", bake_mod.decode_string(body, starts[0]).decode("gbk"))  # original kept whole


if __name__ == "__main__":
    unittest.main()
