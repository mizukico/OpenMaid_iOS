r"""Derive the prologue resource chain statically from the SYS4 scripts (no engine, no exe, data read-only).

Facts this rests on
-------------------
* ``call-script <id>`` (op 0x03) takes a raw index into the SYS4INI record table **including ``@`` placeholders**
  (21,501 records; 21,349 named). Verified against real ids: 21254 -> INIT2.BIN, 21255 -> LOGO.BIN,
  21155 -> INITCONFIG.BIN, all of which are scripts.
* Instruction decoding uses the upstream loader/opcode table (``tools/sys4load.py`` + ``build/opcodes.json``), whose
  own invariant check reports SYSTEM4.BIN as CLEAN.
* A script is read loose-first (the layer the engine loads), otherwise as its archive slice. Read-only.
* Anything not proven by a static immediate operand is marked "依据不足" with the reason; nothing is guessed into
  "必需".

Usage:
  py -3 tools/ios/prologue-chain.py --data F:\download\CKDDM ^
      --tools D:\Open-work\bots\frontend2\stage --json internal/docs/ios/prologue-chain.json [--depth 2]
  py -3 tools/ios/prologue-chain.py ... --callers SC0000.BIN
"""

from __future__ import annotations

import argparse
import json
import struct
import sys
from pathlib import Path

DATA_OFFSETS = {b"S4AC": 0x114, b"S4IC": 0x134, b"S3IC": 0x134, b"S3IN": 0x12C}
FRAME_SIZE = 0x1000
FRAME_INIT_POS = 0xFEE
ARC_NAME_LEN = 256
FILE_ENTRY_LEN = 80
CALL_SCRIPT = 0x03


def lzss_decompress(src: bytes) -> bytes:
    frame = bytearray(FRAME_SIZE)
    fpos = FRAME_INIT_POS
    out = bytearray()
    i, n = 0, len(src)
    while i < n:
        ctl = src[i]
        i += 1
        for bit in (1, 2, 4, 8, 0x10, 0x20, 0x40, 0x80):
            if ctl & bit:
                if i >= n:
                    return bytes(out)
                b = src[i]
                i += 1
                out.append(b)
                frame[fpos] = b
                fpos = (fpos + 1) & 0xFFF
            else:
                if i + 1 >= n:
                    return bytes(out)
                lo, hi = src[i], src[i + 1]
                i += 2
                off = ((hi & 0xF0) << 4) | lo
                for _ in range(3 + (hi & 0x0F)):
                    b = frame[off & 0xFFF]
                    off += 1
                    out.append(b)
                    frame[fpos] = b
                    fpos = (fpos + 1) & 0xFFF
    return bytes(out)


def read_catalog(path: Path):
    raw = path.read_bytes()
    key = raw[:4]
    if key not in DATA_OFFSETS:
        raise ValueError(f"not a catalog: {path}")
    at = DATA_OFFSETS[key]
    (packed,) = struct.unpack_from("<I", raw, at)
    blob = lzss_decompress(raw[at + 4 : at + 4 + packed])
    (arc_count,) = struct.unpack_from("<I", blob, 0)
    arcs = []
    p = 4
    for _ in range(arc_count):
        arcs.append(blob[p : p + ARC_NAME_LEN].split(b"\x00", 1)[0].decode("latin-1"))
        p += ARC_NAME_LEN
    (file_count,) = struct.unpack_from("<I", blob, p)
    p += 4
    records = []
    for _ in range(file_count):
        name = blob[p : p + 64].split(b"\x00", 1)[0].decode("latin-1")
        arc_id, number, offset, size = struct.unpack_from("<4I", blob, p + 64)
        p += FILE_ENTRY_LEN
        records.append({"name": name, "archive": arcs[arc_id] if arc_id < len(arcs) else "?",
                        "archive_id": arc_id, "number": number, "offset": offset, "size": size})
    return records


def resource_kind(name: str) -> str:
    upper = name.upper()
    if upper.endswith(".BIN"):
        return "script"
    if upper.endswith(".AGF"):
        return "image"
    if upper.endswith((".OGG", ".WAV")):
        return "audio"
    if upper.endswith((".MPG", ".MPEG")):
        return "movie"
    return "other"


class Chain:
    def __init__(self, data: Path, tools: Path):
        sys.path.insert(0, str(tools / "tools"))
        import sys4load  # noqa: E402  (upstream loader + opcode table)

        self.sys4load = sys4load
        self.data = data
        self.records = read_catalog(data / "SYS4INI.BIN")
        self.by_name = {r["name"].upper(): r for r in self.records if r["name"] != "@"}
        self.loose = {p.name.upper() for p in data.iterdir() if p.is_file()}

    def read_script(self, name: str) -> bytes | None:
        upper = name.upper()
        loose = self.data / upper
        if upper in self.loose and loose.is_file():
            return loose.read_bytes()
        record = self.by_name.get(upper)
        if record is None or record["archive_id"] >= 6:
            return None
        archive = self.data / record["archive"]
        if not archive.is_file():
            return None
        with archive.open("rb") as fh:  # read-only
            fh.seek(record["offset"])
            return fh.read(record["size"])

    def decoded(self, name: str):
        body = self.read_script(name)
        if body is None:
            return None
        try:
            script = self.sys4load.load_bytes(body, name)
            self.sys4load.decode_code(script)
            return script
        except Exception:
            return None

    def calls(self, name: str) -> tuple[list[str], list[dict]]:
        resolved, dynamic = [], []
        script = self.decoded(name)
        if script is None:
            return resolved, dynamic
        for ins in script.instructions:
            if ins.opcode != CALL_SCRIPT or not ins.args:
                continue
            atype, aval = ins.args[0]
            if atype == 0 and 0 <= aval < len(self.records) and self.records[aval]["name"] != "@":
                target = self.records[aval]["name"]
                if target.upper().endswith(".BIN"):
                    resolved.append(target)
                else:
                    dynamic.append({"from": name, "id": aval, "name": target,
                                    "kind": "id-points-at-non-script", "offset": ins.offset})
            else:
                dynamic.append({"from": name, "id": aval, "name": None,
                                "kind": f"operand-type-{atype}", "offset": ins.offset})
        return resolved, dynamic

    def strings(self, name: str) -> list[str]:
        """Inline string operands decoded **by layer**: loose files are GBK, archive copies are CP932."""
        script = self.decoded(name)
        if script is None:
            return []
        loose = name.upper() in self.loose
        encoding = "gbk" if loose else "cp932"
        out = []
        for ins in script.instructions:
            for atype, aval in ins.args:
                if atype != 2 or not (0 <= aval < script.nbody):
                    continue
                raw = bytearray()
                j = aval
                while j < script.nbody:
                    x = script.dwords[j] ^ 0xFFFFFFFF
                    raw += struct.pack("<I", x)
                    if 0 in raw[-4:]:
                        break
                    j += 1
                if b"\x00" in raw:
                    raw = raw[: raw.index(0)]
                if not raw:
                    continue
                try:
                    out.append(raw.decode(encoding))
                except UnicodeDecodeError:
                    out.append(raw.decode(encoding, "replace"))
        return out

    def node(self, name: str, kind: str, group: str, evidence: list[str], confidence: str) -> dict:
        record = self.by_name.get(name.upper())
        node = {"name": name, "type": kind, "group": group, "confidence": confidence, "evidence": evidence}
        if record:
            node.update({"archive": record["archive"], "offset": record["offset"], "size": record["size"],
                         "archive_id": record["archive_id"], "file_number": record["number"]})
        else:
            node.update({"archive": None, "offset": None, "size": None,
                         "note": "not in the SYS4INI index"})
        return node

    def callers(self, target: str, only_scripts: bool = True) -> list[dict]:
        target_ids = {i for i, r in enumerate(self.records) if r["name"].upper() == target.upper()}
        hits = []
        for record in self.records:
            name = record["name"]
            if record["name"] == "@" or not name.upper().endswith(".BIN"):
                continue
            script = self.decoded(name)
            if script is None:
                continue
            for ins in script.instructions:
                if only_scripts and ins.opcode != CALL_SCRIPT:
                    continue
                for index, (atype, aval) in enumerate(ins.args):
                    if atype == 0 and aval in target_ids:
                        hits.append({"from": name, "offset": ins.offset, "op": ins.label,
                                     "arg": index, "id": aval})
        return hits


def main() -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("--data", required=True, type=Path)
    ap.add_argument("--tools", required=True, type=Path, help="tree with tools/sys4load.py + build/opcodes.json")
    ap.add_argument("--json", required=True, type=Path)
    ap.add_argument("--depth", type=int, default=2)
    ap.add_argument("--target", default="SC0000.BIN")
    ap.add_argument("--callers", default=None, help="scan every .BIN for call-script operands naming this resource")
    args = ap.parse_args()

    chain = Chain(args.data, args.tools)

    if args.callers:
        hits = chain.callers(args.callers)
        print(json.dumps({"target": args.callers, "call_site_hits": hits}, ensure_ascii=False, indent=2))
        print(f"call-script call sites into {args.callers}: {len(hits)}")
        return 0

    nodes: dict[str, dict] = {}
    edges: list[dict] = []
    dynamic: list[dict] = []
    queue = [("SYSTEM4.BIN", 0)]
    seen: set[str] = set()
    while queue:
        name, depth = queue.pop(0)
        if name.upper() in seen or depth > args.depth:
            continue
        seen.add(name.upper())
        nodes[name] = chain.node(name, "script", "必需" if depth == 0 else "候选",
                                 [f"depth {depth} from SYSTEM4.BIN"],
                                 "high" if depth == 0 else "medium")
        resolved, dyn = chain.calls(name)
        for target in resolved:
            edges.append({"from": name, "to": target, "op": "call-script"})
            if target.upper() not in seen:
                queue.append((target, depth + 1))
        dynamic.extend(dyn)
        for text in chain.strings(name):
            kind = resource_kind(text)
            if kind in ("script", "other"):
                continue
            key = f"{kind}:{text}"
            if key in nodes:
                continue
            record = chain.by_name.get(text.upper())
            nodes[key] = {
                "name": text, "type": kind, "group": "依据不足", "confidence": "low",
                "evidence": [f"string operand of {name}"],
                "archive": record["archive"] if record else None,
                "offset": record["offset"] if record else None,
                "size": record["size"] if record else None,
            }

    report = {
        "data": str(args.data),
        "entry": "SYSTEM4.BIN",
        "target": args.target,
        "target_reachable_statically": args.target.upper() in seen,        "method": {
            "call": "call-script (op 0x03), operand type 0 = immediate index into the SYS4INI record table "
                    "including `@` placeholders (21,501 records)",
            "resources": "string operands of the traversed scripts, classified by extension",
            "caveat": "control flow is not evaluated: a call inside a branch is a candidate, not a made call",
        },
        "nodes": list(nodes.values()),
        "edges": edges,
        "dynamic_calls": dynamic,
        "summary": {
            "scripts": sum(1 for n in nodes.values() if n["type"] == "script"),
            "images": sum(1 for n in nodes.values() if n["type"] == "image"),
            "audio": sum(1 for n in nodes.values() if n["type"] == "audio"),
            "movies": sum(1 for n in nodes.values() if n["type"] == "movie"),
            "dynamic_calls": len(dynamic),
        },
    }
    target_record = chain.by_name.get(args.target.upper())
    target_id = next((i for i, r in enumerate(chain.records) if r["name"].upper() == args.target.upper()), None)
    target_script = chain.decoded(args.target)
    target_calls = chain.calls(args.target)[0]
    target_texts = [t for t in chain.strings(args.target) if any("\u4e00" <= c <= "\u9fff" for c in t)]
    report["target_info"] = {
        "id": target_id,
        "in_index": target_record is not None,
        "loose": args.target.upper() in chain.loose,
        "call_sites_into_target": len(chain.callers(args.target)),
        "own_call_targets": target_calls,
        "decoded": target_script is not None,
        "cjk_text_operands": len(target_texts),
        "sample_texts": target_texts[:5],
    }
    if args.target.upper() not in seen and target_record is not None:
        report["nodes"].append(chain.node(args.target, "script", "依据不足",
                                          ["no static call-script operand names it; the call is dynamic"],
                                          "high"))

    args.json.parent.mkdir(parents=True, exist_ok=True)
    args.json.write_text(json.dumps(report, ensure_ascii=False, indent=2), encoding="utf-8")
    print(json.dumps(report["summary"], ensure_ascii=False))
    print(f"reachable({args.target})={report['target_reachable_statically']} -> {args.json}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
