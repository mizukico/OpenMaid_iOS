r"""Replace one inline SYS4 string with a longer one and re-locate every reference (experiment tool, #W121).

Reads the original read-only; writes only the path given by --out (a copy under D:\Open-work).

What the format holds (measured on the real scripts):
  * header = 8-byte magic + 13 u32 fields (F0..F12), body = dwords from 0x3C.
  * an inline string operand is: <type=2><dword index of the string's first dword>; the characters are dwords
    XOR 0xFFFFFFFF, NUL-terminated. There is NO per-string length field: the length comes from the NUL.
  * F8 = offset (in dwords) of table T1 = end of code+strings; F10 = T2 offset; F12 = T3 offset.
    Growing the strings region by `delta` dwords therefore shifts F8/F10/F12 by `delta`, and every string operand
    whose target starts after the edited string shifts by `delta` too. The code itself (before the strings) does not
    move, so instruction targets (jmp/jcc/call/callback) stay valid.

Usage:
  py -3 tools/ios/sys4-string-rewrite.py --script F:\download\CKDDM\MENU.BIN --match "否" \
      --new-text "……不行，这里不能选。" --out D:\Open-work\bots\frontend2\artifacts\rewrite\MENU.rewrite.BIN
"""

from __future__ import annotations

import argparse
import struct
import sys
from pathlib import Path

HEADER_FIELDS = 13


def operand_bytes(dwords, start: int) -> bytes:
    """The stored string bytes from its first dword until the NUL (XOR 0xFFFFFFFF throughout)."""
    raw = bytearray()
    i = start
    while i < len(dwords):
        x = dwords[i] ^ 0xFFFFFFFF
        raw += struct.pack("<I", x)
        if 0 in raw[-4:]:
            break
        i += 1
    if b"\x00" in raw:
        raw = raw[: raw.index(0)]
    return bytes(raw)


def ndwords_for(byte_length: int) -> int:
    return (byte_length + 1 + 3) // 4


def load(sys4load, path: Path):
    script = sys4load.load(path)
    sys4load.decode_code(script)
    return script


def encode_string(text: str) -> bytes:
    """The operand bytes as stored: GBK, XOR 0xFF, NUL-terminated, padded to a dword."""
    raw = text.encode("gbk") + b"\x00"
    while len(raw) % 4:
        raw += b"\x00"
    return bytes(b ^ 0xFF for b in raw)


def build(sys4load, source: Path, match: str, new_text: str, encoding: str) -> tuple[bytes, dict]:
    script = load(sys4load, source)
    if script.code_end < 0 or not script.strings:
        raise SystemExit("script has no inline strings")
    decoded = {}
    for start in script.strings:
        try:
            decoded[start] = operand_bytes(script.dwords, start).decode(encoding)
        except UnicodeDecodeError:
            continue
    hits = [(start, text) for start, text in decoded.items() if match in text]
    if not hits:
        raise SystemExit(f"no inline string contains {match!r} (decoded as {encoding})")
    start, old_text = hits[0]
    old_raw_len = len(operand_bytes(script.dwords, start))
    old_nd = ndwords_for(old_raw_len)

    new_bytes = encode_string(new_text)
    new_nd = len(new_bytes) // 4
    delta = new_nd - old_nd

    dwords = list(script.dwords)
    old = dwords[start : start + old_nd]
    body = dwords[:start] + list(struct.unpack("<%dI" % new_nd, new_bytes)) + dwords[start + old_nd :]

    # Every string operand that points past the edited string moves with it. The operands live in the code, before
    # the strings, so their positions do not change; only their values do.
    shifted = 0
    for value_pos, target in script.string_refs.items():
        if target >= start + old_nd:
            body[value_pos] = target + delta
            shifted += 1
        elif target > start:
            raise SystemExit(f"string operands share a block (target {target} inside the edited string)")

    fields = list(script.fields)
    for index in (8, 10, 12):  # F8 = T1 offset, F10 = T2 offset, F12 = T3 offset
        fields[index] += delta

    header = bytearray(8 + HEADER_FIELDS * 4)
    header[0:8] = source.read_bytes()[0:8]
    for i, value in enumerate(fields):
        struct.pack_into("<I", header, 8 + i * 4, value & 0xFFFFFFFF)
    out = bytes(header) + struct.pack("<%dI" % len(body), *body)
    report = {
        "source": str(source),
        "match": match,
        "old_text": old_text,
        "new_text": new_text,
        "old_start_dword": start,
        "old_ndwords": old_nd,
        "new_ndwords": new_nd,
        "delta_dwords": delta,
        "shifted_string_operands": shifted,
        "old_fields": script.fields,
        "new_fields": tuple(fields),
        "old_bytes": len(source.read_bytes()),
        "new_bytes": len(out),
    }
    return out, report


def main() -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("--script", required=True, type=Path)
    ap.add_argument("--match", required=True, help="substring of the string to replace")
    ap.add_argument("--new-text", required=True)
    ap.add_argument("--out", required=True, type=Path)
    ap.add_argument("--tools", default=r"D:\Open-work\bots\frontend2\stage\tools")
    ap.add_argument("--encoding", default="gbk", help="layer encoding of the source script (loose files are GBK)")
    args = ap.parse_args()

    sys.path.insert(0, args.tools)
    import sys4load  # noqa: E402

    data, report = build(sys4load, args.script, args.match, args.new_text, args.encoding)
    args.out.parent.mkdir(parents=True, exist_ok=True)
    args.out.write_bytes(data)

    rewritten = load(sys4load, args.out)
    old = load(sys4load, args.script)
    report["rewritten_clean"] = not sys4load._check_invariants(rewritten)
    report["instruction_count_same"] = len(rewritten.instructions) == len(old.instructions)
    report["old_instruction_count"] = len(old.instructions)
    report["new_instruction_count"] = len(rewritten.instructions)
    rewritten_texts = []
    for start in rewritten.strings:
        try:
            rewritten_texts.append(operand_bytes(rewritten.dwords, start).decode(args.encoding))
        except UnicodeDecodeError:
            rewritten_texts.append("<undecodable>")
    report["new_text_decodes"] = any(report["new_text"] in text for text in rewritten_texts)
    old_texts = []
    for start in old.strings:
        try:
            old_texts.append(operand_bytes(old.dwords, start).decode(args.encoding))
        except UnicodeDecodeError:
            old_texts.append("<undecodable>")
    others = [text for text in old_texts if text != report["old_text"]]
    still = sum(1 for text in others if text in rewritten_texts)
    report["other_strings_still_decode"] = f"{still}/{len(others)}"
    print(f"wrote {args.out} ({len(data)} bytes)")
    for key, value in report.items():
        print(f"  {key} = {value}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
