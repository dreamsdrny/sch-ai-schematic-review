"""Compare explicit schematic annotations against conditional impedance/rate rules.

This verifies drawing requirements, NOT manufactured PCB impedance or device
capability. Resistor values and netmap overrides are never drawing annotations.
"""
from __future__ import annotations

import json
import math
import re
from dataclasses import dataclass
from pathlib import Path

from .models import DesignModel, HighSpeedNet, HighSpeedReport, SchematicAnnotation
from .safe_regex import compile_rule, rule_search, MAX_RULES
from .annotation_index import AnnotationIndex
from .electrical import net_pages

OHM_UNIT = r"(?:ohms?|Ω|Ω|欧姆)"
IMP_CONTEXT = re.compile(r"impedance|阻抗|\bZ(?:diff|0)?\b|\bdiff(?:erential)?\b|差分", re.I)
VALUE_RE = re.compile(rf"(?<![\w.])(?P<lo>\d+(?:\.\d+)?)\s*(?:{OHM_UNIT}\s*)?"
                      rf"(?:[-–~～]\s*(?P<hi>\d+(?:\.\d+)?)\s*)?{OHM_UNIT}"
                      rf"(?:\s*(?:±|\+/-)\s*(?P<tol>\d+(?:\.\d+)?)\s*(?P<unit>%|{OHM_UNIT}))?", re.I)
TYPE_RE = re.compile(r"diff(?:erential)?|差分", re.I)
SE_RE = re.compile(r"single[ -]?ended|\bSE\b|单端", re.I)
RATE_RE = re.compile(r"(?<![\w.])(\d+(?:\.\d+)?)\s*(Gbps|Mbps|kbps|GT/s|MT/s|GHz|MHz|kHz)\b", re.I)
RATING_CONTEXT = re.compile(r"rated|rating|maximum capability|额定|连接器带宽|器件能力", re.I)


@dataclass(frozen=True)
class ImpedanceValue:
    low: float
    high: float
    text: str
    topology: str = ""


def parse_impedance(text: str, *, property_value: bool = False, topology: str = "", allow_bare: bool = True) -> list[ImpedanceValue]:
    """Strictly positive finite values; bare numeric only in an impedance property.

    Mixed SE/diff notes are split before association. No generic resistor notation.
    """
    normalized = text.strip().replace("_", " ")
    if property_value and allow_bare and re.fullmatch(r"\d+(?:\.\d+)?", normalized):
        normalized += "Ω"
    if not property_value and not IMP_CONTEXT.search(normalized):
        return []
    result = []
    if re.search(r"[-+]\s*\d", normalized) and not re.search(r"±|\+/-|\d\s*[-–~～]\s*\d", normalized):
        return []
    for clause in re.split(r"[;；\n]|\s/\s|,\s*(?=single|diff|SE\b|单端|差分)", normalized, flags=re.I):
        kind = "Differential" if TYPE_RE.search(clause) else "Single-ended" if SE_RE.search(clause) else topology
        for match in VALUE_RE.finditer(clause):
            lo = float(match["lo"])
            hi = float(match["hi"] or match["lo"])
            if match["tol"]:
                if lo != hi:
                    continue  # no ambiguous range plus tolerance expansion
                tolerance = float(match["tol"])
                delta = lo * tolerance / 100 if match["unit"] == "%" else tolerance
                lo, hi = lo - delta, hi + delta
            if math.isfinite(lo) and math.isfinite(hi) and 0 < lo <= hi:
                result.append(ImpedanceValue(lo, hi, clause.strip(), kind))
    return result


def relevant_note(text: str) -> bool:
    return bool(parse_impedance(text) or RATE_RE.search(text) or re.fullmatch(
        rf"\s*\d+(?:\.\d+)?\s*{OHM_UNIT}\s*", text, re.I))


def parse_signal_rate(text: str) -> tuple[float | None, float | None]:
    """Separate bit rate Mbps from clock MHz. MT/s and GT/s need encoding context;
    do NOT assume that transfers equal payload bits for numeric rate conditions.
    """
    data, clock = [], []
    for value, unit in RATE_RE.findall(text):
        number, unit = float(value), unit.lower()
        if number <= 0 or not math.isfinite(number):
            continue
        if unit == "gbps": data.append(number * 1000)
        elif unit == "mbps": data.append(number)
        elif unit == "kbps": data.append(number / 1000)
        elif unit == "ghz": clock.append(number * 1000)
        elif unit == "mhz": clock.append(number)
        elif unit == "khz": clock.append(number / 1000)
    return max(data, default=None), max(clock, default=None)


def load_rules(path: Path | None) -> list[dict]:
    if path is None:
        return []
    if not path.is_file():
        raise ValueError(f"阻抗规则文件不存在: {path}")
    if path.stat().st_size > 1024 * 1024:
        raise ValueError("阻抗规则文件超过 1MiB。")
    document = json.loads(path.read_text(encoding="utf-8-sig"))
    if document.get("schemaVersion") != "schai/impedance-rules/1.0":
        raise ValueError("阻抗规则 schemaVersion 应为 schai/impedance-rules/1.0。")
    rules = document.get("rules", [])
    if not isinstance(rules, list) or len(rules) > MAX_RULES:
        raise ValueError(f"阻抗规则最多 {MAX_RULES} 条。")
    ids = set()
    for rule in rules:
        if not rule.get("id") or rule["id"] in ids or not rule.get("netPattern") or not rule.get("reference"):
            raise ValueError("规则须有唯一 id、netPattern 与 reference（设计要求/手册依据）。")
        ids.add(rule["id"])
        compile_rule(rule["netPattern"])
        if rule.get("annotationPattern"):
            compile_rule(rule["annotationPattern"])
        if rule.get("topology") not in {"Single-ended", "Differential"}:
            raise ValueError("阻抗规则必须明确 topology: Single-ended 或 Differential。")
        for key in ("targetOhm", "tolerancePercent", "minRateMbps", "maxRateMbps", "minClockMhz", "maxClockMhz"):
            if key in rule and (isinstance(rule[key], bool) or not isinstance(rule[key], (int, float)) or
                                not math.isfinite(rule[key]) or rule[key] < 0):
                raise ValueError(f"规则 {rule['id']} 的 {key} 必须为非负有限数。")
        if not rule.get("targetOhm") or rule.get("tolerancePercent", 0) >= 100:
            raise ValueError("targetOhm 必须大于 0，tolerancePercent 必须小于 100。")
        for low, high in (("minRateMbps", "maxRateMbps"), ("minClockMhz", "maxClockMhz")):
            if low in rule and high in rule and rule[low] > rule[high]:
                raise ValueError("速率/频率条件上下限倒置。")
        if "pages" in rule and (not isinstance(rule["pages"], list) or not all(isinstance(p, str) for p in rule["pages"])):
            raise ValueError("pages 必须为页名字符串数组。")
    return rules


def _mentions(text: str, name: str) -> bool:
    return bool(name and re.search(r"(?<![\w])" + re.escape(name) + r"(?![\w])", text, re.I))


def _associated(annotation: SchematicAnnotation, net) -> bool:
    if annotation.page and annotation.page not in net_pages(net):
        return False
    names = [net.display_name, net.name, *net.aliases]
    if annotation.net_names:
        bound_names = {name.casefold() for name in annotation.net_names}
        return any(name.casefold() in bound_names for name in names if name)
    return any(_mentions(annotation.text, name) for name in names)


def _builtin(out: HighSpeedNet) -> dict | None:
    # Defaults are advisory design references, not a certification of all revisions.
    targets = {"RGMII": (50, 10), "SGMII/1000BASE-X": (100, 10),
               "Ethernet MDI (BASE-T1)": (100, 15), "USB 3.x": (90, 10), "USB 2.0": (90, 15),
               "PCIe": (85, 10), "SATA": (100, 10), "HDMI/TMDS": (100, 10),
               "LVDS": (100, 10), "MIPI D-PHY": (100, 10), "OSPI/QSPI flash": (50, 10), "SPI": (50, 10)}
    if out.signal_class in targets:
        target, tolerance = targets[out.signal_class]
        return {"id": "IMP-PROTO-" + out.signal_class, "targetOhm": target, "tolerancePercent": tolerance,
                "topology": "Differential" if out.signal_class in {"SGMII/1000BASE-X", "Ethernet MDI (BASE-T1)",
                "USB 3.x", "USB 2.0", "PCIe", "SATA", "HDMI/TMDS", "LVDS", "MIPI D-PHY"} else "Single-ended",
                "reference": "内置协议参考表；需按具体器件手册、协议版本/介质确认，非实测"}
    if out.signal_class == "Clock" and (out.signal_clock_mhz or out.clock_mhz or 0) >= 50:
        return {"id": "IMP-CLOCK-50MHZ", "targetOhm": 50, "tolerancePercent": 10, "topology": "Single-ended",
                "reference": "时钟 ≥50MHz 参考建议；边沿/驱动/拓扑仍需手册核对"}
    return None


def audit(model: DesignModel, report: HighSpeedReport, rules: list[dict] | None = None, annotation_index=None) -> None:
    rules = rules or []
    used_annotations = set()
    net_by_id = {n.id: n for n in model.nets}
    index = annotation_index or AnnotationIndex(model)
    for out in report.nets:
        net = net_by_id.get(out.net_id)
        if net is None:
            continue
        props = {re.sub(r"[_\s-]+", " ", k.strip().lower()): v for k, v in net.properties.items()}
        values: list[tuple[ImpedanceValue, str]] = []
        evidence = []
        # Explicit impedance-naming convention (e.g. Diff_100ohms_P) is retained
        # as drawing evidence, not a protocol recommendation or component value.
        named_values = parse_impedance(net.display_name)
        values.extend((v, "net-name-annotation") for v in named_values)
        if named_values: evidence.append(f"网络名阻抗标注 {net.display_name} @{net.page}")
        for key, value in props.items():
            if key in {"impedance", "target impedance", "differential impedance", "single ended impedance", "zdiff", "z0"}:
                source = props.get("impedance source", "net-property")
                if source == "netmap":
                    evidence.append(f"排除映射值 {key}={value}（不是原图标注）")
                    continue
                kind = "Differential" if key in {"differential impedance", "zdiff"} else "Single-ended" if key in {"single ended impedance", "z0"} else ""
                text = value
                if re.fullmatch(r"\d+(?:\.\d+)?", text.strip()):
                    text += "Ω"
                if props.get("impedance tolerance") and not re.search(r"±|\+/-", text):
                    text += " ±" + props["impedance tolerance"].lstrip("± ")
                parsed = parse_impedance(text, property_value=True, topology=kind)
                evidence.append(f"网络属性 {key}={value} @{net.page}")
                values.extend((v, source) for v in parsed)
                if not parsed:
                    values.append((ImpedanceValue(0, 0, value, kind), source))
        data_rates, clock_rates = [], []
        for key in ("signal rate", "data rate", "design rate", "signal clock", "clock frequency"):
            if key in props:
                data, clock = parse_signal_rate(props[key])
                if data: data_rates.append(data)
                if clock: clock_rates.append(clock)
                evidence.append(f"设计速率属性 {key}={props[key]}")
        scoped_rules = [r for r in rules if rule_search(r["netPattern"], net.display_name) and
                       (not r.get("pages") or net_pages(net).intersection(r["pages"])) and
                       (not r.get("signalClass") or r["signalClass"] == out.signal_class)]
        note_ids = set(index.notes(net.id))
        if any(r.get("annotationPattern") for r in scoped_rules):
            for page in net_pages(net): note_ids.update(index.by_page.get(page, []))
            note_ids.update(index.by_page.get("", []))
        for note_id in sorted(note_ids):
            note = model.annotations[note_id]
            manually_scoped = [r for r in scoped_rules if r.get("annotationPattern") and
                               (not note.page or note.page in net_pages(net)) and
                                rule_search(r["annotationPattern"], note.text)]
            if note_id not in index.notes(net.id) and not manually_scoped:
                continue
            if note.source.startswith("pdf") and not note.human_reviewed:
                continue
            mentioned = index.mentioned[note_id]
            if not manually_scoped and not note.net_names and len(mentioned) > 1 and len(index.parsed[note_id][0]) > 1:
                # "NET_A 80Ω; NET_B 100Ω" cannot assign all values to both nets.
                # Keep it visible as an unresolved note rather than fabricate a conflict.
                evidence.append("多网络/多阻抗注释作用域不明确，待人工绑定拆分")
                continue
            used_annotations.add(note_id)
            explicit_scope = bool(manually_scoped) or bool(note.net_names and note.human_reviewed)
            parsed = index.parsed[note_id][bool(explicit_scope)]
            values.extend((v, note.source or "drawing-note") for v in parsed)
            data, clock = index.rates[note_id]
            if data: data_rates.append(data)
            if clock: clock_rates.append(clock)
            evidence.append(f"图纸注释 {note.text} @{note.page}: {note.evidence}")
            if RATING_CONTEXT.search(note.text):
                evidence.append("注释中的额定能力不作为实际设计速率")
            if manually_scoped:
                evidence.append("人工项目作用域绑定: " + "; ".join(r["id"] + " annotationPattern=" + r["annotationPattern"] for r in manually_scoped))
        out.signal_rate_mbps = max(data_rates, default=None)
        out.signal_clock_mhz = max(clock_rates, default=None)
        if (out.signal_rate_mbps or 0) >= report.data_mbps_threshold or (out.signal_clock_mhz or 0) >= report.clock_mhz_threshold:
            out.impedance_control = True
            out.is_high_speed = True
        out.annotated_impedance = " | ".join(dict.fromkeys(v.text for v, _ in values))
        out.annotation_source = "; ".join(dict.fromkeys(s for _, s in values))
        out.rate_check = "Annotated" if data_rates or clock_rates else "Unknown"
        if len(set(data_rates)) > 1 or len(set(clock_rates)) > 1:
            out.rate_check = "Conflict"
            evidence.append("同网设计速率标注冲突，不采用器件额定速率替代")
        candidates = scoped_rules
        if len(candidates) > 1:
            out.impedance_check = "Unknown"
            out.check_rule = "; ".join(r["id"] for r in candidates)
            out.check_conditions = "多个项目规则命中；请限定 netPattern/pages，禁止任选规则"
            out.check_evidence = "; ".join(evidence)
            continue
        rule = candidates[0] if candidates else _builtin(out)
        if rule:
            out.check_rule = rule["id"]
            target, tolerance = rule["targetOhm"], rule.get("tolerancePercent", 0)
            out.expected_impedance = f"{target:g}Ω" + (f" ±{tolerance:g}%" if tolerance else "")
            out.check_conditions = f"{rule['topology']}; {rule['reference']}"
            failures, missing = [], []
            if out.topology != rule["topology"]:
                missing.append(f"当前拓扑 {out.topology} 与规则 {rule['topology']} 不符，需确认")
            if not out.signal_class and out.topology == "Single-ended" and not any(
                key in props for key in ("single ended impedance", "z0")) and not any(
                v.topology == "Single-ended" for v, _ in values):
                missing.append("未明确识别单端拓扑，不能以界面默认 Single-ended 作为证据")
            for low, high, actual, unit in (("minRateMbps", "maxRateMbps", out.signal_rate_mbps, "Mbps"),
                                          ("minClockMhz", "maxClockMhz", out.signal_clock_mhz, "MHz")):
                if low not in rule and high not in rule:
                    continue
                out.check_conditions += f"; {rule.get(low, 0):g}–{rule.get(high, float('inf')):g} {unit}"
                if actual is None: missing.append(f"缺设计速率 {unit}")
                elif (low in rule and actual < rule[low]) or (high in rule and actual > rule[high]):
                    failures.append(f"标注 {actual:g}{unit} 超出规则条件")
            if failures:
                out.rate_check = "Conflict"
                out.impedance_check = "Unknown"
                out.check_conditions += "; " + "; ".join(failures)
            elif missing or out.rate_check == "Conflict":
                out.impedance_check = "Unknown"
                out.check_conditions += "; " + "; ".join(missing)
            elif not values:
                out.impedance_check = "MissingAnnotation"
            else:
                matching = [(v, s) for v, s in values if not v.topology or v.topology == rule["topology"]]
                if matching:
                    values = matching
                low, high = target * (1 - tolerance / 100), target * (1 + tolerance / 100)
                invalid = any(v.low <= 0 or (v.topology and v.topology != rule["topology"]) for v, _ in values)
                inconsistent = max(v.low for v, _ in values) > min(v.high for v, _ in values)
                out.impedance_check = "Conflict" if invalid or inconsistent or any(
                    v.low < low - 1e-8 or v.high > high + 1e-8 for v, _ in values) else "Match"
        else:
            out.impedance_check = "Unknown" if out.impedance_control or values else "NotRequired"
            out.check_conditions = "没有唯一协议/介质/拓扑阻抗规则，需提供器件手册或项目规则"
            if out.signal_class == "DDR memory bus":
                out.expected_impedance = "单端 40–50Ω / 差分 80–100Ω（仅参考范围，需具体 DDR/板级规则）"
        evidence.append("器件/连接器额定速率和协议默认速率仅是线索，不是实际设计速率；未验证 PCB 叠层/走线/实测阻抗。")
        out.check_evidence = "; ".join(evidence)
        if not candidates and rule:
            out.check_conditions += "; 内置默认值不能替代项目适用规范"
    report.unassigned_annotations = [a for i, a in enumerate(model.annotations) if i not in used_annotations and
                                      index.relevant[i]]
    report.summary.update({"impedanceMatchCount": sum(n.impedance_check == "Match" for n in report.nets),
                           "impedanceConflictCount": sum(n.impedance_check == "Conflict" for n in report.nets),
                           "impedanceMissingCount": sum(n.impedance_check == "MissingAnnotation" for n in report.nets),
                           "impedanceUnknownCount": sum(n.impedance_check == "Unknown" for n in report.nets),
                           "unassignedAnnotationCount": len(report.unassigned_annotations),
                           "impedanceControlCount": sum(n.impedance_control for n in report.nets)})
