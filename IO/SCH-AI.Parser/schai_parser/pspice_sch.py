from __future__ import annotations

import argparse
import json
import re
import sys
import traceback
from collections import defaultdict
from datetime import datetime, timezone
from pathlib import Path
from .electrical import POWER_RE, GROUND_RE, is_reference
from .pdf_geometry import Segment, SegmentIndex, point_distance

IC_REF_RE = re.compile(r"^(U|IC|SOC|MCU|DSP|FPGA|CPU|ASIC)", re.IGNORECASE)
NATURAL_RE = re.compile(r"(\d+)")

PART_RE = re.compile(r"^part\s+(\S+)\s+(\S+)\s+(-?\d+)\s+(-?\d+)\s+(\S+)")
PORT_RE = re.compile(r"^port\s+(\S+)\s+(\S+)\s+(-?\d+)\s+(-?\d+)\s+(\S+)")
WIRE_RE = re.compile(r"^w\s+(\S+)")
SEGMENT_RE = re.compile(r"^s\s+(-?\d+)\s+(-?\d+)\s+(-?\d+)\s+(-?\d+)\s+(\S+)")
JUNCTION_RE = re.compile(r"^j\s+(-?\d+)\s+(-?\d+)")
PIN_ATTACH_RE = re.compile(r"^\+ p (\S+) (.+)$")
WIRE_ATTACH_RE = re.compile(r"^\+ w (\S+)$")
SEG_ATTACH_RE = re.compile(r"^\+ s (\S+)$")
ATTR_RE = re.compile(r"([A-Za-z_][A-Za-z0-9_]*)=(.*)$")

PIN_TYPE_MAP = {
    0: "Unknown",
    1: "Input",
    2: "Output",
    3: "Bidirectional",
    4: "Passive",
    5: "TriState",
    6: "OpenCollector",
    7: "Power",
}


class UnionFind:
    def __init__(self) -> None:
        self.parent: dict[str, str] = {}
        self.rank: dict[str, int] = {}

    def add(self, value: str) -> None:
        if value not in self.parent:
            self.parent[value] = value
            self.rank[value] = 0

    def find(self, value: str) -> str:
        self.add(value)
        root = value
        while self.parent[root] != root:
            root = self.parent[root]
        while self.parent[value] != value:
            parent = self.parent[value]
            self.parent[value] = root
            value = parent
        return root

    def union(self, left: str, right: str) -> None:
        left_root = self.find(left)
        right_root = self.find(right)
        if left_root != right_root:
            if self.rank[left_root] < self.rank[right_root]:
                left_root, right_root = right_root, left_root
            self.parent[right_root] = left_root
            if self.rank[left_root] == self.rank[right_root]:
                self.rank[left_root] += 1


def natural_key(value: str) -> list[object]:
    parts = NATURAL_RE.split(value or "")
    return [int(part) if part.isdigit() else part.lower() for part in parts]


def sanitize(value: str) -> str:
    cleaned = re.sub(r"[^A-Za-z0-9_]+", "_", value or "").strip("_")
    return cleaned or "NET"


def split_sections(lines: list[str]) -> dict[str, list[str]]:
    sections: dict[str, list[str]] = defaultdict(list)
    current: str | None = None
    for raw in lines:
        line = raw.rstrip("\r\n")
        if line.startswith("@"):
            current = line.strip().lower()
            continue
        if current is not None:
            sections[current].append(line)
    return sections


def parse_parts(lines: list[str]) -> list[dict]:
    parts: list[dict] = []
    current: dict | None = None
    for raw in lines:
        line = raw.strip()
        part_match = PART_RE.match(line)
        if part_match:
            if current is not None:
                parts.append(current)
            current = {
                "id": part_match.group(1),
                "name": part_match.group(2),
                "x": int(part_match.group(3)),
                "y": int(part_match.group(4)),
                "orient": part_match.group(5),
                "attrs": {},
            }
            continue

        if current is not None and line.startswith("a "):
            attr_match = ATTR_RE.search(line)
            if attr_match:
                current["attrs"][attr_match.group(1)] = attr_match.group(2)

    if current is not None:
        parts.append(current)
    return parts


def parse_ports(lines: list[str]) -> dict[str, dict]:
    ports: dict[str, dict] = {}
    current: dict | None = None
    for raw in lines:
        line = raw.strip()
        port_match = PORT_RE.match(line)
        if port_match:
            current = {
                "id": port_match.group(1),
                "type": port_match.group(2),
                "x": int(port_match.group(3)),
                "y": int(port_match.group(4)),
                "orient": port_match.group(5),
                "label": "",
            }
            ports[current["id"]] = current
            continue

        if current is not None and line.startswith("a "):
            attr_match = ATTR_RE.search(line)
            if attr_match and attr_match.group(1) == "LABEL":
                current["label"] = attr_match.group(2)

    return ports


def parse_connections(lines: list[str]) -> tuple[list[tuple[str, int, int, int, int, str]], dict[str, str]]:
    segments: list[tuple[str, int, int, int, int, str]] = []
    segment_to_wire: dict[str, str] = {}
    current_wire = ""
    for raw in lines:
        line = raw.strip()
        wire_match = WIRE_RE.match(line)
        if wire_match:
            current_wire = wire_match.group(1)
            continue

        segment_match = SEGMENT_RE.match(line)
        if segment_match and current_wire:
            x1 = int(segment_match.group(1))
            y1 = int(segment_match.group(2))
            x2 = int(segment_match.group(3))
            y2 = int(segment_match.group(4))
            segment_id = segment_match.group(5)
            segments.append((current_wire, x1, y1, x2, y2, segment_id))
            segment_to_wire[segment_id] = current_wire

    return segments, segment_to_wire


def parse_junctions(lines: list[str]) -> list[dict]:
    junctions: list[dict] = []
    current: dict | None = None
    for raw in lines:
        line = raw.strip()
        junction_match = JUNCTION_RE.match(line)
        if junction_match:
            if current is not None:
                junctions.append(current)
            current = {
                "x": int(junction_match.group(1)),
                "y": int(junction_match.group(2)),
                "pins": [],
                "wires": [],
                "segments": [],
            }
            continue

        if current is None:
            continue

        pin_match = PIN_ATTACH_RE.match(line)
        if pin_match:
            current["pins"].append((pin_match.group(1), pin_match.group(2).strip()))
            continue

        wire_match = WIRE_ATTACH_RE.match(line)
        if wire_match:
            current["wires"].append(wire_match.group(1))
            continue

        seg_match = SEG_ATTACH_RE.match(line)
        if seg_match:
            current["segments"].append(seg_match.group(1))

    if current is not None:
        junctions.append(current)
    return junctions


def parse_sch(input_path: Path, output_dir: Path, name: str | None = None) -> dict:
    data = input_path.read_bytes()
    if len(data) > 64 * 1024 * 1024 or b"\x00" in data:
        raise ValueError("PSpice 输入不是可接受的文本文件（最大 64MiB）。")
    text = ""
    for encoding in ("utf-8-sig", "gb18030", "cp1252"):
        try:
            text = data.decode(encoding)
            break
        except UnicodeDecodeError:
            continue
    lines = text.splitlines()
    if not lines or not re.match(r"^\*version\s+\d", lines[0], re.I):
        raise ValueError("不是受支持的 PSpice .sch：缺少 *version 文件头。")
    sections = split_sections(lines)

    parts = parse_parts(sections.get("@parts", []))
    ports = parse_ports(sections.get("@ports", []))
    segments, segment_to_wire = parse_connections(sections.get("@conn", []))
    junctions = parse_junctions(sections.get("@junction", []))

    page_name = input_path.stem
    union_find = UnionFind()
    pin_nodes: dict[tuple[str, str], str] = {}
    part_by_id = {part["id"]: part for part in parts}
    if len(part_by_id) != len(parts):
        raise ValueError("PSpice part ID 重复，不能安全关联引脚。")
    pin_names_by_part = defaultdict(set)
    for junction in junctions:
        for part_id, pin_name in junction["pins"]:
            pin_names_by_part[part_id].add(pin_name)

    for part in parts:
        if part["name"].lower() == "titleblk":
            continue
        ref_des = part["attrs"].get("REFDES") or part["attrs"].get("PKGREF")
        if not ref_des:
            continue
        part["ref_des"] = ref_des

        for pin_name in pin_names_by_part[part["id"]]:
            node = f"p:{part['id']}:{pin_name}"
            pin_nodes[(part["id"], pin_name)] = node
            union_find.add(node)

    for wire_id, x1, y1, x2, y2, _segment_id in segments:
        wire_node = f"w:{wire_id}"
        point_a = f"pt:{x1}:{y1}"
        point_b = f"pt:{x2}:{y2}"
        union_find.union(wire_node, point_a)
        union_find.union(wire_node, point_b)
        union_find.union(point_a, point_b)
    geometry = [Segment((x1, y1), (x2, y2)) for _, x1, y1, x2, y2, _ in segments]
    geometry_index = SegmentIndex(geometry)
    checks = 0
    def attach_point(x, y):
        nonlocal checks
        point = (x, y)
        for index in geometry_index.nearby(point, 0):
            checks += 1
            if checks > 2_000_000: raise ValueError('PSpice 几何查询预算超限。')
            if point_distance(point, geometry[index]) < 1e-8:
                union_find.union(f'pt:{x}:{y}', f'w:{segments[index][0]}')
    for _, x1, y1, x2, y2, _ in segments:
        attach_point(x1, y1); attach_point(x2, y2)

    for port_id, port in ports.items():
        port_node = f"port:{port_id}"
        point_node = f"pt:{port['x']}:{port['y']}"
        attach_point(port['x'], port['y'])
        union_find.union(port_node, point_node)
        if port["label"]:
            union_find.union(port_node, f"label:{port['label']}")

    for index, junction in enumerate(junctions):
        point_node = f"pt:{junction['x']}:{junction['y']}"
        union_find.add(point_node)
        attach_point(junction['x'], junction['y'])

        for part_id, pin_name in junction["pins"]:
            part = part_by_id.get(part_id)
            if part is None or not part.get("ref_des"):
                continue
            pin_node = f"p:{part_id}:{pin_name}"
            pin_nodes.setdefault((part_id, pin_name), pin_node)
            union_find.union(point_node, pin_node)

        for wire_id in junction["wires"]:
            union_find.union(point_node, f"w:{wire_id}")

        for segment_id in junction["segments"]:
            if segment_id in ports:
                union_find.union(point_node, f"port:{segment_id}")
            elif segment_id in segment_to_wire:
                union_find.union(point_node, f"w:{segment_to_wire[segment_id]}")
            else:
                union_find.union(point_node, f"s:{segment_id}")

    groups: dict[str, dict] = defaultdict(lambda: {"pins": [], "wires": set(), "labels": set()})
    for node in list(union_find.parent):
        root = union_find.find(node)
        if node.startswith("p:"):
            groups[root]["pins"].append(node)
        elif node.startswith("w:"):
            groups[root]["wires"].add(node[2:])
        elif node.startswith("label:"):
            groups[root]["labels"].add(node[6:])

    net_key_by_root: dict[str, str] = {}
    net_display_by_root: dict[str, str] = {}
    net_key_by_pin: dict[tuple[str, str], str] = {}
    net_name_by_pin: dict[tuple[str, str], str] = {}
    used_net_keys: set[str] = set()
    nets: list[dict] = []

    for root, group in groups.items():
        if not group["pins"]:
            continue
        # An isolated symbol pin is not a connected net merely because it has a node.
        if len(group['pins']) == 1 and not group['wires'] and not group['labels']:
            continue
        if len(group['labels']) > 1:
            raise ValueError('同一 PSpice 网络存在冲突网名: ' + ', '.join(sorted(group['labels'])))

        labels = sorted(group["labels"], key=natural_key)
        if labels:
            display_name = labels[0]
        elif group["wires"]:
            display_name = "net_" + sorted(group["wires"], key=natural_key)[0]
        else:
            display_name = "net_" + sanitize(group["pins"][0])

        base_key = "NET_" + sanitize(display_name)
        net_key = base_key
        suffix = 2
        while net_key in used_net_keys:
            net_key = f"{base_key}_{suffix}"
            suffix += 1
        used_net_keys.add(net_key)

        net_key_by_root[root] = net_key
        net_display_by_root[root] = display_name

        members: list[dict] = []
        for pin_node in sorted(group["pins"], key=natural_key):
            _, part_id, pin_name = pin_node.split(":", 2)
            part = part_by_id.get(part_id)
            if part is None or not part.get("ref_des"):
                continue
            net_key_by_pin[(part_id, pin_name)] = net_key
            net_name_by_pin[(part_id, pin_name)] = display_name
            pin_type_code = 7 if (POWER_RE.search(pin_name or "") or GROUND_RE.search(pin_name or "")) else 4
            members.append(
                {
                    "componentKey": f"{page_name}|{part['ref_des']}|{part['ref_des']}",
                    "sourcePartId": part_id,
                    "refDes": part["ref_des"],
                    "pinNumber": pin_name,
                    "pinName": pin_name,
                    "pinTypeCode": pin_type_code,
                    "pinType": f"TYPE_{pin_type_code}",
                    "isNoConnect": False,
                    "page": page_name,
                }
            )

        if not members:
            continue

        member_power = any(POWER_RE.search(member["pinName"] or "") for member in members)
        member_ground = any(GROUND_RE.search(member["pinName"] or "") for member in members)
        ground = bool(GROUND_RE.search(display_name)) or member_ground
        power = (bool(POWER_RE.search(display_name)) or member_power) and not ground
        nets.append(
            {
                "netKey": net_key,
                "sourceNetId": 0,
                "name": display_name,
                "netName": display_name,
                "displayName": display_name,
                "page": page_name,
                "aliases": [] if display_name.startswith("net_") else [display_name],
                "isPower": power,
                "isGround": ground,
                "pinCount": len(members),
                "members": members,
            }
        )

    used_component_keys: set[str] = set()
    components: list[dict] = []
    pins: list[dict] = []
    component_key_by_part_id: dict[str, str] = {}

    for part in parts:
        if part["name"].lower() == "titleblk":
            continue
        ref_des = part.get("ref_des")
        if not ref_des:
            continue

        base_key = f"{page_name}|{ref_des}|{ref_des}"
        component_key = base_key
        suffix = 2
        while component_key in used_component_keys:
            component_key = f"{base_key}#{suffix}"
            suffix += 1
        used_component_keys.add(component_key)
        component_key_by_part_id[part["id"]] = component_key

        part_pins = sorted(pin_names_by_part[part["id"]], key=natural_key)
        attributes = part["attrs"]
        part_type = attributes.get("PART") or part["name"]
        footprint = attributes.get("PKGTYPE", "")
        value = attributes.get("VALUE") or attributes.get("DC") or attributes.get("AC") or part["name"]
        is_ic = bool(IC_REF_RE.search(ref_des))
        rotation = {"h": 0, "v": 90, "d": 180}.get(part["orient"].lower(), 0)

        components.append(
            {
                "componentKey": component_key,
                "refDes": ref_des,
                "value": value,
                "partNumber": "",
                "footprint": footprint,
                "description": part["name"],
                "partType": part_type,
                "sourceLibrary": "PSpice",
                "sourcePart": part["name"],
                "page": page_name,
                "occurrencePath": ref_des,
                "pinCount": len(part_pins),
                "isIc": is_ic,
                "locationX": part["x"],
                "locationY": part["y"],
                "rotation": rotation,
                "mirrored": False,
                "properties": {key: value for key, value in attributes.items()},
            }
        )

        for pin_index, pin_name in enumerate(part_pins):
            pin_type_code = 7 if (POWER_RE.search(pin_name or "") or GROUND_RE.search(pin_name or "")) else 4 if not is_ic else 0
            net_key = net_key_by_pin.get((part["id"], pin_name), "")
            net_name = net_name_by_pin.get((part["id"], pin_name), "")
            pins.append(
                {
                    "pinKey": f"{component_key}|{pin_name}|{pin_name}|{pin_index}",
                    "componentKey": component_key,
                    "refDes": ref_des,
                    "page": page_name,
                    "pinIndex": pin_index,
                    "pinNumber": pin_name,
                    "pinName": pin_name,
                    "pinTypeCode": pin_type_code,
                    "pinType": f"TYPE_{pin_type_code}",
                    "netKey": net_key,
                    "netName": net_name,
                    "isNoConnect": False,
                }
            )

    for net in nets:
        for member in net["members"]:
            member["componentKey"] = component_key_by_part_id[member.pop("sourcePartId")]

    pages = [
        {
            "pageKey": page_name,
            "name": page_name,
            "number": 1,
            "partCount": len(components),
            "wireCount": len({segment[0] for segment in segments}),
            "netCount": len(nets),
        }
    ]

    summary = {
        "pageCount": 1,
        "componentCount": len(components),
        "pinCount": len(pins),
        "netCount": len(nets),
    }

    output_dir.mkdir(parents=True, exist_ok=True)
    design_payload = {
        "schemaVersion": "sch-data/raw/1.0",
        "name": name or page_name,
        "sourceFile": str(input_path),
        "cadenceVersion": "PSpice .sch",
        "generatedAt": datetime.now(timezone.utc).isoformat(),
        **summary,
    }
    write_json(output_dir / "design.json", design_payload)
    write_json(output_dir / "summary.json", summary)
    write_jsonl(output_dir / "pages.jsonl", pages)
    write_jsonl(output_dir / "components.jsonl", components)
    write_jsonl(output_dir / "pins.jsonl", pins)
    write_jsonl(output_dir / "nets.jsonl", nets)
    write_jsonl(output_dir / "errors.jsonl", [{'kind': 'pin-coverage', 'severity': 'Low',
        'message': 'PSpice 未提供完整符号库：仅提取声明的引脚；未声明引脚不能证明已连接。'}])

    return {
        "name": design_payload["name"],
        "pageCount": 1,
        "componentCount": len(components),
        "pinCount": len(pins),
        "netCount": len(nets),
    }


def write_json(path: Path, payload: dict) -> None:
    path.write_text(json.dumps(payload, ensure_ascii=False), encoding="utf-8")


def write_jsonl(path: Path, rows: list[dict]) -> None:
    content = "\n".join(json.dumps(row, ensure_ascii=False) for row in rows)
    if content:
        content += "\n"
    path.write_text(content, encoding="utf-8")


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(
        prog="schai-pspice-sch",
        description="Extract components, pins and nets from a PSpice .sch schematic.",
    )
    parser.add_argument("--input", required=True)
    parser.add_argument("--out", required=True)
    parser.add_argument("--name", default=None)
    args = parser.parse_args(argv)

    try:
        summary = parse_sch(Path(args.input).resolve(), Path(args.out).resolve(), args.name)
        print(json.dumps(summary, ensure_ascii=False))
        return 0
    except Exception as exc:
        print(f"PSpice .sch parser failed: {exc}", file=sys.stderr)
        traceback.print_exc()
        return 1


if __name__ == "__main__":
    sys.exit(main())
