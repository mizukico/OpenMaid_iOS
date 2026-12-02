#!/usr/bin/env python3
r"""Bake a translation table into SYS4 scripts (offline; writes only the output directory).

Why this exists: the iOS port has no runtime text replacement, so a translation has to be baked into the loose
`.BIN` files, which the engine already loads first (loose layer) and decodes as GBK.

Format facts this tool relies on (measured, see internal/docs/ios/SYS4-STRING-REWRITE-2026-12-02.md):
  * header = 8-byte magic + 13 u32 fields, body = dwords after 0x3C;
  * an inline string operand is `<type=2><dword index of the string's first dword>`; characters are dwords XOR
    0xFFFFFFFF, NUL-terminated, padded to a dword — there is no per-string length field;
  * F8 = T1 offset (end of code+strings), F10 = T2 offset, F12 = T3 offset, all in dwords relative to the body;
  * code (and every jump/call/function-table target) lives before the strings, so growing a string only shifts the
    operand indices after it and F8/F10/F12.

Input: a source `.BIN`, a table (JSON object or TSV `key<TAB>value`), the opcode table (`build/opcodes.json`), and an
output directory. Strings with no entry stay byte-identical (the safe fallback). Nothing is ever truncated: a
translation that does not fit the format is reported as rejected.

Usage:
  py -3 tools/native/sys4-bake.py --script X.BIN --table zh.json --opcodes build/opcodes.json \
      --out-dir out/ [--encoding gbk] [--max-bytes 4096] [--report out/report.json]
"""

from __future__ import annotations

import argparse
import json
import struct
import sys
from pathlib import Path

HEADER_SIZE = 0x3C
FIELDS = 13
MAX_STRING_BYTES = 4096  # Sys4StringCodec's decode limit; longer operands are refused, not truncated.


def load_opcodes(path: Path) -> dict[int, int]:
    data = json.loads(path.read_text(encoding="utf-8"))
    return {int(entry["op"], 16): int(entry["argc"]) for entry in data["opcodes"]}


def decode_string(dwords, start: int):
    raw = bytearray()
    i = start
    while i < len(dwords):
        raw += struct.pack("<I", dwords[i] ^ 0xFFFFFFFF)
        if 0 in raw[-4:]:
            break
        i += 1
    if b"\x00" in raw:
        raw = raw[: raw.index(0)]
    return bytes(raw)


def ndwords_for(byte_length: int) -> int:
    return (byte_length + 1 + 3) // 4


def encode_string(text: str, encoding: str) -> bytes:
    raw = text.encode(encoding) + b"\x00"
    while len(raw) % 4:
        raw += b"\x00"
    return bytes(b ^ 0xFF for b in raw)


def parse_script_bytes(raw: bytes, opcodes: dict[int, int]):
    if len(raw) < HEADER_SIZE or raw[:4] != b"SYS4":
        raise SystemExit("not a SYS4 script")
    fields = list(struct.unpack_from("<13I", raw, 8))
    body = list(struct.unpack_from("<%dI" % ((len(raw) - HEADER_SIZE) // 4), raw, HEADER_SIZE))
    code_end = fields[8]
    starts: list[int] = []
    refs: dict[int, int] = {}  # operand-value dword position -> string start dword
    i = 0
    while i < code_end:
        op = body[i]
        argc = opcodes.get(op)
        if argc is None or i + 1 + 2 * argc > len(body):
            raise SystemExit(f"decode desynced at dword {i} (opcode 0x{op:x})")
        for a in range(argc):
            atype = body[i + 1 + 2 * a]
            aval = body[i + 2 + 2 * a]
            if atype == 2 and 0 <= aval < len(body):
                code_end = min(code_end, aval)
                starts.append(aval)
                refs[i + 2 + 2 * a] = aval
        i += 1 + 2 * argc
    unique = sorted(set(starts))
    return fields, body, unique, refs


def parse_script(path: Path, opcodes: dict[int, int]):
    return parse_script_bytes(path.read_bytes(), opcodes)


def integrity_ok(raw: bytes, opcodes: dict[int, int]) -> bool:
    try:
        fields, _body, _starts, _refs = parse_script_bytes(raw, opcodes)
    except SystemExit:
        return False
    return fields[8] <= fields[10] <= fields[12] <= (len(raw) - HEADER_SIZE) // 4


def load_table(path: Path) -> dict[str, str]:
    text = path.read_text(encoding="utf-8-sig")
    if path.suffix.lower() == ".json":
        data = json.loads(text)
        return {str(k): str(v) for k, v in data.items()}
    table = {}
    for line in text.splitlines():
        if not line.strip() or line.lstrip().startswith("#"):
            continue
        key, _, value = line.partition("\t")
        if not value:
            raise SystemExit(f"{path}: line is not `key<TAB>value`: {line!r}")
        table[key] = value
    return table


def bake(source: Path, table: dict[str, str], opcodes: dict[int, int], encoding: str, max_bytes: int) -> tuple[bytes, dict]:
    fields, body, starts, refs = parse_script(source, opcodes)
    first_string = starts[0] if starts else fields[8]
    table_start = fields[8]

    old_texts = {}
    replacements = []
    misses = []
    rejected = []
    new_start_of: dict[int, int] = {}

    region: list[int] = []
    for index, start in enumerate(starts):
        slot_end = starts[index + 1] if index + 1 < len(starts) else table_start
        slot_dwords = slot_end - start
        raw = decode_string(body, start)
        try:
            text = raw.decode(encoding)
        except UnicodeDecodeError:
            text = None
        old_texts[start] = text
        target = table.get(text) if text is not None else None

        if target is not None:
            try:
                target_bytes = target.encode(encoding)
            except UnicodeEncodeError as error:
                rejected.append({"old": text, "new": target, "at_dword": start,
                                 "reason": f"not encodable as {encoding}: {error}"})
                target = None
            else:
                if len(target_bytes) + 1 > max_bytes:
                    rejected.append({"old": text, "new": target, "at_dword": start,
                                     "reason": f"translation needs {len(target_bytes) + 1} bytes, limit {max_bytes}"})
                    target = None
                else:
                    replacements.append({
                        "old": text, "new": target, "at_dword": start, "slot_dwords": slot_dwords,
                        "old_chars": len(text), "new_chars": len(target),
                        "old_bytes": len(raw), "new_bytes": len(target_bytes),
                        "length_changed": (len(target_bytes) + 1 + 3) // 4 != slot_dwords,
                    })
        elif text is not None:
            misses.append({"text": text, "at_dword": start})

        new_start_of[start] = first_string + len(region)
        if target is not None:
            encoded = encode_string(target, encoding)
            nd = len(encoded) // 4
            if nd <= slot_dwords:
                # Fits the original slot: keep the slot width so untouched strings do not move.
                region.extend(struct.unpack("<%dI" % nd, encoded))
                region.extend([0] * (slot_dwords - nd))
            else:
                region.extend(struct.unpack("<%dI" % nd, encoded))
        else:
            # Not translated (or rejected): keep the original slot bytes exactly, slack included.
            region.extend(body[start:slot_end])

    region_end = first_string + len(region)
    new_body = list(body[:first_string]) + region + list(body[table_start:])
    delta = region_end - table_start

    # Only the operand VALUES change (their positions are in the code, before the strings).
    for value_pos, start in refs.items():
        new_body[value_pos] = new_start_of[start]

    new_fields = list(fields)
    if delta:
        for index in (8, 10, 12):
            new_fields[index] += delta

    header = bytearray(HEADER_SIZE)
    header[0:8] = source.read_bytes()[0:8]
    for i, value in enumerate(new_fields):
        struct.pack_into("<I", header, 8 + i * 4, value & 0xFFFFFFFF)
    out = bytes(header) + struct.pack("<%dI" % len(new_body), *new_body)

    report = {
        "source": str(source),
        "encoding": encoding,
        "strings_total": len(starts),
        "replaced": replacements,
        "misses": misses,
        "rejected": rejected,
        "delta_dwords": delta,
        "old_bytes": len(source.read_bytes()),
        "new_bytes": len(out),
        "old_fields": fields,
        "new_fields": new_fields,
        "integrity_clean": integrity_ok(out, opcodes),
    }
    return out, report


def xor_bytes(raw: bytes) -> bytes:
    data = raw + b"\x00"
    while len(data) % 4:
        data += b"\x00"
    return bytes(b ^ 0xFF for b in data)


def main() -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("--script", required=True, type=Path)
    ap.add_argument("--table", required=True, type=Path)
    ap.add_argument("--opcodes", required=True, type=Path)
    ap.add_argument("--out-dir", required=True, type=Path)
    ap.add_argument("--encoding", default="gbk")
    ap.add_argument("--max-bytes", type=int, default=MAX_STRING_BYTES)
    ap.add_argument("--report", type=Path, default=None)
    args = ap.parse_args()

    opcodes = load_opcodes(args.opcodes)
    table = load_table(args.table)
    out, report = bake(args.script, table, opcodes, args.encoding, args.max_bytes)
    args.out_dir.mkdir(parents=True, exist_ok=True)
    target = args.out_dir / args.script.name
    target.write_bytes(out)
    report["written"] = str(target)
    report_path = args.report or (args.out_dir / (args.script.stem + ".bake-report.json"))
    report_path.write_text(json.dumps(report, ensure_ascii=False, indent=2), encoding="utf-8")

    print(f"{args.script.name}: {len(report['replaced'])} replaced, {len(report['misses'])} missed, "
          f"{len(report['rejected'])} rejected, integrity={'CLEAN' if report['integrity_clean'] else 'BROKEN'}")
    for item in report["rejected"]:
        print(f"  rejected: {item['old']!r} -> {item['new']!r}: {item['reason']}")
    print(f"  wrote {target}")
    print(f"  report {report_path}")
    return 0 if report["integrity_clean"] else 1


if __name__ == "__main__":
    sys.exit(main())
