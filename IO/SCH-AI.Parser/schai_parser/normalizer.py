from __future__ import annotations

import json
import re
from collections import defaultdict
from datetime import datetime, timezone
from pathlib import Path
from typing import Any
from .electrical import is_power_name, is_ground_name, POWER_RE, GROUND_RE

from .models import (
    ComponentModel,
    DesignModel,
    DesignSummary,
    NetMemberModel,
    NetModel,
    PageModel,
    PinModel,
    SchematicAnnotation,
)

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

IC_REF_RE = re.compile(r"^(U|IC|SOC|MCU|DSP|FPGA|CPU|ASIC)", re.IGNORECASE)
NATURAL_RE = re.compile(r"(\d+)")


def read_json(path: Path) -> dict[str, Any]:
    if not path.exists():
        return {}
    return json.loads(path.read_text(encoding="utf-8-sig"))


def read_jsonl(path: Path) -> list[dict[str, Any]]:
    if not path.exists():
        return []
    items: list[dict[str, Any]] = []
    with path.open("r", encoding="utf-8-sig") as handle:
        for line_number, line in enumerate(handle, 1):
            line = line.strip()
            if line:
                try:
                    items.append(json.loads(line))
                except json.JSONDecodeError as exc:
                    raise ValueError(f"{path.name}: line {line_number}: {exc.msg}") from exc
    return items


def pin_type_name(code: int) -> str:
    return PIN_TYPE_MAP.get(code, f"Code_{code}")


def raw_bool(value):
    if value in (True, False) and isinstance(value, bool): return value
    if isinstance(value, int) and value in (0, 1): return bool(value)
    if isinstance(value, str) and value.lower() in ('true', 'false', '0', '1'):
        return value.lower() in ('true', '1')
    if value is None: return False
    raise ValueError(f"invalid raw boolean: {value!r}")


def is_ic_ref(ref_des: str, pin_count: int, raw_is_ic: bool) -> bool:
    return raw_is_ic or (pin_count >= 8 and bool(IC_REF_RE.search(ref_des or "")))


def natural_key(value: str) -> list[Any]:
    parts = NATURAL_RE.split(value or "")
    return [int(part) if part.isdigit() else part.lower() for part in parts]


def unique_id(base: str, used: set[str]) -> str:
    candidate = base
    index = 2
    while candidate in used:
        candidate = f"{base}#{index}"
        index += 1
    used.add(candidate)
    return candidate


def normalize(
    raw_dir: Path,
    out_dir: Path,
    design_id: str,
    source_hash: str = "",
    source_file: str | None = None,
    name: str | None = None,
) -> DesignModel:
    raw_design = read_json(raw_dir / "design.json")
    if raw_design.get("schemaVersion", "sch-data/raw/1.0") != "sch-data/raw/1.0":
        raise ValueError("unsupported raw schemaVersion")
    raw_pages = read_jsonl(raw_dir / "pages.jsonl")
    raw_components = read_jsonl(raw_dir / "components.jsonl")
    raw_pins = read_jsonl(raw_dir / "pins.jsonl")
    raw_nets = read_jsonl(raw_dir / "nets.jsonl")
    extraction_errors = read_jsonl(raw_dir / "errors.jsonl")
    if any(e.get('kind') in ('fatal', 'pin', 'net', 'net-member') or e.get('severity') in ('High', 'Critical') for e in extraction_errors):
        raise ValueError("提取不完整（致命错误）: " + str(extraction_errors))

    out_dir.mkdir(parents=True, exist_ok=True)

    component_id_by_key: dict[str, str] = {}
    used_component_ids: set[str] = set()
    components: list[ComponentModel] = []

    for raw in raw_components:
        component_key = str(raw.get("componentKey") or "")
        if not component_key or component_key in component_id_by_key:
            raise ValueError("empty/duplicate componentKey; cannot safely associate pins")
        page = str(raw.get("page") or "")
        ref_des = str(raw.get("refDes") or "")
        pin_count = int(raw.get("pinCount") or 0)
        base_id = f"{design_id}:{page}:{ref_des or component_key}"
        component_id = unique_id(base_id, used_component_ids)
        component_id_by_key[component_key] = component_id

        properties = {
            str(key): str(value)
            for key, value in (raw.get("properties") or {}).items()
        }
        part_number = str(raw.get("partNumber") or "")
        if not part_number:
            part_number = (
                properties.get("Part Number")
                or properties.get("MPN")
                or properties.get("IPN")
                or ""
            )

        components.append(
            ComponentModel(
                id=component_id,
                ref_des=ref_des,
                value=str(raw.get("value") or ""),
                part_number=part_number,
                footprint=str(raw.get("footprint") or ""),
                description=str(raw.get("description") or ""),
                part_type=str(raw.get("partType") or ""),
                source_library=str(raw.get("sourceLibrary") or ""),
                source_part=str(raw.get("sourcePart") or ""),
                page=page,
                occurrence_path=str(raw.get("occurrencePath") or ""),
                pin_count=pin_count,
                is_ic=is_ic_ref(ref_des, pin_count, raw_bool(raw.get("isIc"))),
                location_x=int(raw.get("locationX") or 0),
                location_y=int(raw.get("locationY") or 0),
                rotation=int(raw.get("rotation") or 0),
                is_mirrored=raw_bool(raw.get("mirrored")),
                properties=properties,
            )
        )

    component_by_id = {component.id: component for component in components}

    net_id_by_key: dict[str, str] = {}
    used_net_ids: set[str] = set()
    nets: list[NetModel] = []

    for raw in raw_nets:
        net_key = str(raw.get("netKey") or "")
        if not net_key or net_key in net_id_by_key:
            raise ValueError("empty/duplicate netKey; cannot safely associate pins")
        page = str(raw.get("page") or "")
        display_name = str(
            raw.get("displayName")
            or raw.get("netName")
            or raw.get("name")
            or net_key
        )
        base_name = display_name if not display_name.startswith("net_") else net_key
        base_id = f"{design_id}:NET:{page}:{base_name}"
        net_id = unique_id(base_id, used_net_ids)
        net_id_by_key[net_key] = net_id

        ground = is_ground_name(display_name)
        power = is_power_name(display_name) and not ground
        if not display_name or display_name.startswith('net_'):
            ground = raw_bool(raw.get('isGround'))
            power = raw_bool(raw.get('isPower')) and not ground

        members: list[NetMemberModel] = []
        for member_raw in raw.get("members") or []:
            component_key = str(member_raw.get("componentKey") or "")
            component_id = component_id_by_key.get(component_key, "")
            if not component_id: raise ValueError("unknown componentKey in net member: " + component_key)
            component = component_by_id.get(component_id)
            pin_number = str(member_raw.get("pinNumber") or "")
            pin_name = str(member_raw.get("pinName") or "")
            pin_type_code = int(member_raw.get("pinTypeCode") or 0)
            members.append(
                NetMemberModel(
                    component_id=component_id,
                    ref_des=str(member_raw.get("refDes") or (component.ref_des if component else "")),
                    pin_id="",
                    pin_number=pin_number,
                    pin_name=pin_name,
                    pin_type=pin_type_name(pin_type_code),
                    page=str(member_raw.get("page") or page),
                )
            )

        nets.append(
            NetModel(
                id=net_id,
                name=str(raw.get("name") or ""),
                display_name=display_name,
                page=page,
                pages=[str(p) for p in raw.get('pages', [])] or [page],
                is_power=power,
                is_ground=ground,
                pin_count=len(members),
                aliases=[str(a) for a in (raw.get("aliases") or [])],
                properties={
                    str(key): str(value)
                    for key, value in (raw.get("properties") or {}).items()
                },
                members=members,
            )
        )

    net_by_id = {net.id: net for net in nets}

    pins: list[PinModel] = []
    pin_id_by_key: dict[str, str] = {}
    pin_id_by_component_pin: dict[tuple[str, str, str], str] = {}
    used_pin_ids = set()

    for raw in raw_pins:
        component_key = str(raw.get("componentKey") or "")
        component_id = component_id_by_key.get(component_key, "")
        if not component_id: raise ValueError("unknown componentKey in pin: " + component_key)
        component = component_by_id.get(component_id)
        ref_des = str(raw.get("refDes") or (component.ref_des if component else ""))
        page = str(raw.get("page") or (component.page if component else ""))
        pin_number = str(raw.get("pinNumber") or "")
        pin_name = str(raw.get("pinName") or "")
        pin_index = int(raw.get("pinIndex") or 0)
        pin_key = str(raw.get("pinKey") or f"{component_key}|{pin_number}|{pin_name}|{pin_index}")
        if pin_key in pin_id_by_key:
            raise ValueError("duplicate pinKey")
        pin_id = unique_id(f"{component_id or design_id}/{pin_number or pin_index}#{pin_index}", used_pin_ids)
        pin_id_by_key[pin_key] = pin_id
        pin_id_by_component_pin.setdefault((component_key, pin_number, pin_name), pin_id)

        net_key = str(raw.get("netKey") or "")
        net_id = net_id_by_key.get(net_key, "")
        if net_key and not net_id: raise ValueError("unknown netKey in pin: " + net_key)
        net = net_by_id.get(net_id)
        net_name = net.display_name if net else str(raw.get("netName") or "")
        ground = bool(net and net.is_ground) or is_ground_name(net_name) or is_ground_name(pin_name)
        power = (
            bool(net and net.is_power)
            or (int(raw.get("pinTypeCode") or 0) == 7 and not ground)
            or (is_power_name(net_name) and not ground)
        )

        pins.append(
            PinModel(
                properties={str(k): str(v) for k, v in (raw.get("properties") or {}).items()},
                id=pin_id,
                component_id=component_id,
                ref_des=ref_des,
                page=page,
                number=pin_number,
                name=pin_name,
                type=pin_type_name(int(raw.get("pinTypeCode") or 0)),
                type_code=int(raw.get("pinTypeCode") or 0),
                net_id=net_id,
                net_name=net_name,
                is_no_connect=raw_bool(raw.get("isNoConnect")),
                is_power=power,
                is_ground=ground,
            )
        )

    key_by_component_id = {value: key for key, value in component_id_by_key.items()}
    for net in nets:
        for member in net.members:
            component_key = key_by_component_id.get(member.component_id, "")
            key = (component_key, member.pin_number, member.pin_name)
            member.pin_id = pin_id_by_component_pin.get(key, "")

    pages: list[PageModel] = []
    used_page_names: set[str] = set()
    for raw in raw_pages:
        page_name = str(raw.get("name") or raw.get("pageKey") or "")
        page_id = f"{design_id}:PAGE:{page_name}"
        used_page_names.add(page_name)
        page_nets = [net for net in nets if net.page == page_name]
        pages.append(
            PageModel(
                id=page_id,
                name=page_name,
                number=int(raw.get("number") or 0),
                part_count=int(raw.get("partCount") or 0),
                wire_count=int(raw.get("wireCount") or 0),
                net_count=len(page_nets),
            )
        )

    pages.sort(key=lambda page: (page.number, natural_key(page.name)))
    components.sort(key=lambda component: (natural_key(component.page), natural_key(component.ref_des)))
    nets.sort(key=lambda net: (natural_key(net.page), natural_key(net.display_name)))
    pins.sort(key=lambda pin: (natural_key(pin.page), natural_key(pin.ref_des), natural_key(pin.number)))

    ic_count = sum(1 for component in components if component.is_ic)
    single_pin_net_count = sum(1 for net in nets if net.pin_count == 1)
    unconnected_pin_count = sum(1 for pin in pins if not pin.net_id and not pin.is_no_connect)
    unnamed_net_count = sum(1 for net in nets if net.display_name.startswith("net_"))

    summary = DesignSummary(
        page_count=len(pages),
        component_count=len(components),
        pin_count=len(pins),
        net_count=len(nets),
        ic_count=ic_count,
        single_pin_net_count=single_pin_net_count,
        unconnected_pin_count=unconnected_pin_count,
        unnamed_net_count=unnamed_net_count,
    )

    model = DesignModel(
        annotations=[SchematicAnnotation.model_validate(a) for a in read_jsonl(raw_dir / "annotations.jsonl")],
        source_kind=str(raw_design.get("sourceKind") or ""),
        extraction_confidence=str(raw_design.get("extractionConfidence") or ""),
        human_reviewed=raw_bool(raw_design.get("humanReviewed")),
        extraction_errors=extraction_errors,
        pending_review_count=int(raw_design.get("pendingReviewCount") or 0),
        reviewer=str(raw_design.get("reviewer") or ""),
        reviewed_utc=raw_design.get("reviewedUtc"),
        design_id=design_id,
        name=name or str(raw_design.get("name") or Path(source_file or "").stem),
        source_file=source_file or str(raw_design.get("sourceFile") or ""),
        source_hash=source_hash,
        cadence_version=str(raw_design.get("cadenceVersion") or "17.4"),
        extractor_version=str(raw_design.get("extractorVersion") or "0.1.0"),
        generated_at=datetime.now(timezone.utc),
        summary=summary,
        pages=pages,
        components=components,
        pins=pins,
        nets=nets,
    )

    for key, actual in [('pageCount',len(pages)),('componentCount',len(components)),('pinCount',len(pins)),('netCount',len(nets))]:
        if key in raw_design and raw_design[key] != actual:
            raise ValueError(f'提取计数不一致: {key} expected={raw_design[key]} actual={actual}')
    return model


def write_model(model: DesignModel, out_dir: Path) -> None:
    out_dir.mkdir(parents=True, exist_ok=True)
    payload = model.model_dump(by_alias=True, mode="json")
    (out_dir / "design.json").write_text(
        json.dumps(payload, ensure_ascii=False, indent=2),
        encoding="utf-8",
    )
    (out_dir / "summary.json").write_text(
        json.dumps(payload["summary"], ensure_ascii=False, indent=2),
        encoding="utf-8",
    )


