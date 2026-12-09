from __future__ import annotations

import json
import re
from collections import defaultdict
from datetime import datetime, timezone
from pathlib import Path

from .facts import extract_facts
from .models import (
    AnalysisResult,
    CheckFinding,
    DesignFacts,
    DesignModel,
    FactClock,
    FactConnector,
    FactDiffPair,
    FactJtagPin,
    FactPowerRail,
    FactReset,
    FactTestPoint,
    IcPinRelation,
    IcRelation,
)
from .normalizer import natural_key
from .electrical import is_reference

BOM_REF_RE = re.compile(r"^(C|R|L|U|Q|D|FB|F|J|TP)", re.IGNORECASE)
CONTROL_PIN_RE = re.compile(r"(RESET|NRST|POR|BOOT|INT|EN|ADC|TRST|TDI|TMS|TCK|TDO)", re.IGNORECASE)


def _finding(
    rule_id: str,
    title: str,
    status: str,
    severity: str,
    message: str,
    evidence: str = "",
    component_id: str | None = None,
    net_id: str | None = None,
    pin_id: str | None = None,
    page: str | None = None,
) -> CheckFinding:
    return CheckFinding(
        rule_id=rule_id,
        title=title,
        status=status,
        severity=severity,
        message=message,
        evidence=evidence[:4000],
        component_id=component_id,
        net_id=net_id,
        pin_id=pin_id,
        page=page,
    )


def _join(items: list[str], limit: int = 20) -> str:
    visible = items[:limit]
    text = "; ".join(visible)
    if len(items) > limit:
        text += f"; ... ({len(items) - limit} more)"
    return text


def analyze(model: DesignModel, facts: DesignFacts | None = None) -> AnalysisResult:
    if facts is None:
        facts = extract_facts(model)
    findings: list[CheckFinding] = []
    components = model.components
    nets = model.nets
    pins = model.pins
    component_by_id = {component.id: component for component in components}
    net_by_id = {net.id: net for net in nets}
    pins_by_component: dict[str, list] = defaultdict(list)
    for pin in pins:
        pins_by_component[pin.component_id].append(pin)

    missing_ref = [component for component in components if not component.ref_des.strip()]
    if missing_ref:
        findings.append(
            _finding(
                "DATA-001",
                "缺失位号",
                "Fail",
                "High",
                f"{len(missing_ref)} 个器件没有 Reference Designator。",
                _join([component.id for component in missing_ref]),
            )
        )

    by_ref: dict[str, list] = defaultdict(list)
    for component in components:
        if component.ref_des:
            by_ref[component.ref_des].append(component)
    duplicates = {ref: items for ref, items in by_ref.items() if len(items) > 1}
    if duplicates:
        findings.append(
            _finding(
                "DATA-002",
                "重复位号",
                "Fail",
                "High",
                f"{len(duplicates)} 个位号重复。",
                _join([f"{ref} x{len(items)}" for ref, items in duplicates.items()]),
            )
        )

    for component in components:
        if not BOM_REF_RE.search(component.ref_des):
            continue
        if not component.value.strip():
            findings.append(
                _finding(
                    "DATA-003",
                    "器件 Value 为空",
                    "Warning",
                    "Medium",
                    f"{component.ref_des} 缺少 Value。",
                    component.id,
                    component_id=component.id,
                    page=component.page,
                )
            )
        if not component.footprint.strip():
            findings.append(
                _finding(
                    "DATA-004",
                    "器件 Footprint 为空",
                    "Warning",
                    "Medium",
                    f"{component.ref_des} 缺少 PCB Footprint。",
                    component.id,
                    component_id=component.id,
                    page=component.page,
                )
            )
        if not component.part_number.strip():
            findings.append(
                _finding(
                    "DATA-005",
                    "器件 Part Number 为空",
                    "Review",
                    "Low",
                    f"{component.ref_des} 缺少 Part Number / MPN / IPN。",
                    component.id,
                    component_id=component.id,
                    page=component.page,
                )
            )

    unconnected = [pin for pin in pins if not pin.net_id and not pin.is_no_connect]
    if unconnected:
        findings.append(
            _finding(
                "DATA-006",
                "存在未连接引脚",
                "Warning",
                "Medium",
                f"{len(unconnected)} 个引脚没有网络且未标记 No Connect。",
                _join([f"{pin.ref_des}.{pin.number}({pin.name})" for pin in unconnected]),
            )
        )

    single_pin_nets = [net for net in nets if net.pin_count == 1]
    if single_pin_nets:
        findings.append(
            _finding(
                "NET-001",
                "单引脚网络",
                "Warning",
                "Medium",
                f"{len(single_pin_nets)} 个网络只有一个引脚。",
                _join([f"{net.display_name} @ {net.page}" for net in single_pin_nets]),
            )
        )

    unnamed_nets = [net for net in nets if net.display_name.startswith("net_")]
    if unnamed_nets:
        findings.append(
            _finding(
                "NET-002",
                "网络未命名",
                "Review",
                "Low",
                f"{len(unnamed_nets)} 个网络没有有效名称。",
                _join([f"{net.id} @ {net.page}" for net in unnamed_nets]),
            )
        )

    by_display: dict[str, list] = defaultdict(list)
    for net in nets:
        if not net.display_name.startswith("net_"):
            by_display[net.display_name].append(net)
    duplicate_names = {name: items for name, items in by_display.items() if len(items) > 1}
    if duplicate_names:
        findings.append(
            _finding(
                "NET-003",
                "同名网络跨页",
                "Review",
                "Medium",
                f"{len(duplicate_names)} 个网络名称在多个页面上重复，需要确认是否为同一网络。",
                _join([f"{name} x{len(items)}" for name, items in duplicate_names.items()]),
            )
        )

    power_nets = [net for net in nets if net.is_power and not net.is_ground]
    for net in power_nets:
        has_ic = any(
            component_by_id.get(member.component_id) is not None
            and component_by_id[member.component_id].is_ic
            for member in net.members
        )
        if not has_ic:
            findings.append(
                _finding(
                    "NET-004",
                    "电源网络未连接 IC",
                    "Review",
                    "Medium",
                    f"{net.display_name} 上没有识别到 IC 负载。",
                    f"{net.display_name} @ {net.page}, pins={net.pin_count}",
                    net_id=net.id,
                    page=net.page,
                )
            )

    ic_relations: list[IcRelation] = []
    if model.source_kind == "Pdf":
        findings.append(_finding("PDF-001", "PDF 图形重建不是完整原生网表", "Review", "High",
                                 f"仅分析人工批准的器件/引脚/导线；待确认候选 {model.pending_review_count} 项。"
                                 "未识别/未批准不等于未连接，需对照原 PDF 核对。",
                                 f"confidence={model.extraction_confidence}; humanReviewed={model.human_reviewed}"))
    ic_components = [component for component in components if component.is_ic]

    for component in ic_components:
        component_pins = sorted(
            pins_by_component.get(component.id, []),
            key=lambda pin: natural_key(pin.number or pin.name),
        )
        relations: list[IcPinRelation] = []

        for pin in component_pins:
            net = net_by_id.get(pin.net_id)
            connected = []
            capacitors: list[str] = []
            if net is not None:
                connected = [
                    member
                    for member in net.members
                    if member.component_id != component.id
                ]
                if net.is_power and not net.is_ground:
                    capacitors = sorted(
                        {
                            member.ref_des
                            for member in connected
                            if is_reference(member.ref_des, 'C')
                        },
                        key=natural_key,
                    )

            relations.append(
                IcPinRelation(
                    pin_number=pin.number,
                    pin_name=pin.name,
                    pin_type=pin.type,
                    net_id=pin.net_id,
                    net_name=pin.net_name,
                    is_power=pin.is_power,
                    is_ground=pin.is_ground,
                    connected_components=connected,
                    decoupling_capacitors=capacitors,
                )
            )

            if pin.is_power and not pin.is_ground and not pin.net_id:
                findings.append(
                    _finding(
                        "IC-001",
                        "IC 电源引脚未连接",
                        "Warning",
                        "High",
                        f"{component.ref_des}.{pin.number}({pin.name}) 是电源引脚但没有网络。",
                        component.id,
                        component_id=component.id,
                        pin_id=pin.id,
                        page=component.page,
                    )
                )
            if pin.is_ground and not pin.net_id:
                findings.append(
                    _finding(
                        "IC-002",
                        "IC 地引脚未连接",
                        "Warning",
                        "High",
                        f"{component.ref_des}.{pin.number}({pin.name}) 是地引脚但没有网络。",
                        component.id,
                        component_id=component.id,
                        pin_id=pin.id,
                        page=component.page,
                    )
                )
            if pin.is_power and not pin.is_ground and pin.net_id and not capacitors:
                findings.append(
                    _finding(
                        "IC-003",
                        "IC 电源引脚缺少去耦电容",
                        "Review",
                        "Medium",
                        f"{component.ref_des}.{pin.number}({pin.name}) 所在网络 {pin.net_name} 未识别到去耦电容。",
                        f"{component.ref_des}.{pin.number} -> {pin.net_name}",
                        component_id=component.id,
                        net_id=pin.net_id,
                        pin_id=pin.id,
                        page=component.page,
                    )
                )
            if (
                pin.type in {"Input", "Bidirectional", "Unknown"}
                and CONTROL_PIN_RE.search(pin.name or "")
                and not pin.net_id
                and not pin.is_no_connect
            ):
                findings.append(
                    _finding(
                        "IC-004",
                        "控制引脚悬空",
                        "Warning",
                        "Medium",
                        f"{component.ref_des}.{pin.number}({pin.name}) 可能是复位/启动/中断/使能引脚，但没有网络。",
                        component.id,
                        component_id=component.id,
                        pin_id=pin.id,
                        page=component.page,
                    )
                )
            if not pin.net_id and not pin.is_no_connect:
                findings.append(
                    _finding(
                        "IC-005",
                        "IC 引脚未映射网络",
                        "Warning",
                        "Low",
                        f"{component.ref_des}.{pin.number}({pin.name}) 没有网络。",
                        component.id,
                        component_id=component.id,
                        pin_id=pin.id,
                        page=component.page,
                    )
                )

        ic_relations.append(
            IcRelation(
                component_id=component.id,
                ref_des=component.ref_des,
                value=component.value,
                part_number=component.part_number,
                page=component.page,
                pin_count=component.pin_count,
                pins=relations,
            )
        )

    ic_relations.sort(key=lambda relation: natural_key(relation.ref_des))
    findings.extend(_fact_findings(model, facts))
    for error in model.extraction_errors:
        findings.append(_finding('EXTRACT-001', '提取完整性需复核', 'Warning', 'High',
            str(error.get('message', error)), str(error)))
    findings.sort(key=lambda finding: (finding.rule_id, finding.component_id or "", finding.net_id or ""))

    return AnalysisResult(
        design_id=model.design_id,
        generated_at=datetime.now(timezone.utc),
        summary=model.summary,
        findings=findings,
        ic_relations=ic_relations,
    )


def _fact_findings(model: DesignModel, facts: DesignFacts) -> list[CheckFinding]:
    findings: list[CheckFinding] = []
    for rail in facts.power_rails:
        _power_rail_findings(rail, findings)
    for clock in facts.clocks:
        _clock_findings(clock, findings)
    for connector in facts.connectors:
        _connector_findings(connector, findings)
    for reset in facts.resets:
        _reset_findings(reset, findings)
    for jtag in facts.jtag_pins:
        if not jtag.net:
            findings.append(
                _finding(
                    "JTAG-001",
                    "JTAG 引脚悬空",
                    "Warning",
                    "High",
                    f"{jtag.ref_des}.{jtag.pin_number}({jtag.pin_name}) 是 JTAG 引脚但没有网络。",
                    jtag.ref_des,
                    component_id=jtag.component_id or None,
                    pin_id=jtag.pin_id or None,
                    page=jtag.page,
                )
            )
    for test_point in facts.test_points:
        if not test_point.net:
            findings.append(
                _finding(
                    "TP-001",
                    "测试点无网络",
                    "Review",
                    "Low",
                    f"测试点 {test_point.ref_des} 未连接到任何网络。",
                    test_point.ref_des,
                    component_id=test_point.component_id or None,
                    page=test_point.page,
                )
            )
    for pair in facts.differential_pairs:
        _diff_pair_findings(pair, model, findings)
    # Old facts files have no IDs. Resolve only an unambiguous name on the same
    # page; never use a display name as a model ID or guess across pages.
    components_by_ref = defaultdict(list)
    nets_by_name = defaultdict(list)
    for component in model.components:
        components_by_ref[(component.ref_des, component.page)].append(component.id)
    for net in model.nets:
        nets_by_name[(net.display_name, net.page)].append(net.id)
    component_ids = {c.id for c in model.components if c.id}
    net_ids = {n.id for n in model.nets if n.id}
    for finding in findings:
        if finding.component_id and finding.component_id not in component_ids:
            candidates = components_by_ref.get((finding.component_id, finding.page), [])
            finding.component_id = candidates[0] if len(candidates) == 1 else None
        if finding.net_id and finding.net_id not in net_ids:
            candidates = nets_by_name.get((finding.net_id, finding.page), [])
            finding.net_id = candidates[0] if len(candidates) == 1 else None
    return findings


def _power_rail_findings(rail: FactPowerRail, findings: list[CheckFinding]) -> None:
    label = rail.net or "(unnamed)"
    has_source = bool(rail.source_refs)
    if rail.load_ics and not has_source:
        findings.append(
            _finding(
                "PWR-001",
                "电源网络未识别到源器件",
                "Review",
                "Medium",
                f"电源网络 {label} 上有 {len(rail.load_ics)} 个 IC 负载，但未识别到电源源器件（LDO/DCDC/PMIC）。",
                f"{label} loads={_join(rail.load_ics)}",
                net_id=rail.net_id or rail.net,
                page=rail.page,
            )
        )
    if rail.load_ics and not rail.decoupling_caps:
        findings.append(
            _finding(
                "PWR-002",
                "电源网络缺少去耦电容",
                "Review",
                "Medium",
                f"电源网络 {label} 上有 IC 负载，但未识别到去耦电容。",
                f"{label} loads={_join(rail.load_ics)}",
                net_id=rail.net_id or rail.net,
                page=rail.page,
            )
        )


def _clock_findings(clock: FactClock, findings: list[CheckFinding]) -> None:
    if not clock.output_nets:
        findings.append(
            _finding(
                "CLK-001",
                "时钟器件无输出网络",
                "Warning",
                "Medium",
                f"时钟器件 {clock.ref_des} 没有连接任何信号网络。",
                f"{clock.ref_des}={clock.value}",
                component_id=clock.component_id or clock.ref_des,
                page=clock.page,
            )
        )


def _connector_findings(connector: FactConnector, findings: list[CheckFinding]) -> None:
    if connector.unconnected_pins:
        findings.append(
            _finding(
                "CON-001",
                "连接器存在未连接引脚",
                "Warning",
                "Medium",
                f"连接器 {connector.ref_des} 有 {len(connector.unconnected_pins)} 个引脚未连接网络。",
                f"{connector.ref_des} pins={_join(connector.unconnected_pins)}",
                component_id=connector.component_id or connector.ref_des,
                page=connector.page,
            )
        )


def _reset_findings(reset: FactReset, findings: list[CheckFinding]) -> None:
    if not reset.pull_up and not reset.pull_down:
        findings.append(
            _finding(
                "RST-001",
                "复位网络缺少上下拉",
                "Review",
                "Medium",
                f"复位网络 {reset.net} 未识别到上拉或下拉电阻。",
                f"{reset.net} receivers={_join(reset.receivers)}",
                net_id=reset.net_id or reset.net,
                page=reset.page,
            )
        )


def _diff_pair_findings(
    pair: FactDiffPair, model: DesignModel, findings: list[CheckFinding]
) -> None:
    pin_counts = {net.id: net.pin_count for net in model.nets}
    positive = pin_counts.get(pair.positive_id, 0)
    negative = pin_counts.get(pair.negative_id, 0)
    if positive != negative:
        findings.append(
            _finding(
                "DIFF-001",
                "差分对两侧引脚数不一致",
                "Review",
                "Medium",
                f"差分对 {pair.base} 两侧 {pair.positive}({positive}) / {pair.negative}({negative}) 引脚数不同。",
                f"{pair.positive}={positive}; {pair.negative}={negative}",
                page=pair.page,
            )
        )


def write_analysis(result: AnalysisResult, out_dir: Path) -> None:
    out_dir.mkdir(parents=True, exist_ok=True)
    payload = result.model_dump(by_alias=True, mode="json")
    (out_dir / "analysis.json").write_text(
        json.dumps(payload, ensure_ascii=False, indent=2),
        encoding="utf-8",
    )
    (out_dir / "findings.json").write_text(
        json.dumps(payload["findings"], ensure_ascii=False, indent=2),
        encoding="utf-8",
    )
    (out_dir / "ic-relations.json").write_text(
        json.dumps(payload["icRelations"], ensure_ascii=False, indent=2),
        encoding="utf-8",
    )
