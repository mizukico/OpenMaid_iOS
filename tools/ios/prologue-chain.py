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

    def decode(self, name: str):
        return self.decoded(name)

    def record(self, rid: int):
        return self.records[rid] if 0 <= rid < len(self.records) else None

    def magic(self, record) -> str:
        """First bytes of the resource, read through its archive (read-only)."""
        if record is None or record["archive_id"] >= 6:
            return ""
        archive = self.data / record["archive"]
        if not archive.is_file():
            return ""
        with archive.open("rb") as fh:
            fh.seek(record["offset"])
            return fh.read(12).hex(" ")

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


def magic_kind(magic_hex: str) -> str:
    raw = bytes.fromhex(magic_hex.replace(" ", "")) if magic_hex else b""
    if raw.startswith(b"ACGF"):
        return "image"
    if len(raw) >= 12 and int.from_bytes(raw[4:8], "little") in (1, 2) and int.from_bytes(raw[8:12], "little") == 0:
        return "image"
    if raw.startswith(b"OggS") or raw.startswith(b"RIFF"):
        return "audio"
    if raw.startswith(b"\x00\x00\x01\xba"):
        return "movie"
    if raw.startswith(b"BM"):
        return "image"
    return "unknown"


def resolve_script(chain: "Chain", name: str) -> dict:
    """Resolve the resource ids a script names, following the one global play-voice uses.

    Evidence for the rule: operands that address the catalog are packed ids, i.e. ``(pack << 24) | index`` into the
    SYS4INI record table (pack 0; S4AC mounts for high bytes 1..4). Verified on real ids: set-texture 43 -> SO020A.AGF,
    44 -> SO020B.AGF, 45 -> SO020C.AGF; play-sound-effect 38 -> SE002.WAV, 325 -> A0923.WAV; play-voice reads global
    261009, whose writes are 326/327/328 -> CHI0001/2/3.OGG. ``draw-texture``'s first operand is a runtime object
    handle (90000, 43000 are outside the catalog "and change per run"), so it is not resolved here.
    """
    script = chain.decoded(name)
    if script is None:
        return {"file": name, "items": [], "unresolved": [], "error": "script not readable"}
    # Writes per global, in instruction order: a play-voice reads its id from a global, and the same global is
    # written on several branches (the value, then a zero on the muted path). So the static answer is "every value
    # written before this instruction", not "the last one".
    writes: dict[int, list[tuple[int, int]]] = {}
    for ins in script.instructions:
        if ins.label.startswith("mov") and len(ins.args) >= 2 and ins.args[0][0] == 3 and ins.args[1][0] == 0:
            writes.setdefault(ins.args[0][1], []).append((ins.offset, ins.args[1][1]))

    def values_before(global_id: int, offset: int) -> list[int]:
        seen, out = set(), []
        for at, value in writes.get(global_id, []):
            if at < offset and value != 0 and value not in seen:
                seen.add(value)
                out.append(value)
        return out

    items, unresolved = [], []

    def add(kind_expected: str, rid: int, op: str, offset: int) -> None:
        record = chain.record(rid)
        if record is None:
            unresolved.append({"op": op, "instruction_offset": offset, "id": rid, "reason": "outside the catalog"})
            return
        magic = chain.magic(record)
        actual = magic_kind(magic)
        if any(e["id"] == rid and e["op"] == op for e in items):
            return
        items.append({
            "op": op,
            "instruction_offset": offset,
            "id": rid,
            "name": record["name"],
            "archive": record["archive"],
            "offset": record["offset"],
            "size": record["size"],
            "magic": magic,
            "kind": actual,
            "expected_kind": kind_expected,
            "kind_matches": actual == kind_expected,
        })

    for ins in script.instructions:
        args = ins.args
        if ins.label == "set-texture" and args:
            if args[0][0] == 0:
                add("image", args[0][1], "set-texture", ins.offset)
            elif args[0][0] == 3:
                for value in values_before(args[0][1], ins.offset):
                    add("image", value, "set-texture", ins.offset)
                if not values_before(args[0][1], ins.offset):
                    unresolved.append({"op": "set-texture", "instruction_offset": ins.offset, "id": None,
                                       "reason": f"global {args[0][1]} has no preceding mov"})
        elif ins.label == "play-sound-effect" and args and args[0][0] == 0:
            add("audio", args[0][1], "play-sound-effect", ins.offset)
        elif ins.label == "play-voice" and args and args[0][0] == 3:
            values = values_before(args[0][1], ins.offset)
            if not values:
                unresolved.append({"op": "play-voice", "instruction_offset": ins.offset, "id": None,
                                   "reason": f"global {args[0][1]} has no preceding mov"})
            for value in values:
                add("audio", value, "play-voice", ins.offset)

    by_kind: dict[str, int] = {}
    for entry in items:
        by_kind[entry["kind"]] = by_kind.get(entry["kind"], 0) + 1
    return {
        "file": name,
        "items": items,
        "unresolved": unresolved,
        "counts": by_kind,
        "all_kinds_match": all(e["kind_matches"] for e in items) if items else False,
    }


def main() -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("--data", required=True, type=Path)
    ap.add_argument("--tools", required=True, type=Path, help="tree with tools/sys4load.py + build/opcodes.json")
    ap.add_argument("--json", required=True, type=Path)
    ap.add_argument("--depth", type=int, default=2)
    ap.add_argument("--target", default="SC0000.BIN")
    ap.add_argument("--callers", default=None, help="scan every .BIN for call-script operands naming this resource")
    ap.add_argument("--resolve-script", default=None, help="resolve the image/audio ids a script names")
    ap.add_argument("--resolve-id", type=int, default=None, help="resolve one packed id and its magic")
    ap.add_argument("--global-writes", type=int, default=None,
                    help="scan every script for `mov (global) <- immediate` writes to this global")
    args = ap.parse_args()

    chain = Chain(args.data, args.tools)

    if args.resolve_script:
        print(json.dumps(resolve_script(chain, args.resolve_script), ensure_ascii=False, indent=2))
        return 0

    if args.resolve_id is not None:
        rid = args.resolve_id
        record = chain.record(rid)
        print(json.dumps({
            "id": rid,
            "pack": (rid >> 24) & 0xFF,
            "index": rid & 0xFFFFFF,
            "record": record,
            "magic": chain.magic(record) if record else "",
            "magic_kind": magic_kind(chain.magic(record)) if record else "",
        }, ensure_ascii=False, indent=2))
        return 0

    if args.global_writes is not None:
        gid = args.global_writes
        hits = []
        for record in chain.records:
            name = record["name"]
            if record["name"] == "@" or not name.upper().endswith(".BIN"):
                continue
            script = chain.decoded(name)
            if script is None:
                continue
            for ins in script.instructions:
                if not ins.label.startswith("mov") or len(ins.args) < 2:
                    continue
                if ins.args[0][0] == 3 and ins.args[0][1] == gid and ins.args[1][0] == 0:
                    value = ins.args[1][1]
                    target = chain.record(value)
                    hits.append({"script": name, "offset": ins.offset, "value": value,
                                 "name": target["name"] if target else None,
                                 "kind": resource_kind(target["name"]) if target else None})
        print(json.dumps({"global": gid, "writes": hits}, ensure_ascii=False, indent=2))
        print(f"writes to global {gid}: {len(hits)}")
        return 0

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

    # The prologue script's own resources: ids that address the catalog resolve to a name, an archive position and a
    # magic; those that do not (draw-texture's runtime object handles) stay in "unresolved" with the reason.
    resources = resolve_script(chain, args.target)
    report["target_resources"] = resources
    for entry in resources["items"]:
        report["nodes"].append({
            "name": entry["name"],
            "type": entry["kind"] if entry["kind"] != "unknown" else entry["expected_kind"],
            "group": "必需",
            "confidence": "high" if entry["kind_matches"] else "medium",
            "evidence": [f"{entry['op']} @0x{entry['instruction_offset']:X} id={entry['id']} "
                         f"-> {entry['archive']}:{entry['offset']}+{entry['size']} magic={entry['magic']}"],
            "archive": entry["archive"],
            "offset": entry["offset"],
            "size": entry["size"],
            "id": entry["id"],
            "magic": entry["magic"],
        })
    for entry in resources["unresolved"]:
        report["nodes"].append({
            "name": f"unresolved-id:{entry.get('id')}",
            "type": "unknown",
            "group": "未解析",
            "confidence": "low",
            "evidence": [f"{entry['op']} @0x{entry['instruction_offset']:X}: {entry['reason']}"],
        })

    # The summary counts the final node list, after the target's resources were appended.
    report["summary"] = {
        "scripts": sum(1 for n in report["nodes"] if n["type"] == "script"),
        "images": sum(1 for n in report["nodes"] if n["type"] == "image"),
        "audio": sum(1 for n in report["nodes"] if n["type"] == "audio"),
        "movies": sum(1 for n in report["nodes"] if n["type"] == "movie"),
        "required": sum(1 for n in report["nodes"] if n.get("group") == "必需"),
        "unresolved": sum(1 for n in report["nodes"] if n.get("group") == "未解析"),
        "dynamic_calls": len(dynamic),
    }

    args.json.parent.mkdir(parents=True, exist_ok=True)
    args.json.write_text(json.dumps(report, ensure_ascii=False, indent=2), encoding="utf-8")
    print(json.dumps(report["summary"], ensure_ascii=False))
    print(f"reachable({args.target})={report['target_reachable_statically']} -> {args.json}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
