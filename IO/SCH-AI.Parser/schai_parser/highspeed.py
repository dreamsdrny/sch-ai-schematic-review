"""High-speed signal identification and impedance/length-matching derivation.

Design notes
------------
Cadence Capture ``.dsn`` files (verified on the real Robin boards) do **not**
store electrical constraints, net classes, differential-pair or impedance data.
The Dbo net effective properties only contain ``IREF`` / ``Net Name`` / ``ID``.

Therefore this module combines two sources:

1. **Cadence authority** - if a design ever *does* carry net-level properties
   such as ``Impedance`` / ``Net Class`` / ``Differential Pair`` (the extractor
   now dumps every net property), those values win and are marked
   ``source="cadence"``.
2. **Derived heuristics** - otherwise signals are classified from a maintainable
   rule registry (:data:`RULES`) plus a protocol table (:data:`PROTOCOL_RULES`).

Extending the rules
-------------------
* New protocol: append one entry to :data:`PROTOCOL_RULES`.
* New evidence source: write a small function ``def _my_rule(ctx, net) -> None``
  that sets fields on ``net`` and appends to ``net.matched_by`` / ``ctx`` sets,
  then register it in :data:`RULES` (higher ``priority`` runs first).
"""

from __future__ import annotations

import json
import re
from collections import defaultdict
from dataclasses import dataclass, field
from datetime import datetime, timezone
from pathlib import Path
from typing import Callable

from .models import (
    ComponentModel,
    DesignModel,
    HighSpeedNet,
    HighSpeedReport,
    HsEndpoint,
    HsTermination,
    NetModel,
    PinModel,
)
from .normalizer import natural_key
from .impedance import audit, parse_impedance, parse_signal_rate, _associated

# ---------------------------------------------------------------------------
# Tunable thresholds and tables (edit here to re-tune the whole classifier)
# ---------------------------------------------------------------------------

CLOCK_MHZ_THRESHOLD = 50.0
DATA_MBPS_THRESHOLD = 100.0

# (regex, class, topology, target impedance, tolerance, impedance control required, rate hint)
PROTOCOL_RULES: list[tuple[str, str, str, str, str, bool | None, str]] = [
    (r"RGMII", "RGMII", "Single-ended", "50Ω", "±10%", True, "125 MHz"),
    (r"SGMII|2500BASE|1000BASE[_-]?X", "SGMII/1000BASE-X", "Differential", "100Ω", "±10%", True, "1.25 Gbps"),
    (r"\bMDIO\b|\bMDC\b", "MDIO (management)", "Single-ended", "50Ω", "±10%", True, "≤ 25 MHz"),
    (r"ETH[_-]?(OUT|IN|MDI)|MDI[_-]|1000BASE[_-]?T1|100BASE[_-]?T1|_TX[_-]?P\b|_TX[_-]?N\b|_RX[_-]?P\b|_RX[_-]?N\b",
     "Ethernet MDI (BASE-T1)", "Differential", "100Ω", "±15%", True, "100M/1Gbps"),
    (r"USB3|SSTX|SSRX", "USB 3.x", "Differential", "90Ω", "±10%", True, "5 Gbps"),
    (r"USB[_-]?(D[PM]|DP|DN)|USB2", "USB 2.0", "Differential", "90Ω", "±15%", True, "480 Mbps"),
    (r"PCIE|PETp|PETn|PERp|PERn", "PCIe", "Differential", "85Ω", "±10%", True, "2.5–16 GT/s"),
    (r"\bSATA", "SATA", "Differential", "100Ω", "±10%", True, "1.5–6 Gbps"),
    (r"HDMI|TMDS", "HDMI/TMDS", "Differential", "100Ω", "±10%", True, "3.4 Gbps/lane"),
    (r"LVDS", "LVDS", "Differential", "100Ω", "±10%", True, "≥ 400 Mbps"),
    (r"MIPI|CSI|DSI|D[_-]?PHY", "MIPI D-PHY", "Differential", "100Ω", "±10%", True, "≥ 1 Gbps/lane"),
    (r"DDR|LPDDR|SDRAM|\bDQ\d|\bDQSx?|\bDQS\b", "DDR memory bus", "Bus",
     "40–50Ω SE / 80–100Ω diff", "±10%", True, "≥ 800 MT/s"),
    (r"OSPI|QSPI", "OSPI/QSPI flash", "Single-ended", "50Ω", "±10%", True, "≥ 50 MHz"),
    (r"\bSPI\d|\bSPI[_-]", "SPI", "Single-ended", "50Ω", "±10%", True, "25–50 MHz"),
    (r"\bCLK\b|_CLK\b|_CLK_|CLK\d|XTAL|\bOSC\b", "Clock", "Single-ended", "", "", None, ""),
    (r"CAN[_-]?(H|L|FD|TXD|RXD)|\bCAN\b", "CAN/CAN-FD", "Bus", "", "", False, "≤ 5 Mbps"),
    (r"\bLIN\b", "LIN", "Single-ended", "", "", False, "≤ 20 kbps"),
    (r"RS[_-]?485|UART|\bTXD\b|\bRXD\b", "UART/RS", "Single-ended", "", "", False, ""),
    (r"\bI2C\b|\bSCL\b|\bSDA\b", "I2C", "Single-ended", "", "", False, "≤ 1 MHz"),
    (r"JTAG|\bTCK\b|\bTMS\b|\bTDI\b|\bTDO\b|\bTRST\b|SWD|SWCLK|SWDIO", "JTAG/SWD", "Single-ended", "", "", False, ""),
    (r"RESET|\bNRST\b|\bRST\b|_EN\b|\bEN_", "Control", "Single-ended", "", "", False, ""),
]
_COMPILED_PROTOCOLS = [(re.compile(p, re.IGNORECASE), *rest) for p, *rest in PROTOCOL_RULES]

# Classes that are inherently high speed.
HIGH_SPEED_CLASSES = {
    "RGMII", "SGMII/1000BASE-X", "Ethernet MDI (BASE-T1)", "USB 3.x", "USB 2.0", "PCIe",
    "SATA", "HDMI/TMDS", "LVDS", "MIPI D-PHY", "DDR memory bus", "OSPI/QSPI flash",
}

CLOCK_CONSUMER_RE = re.compile(r"CLK|XTAL|\bOSC|XI\b|XO\b|REFCLK|CLKIN", re.IGNORECASE)
PROTECTION_RE = re.compile(r"TVS|ESD|VARISTOR|GDT|SURGE|MOV", re.IGNORECASE)
CLOCK_PART_TYPES = {"crystal", "osc", "oscillator"}
CONNECTOR_PART_TYPES = {"btb", "wtb", "fpc", "connector", "conn"}
HIGH_RATE_PART_TYPES = {"communication_ic", "mcu", "fpga", "memory_ic", "osc", "crystal", "logic_ic"}

# Tokens that mark a *rail* (a real power net). IO-domain suffixes such as
# ``_3V3`` are intentionally excluded - they appear on ordinary signals.
RAIL_TOKENS = {"VCC", "VDD", "VSS", "VBAT", "VIN", "PWR", "POWER", "VEE"}
RAIL_PREFIXES = ("VCC", "VDD", "VSS", "VBAT", "VDDA", "VDDIO", "VIN", "PWR", "POWER", "VEE")
RAIL_SUFFIX_RE = re.compile(r"[_-]?(3V3|2V5|1V8|1V2|1V0|0V9|5V0?|12V|24V|1V5)\b", re.IGNORECASE)

# Classes that explicitly do *not* need impedance control.
NON_IMPEDANCE_CLASSES = {"CAN/CAN-FD", "LIN", "UART/RS", "I2C", "JTAG/SWD", "Control"}

RATE_RE = re.compile(r"(\d+(?:\.\d+)?)\s*(GT/s|Gbps|Gbit|Mbps|Kbps|GHz|MHz)", re.IGNORECASE)

DIFF_SUFFIXES = (("_P", "_N"), ("_DP", "_DN"), ("_TX+", "_TX-"), ("_RX+", "_RX-"), ("+", "-"))

# Confidence ordering.
_CONF_ORDER = {"Low": 0, "Medium": 1, "High": 2}


def _conf(current: str, new: str) -> str:
    return new if _CONF_ORDER.get(new, 0) > _CONF_ORDER.get(current, 0) else current


def _looks_like_rail(name: str) -> bool:
    """Best-effort rail test that ignores IO-domain voltage suffixes.

    ``VDD_3V3`` -> rail, but ``MCU_PHY_RGMII_TXC_3V3`` -> not a rail.
    """
    text = (name or "").strip()
    if not text:
        return True
    tokens = [t for t in re.split(r"[/\-_.\s]+", text) if t]
    if any(token.upper() in RAIL_TOKENS for token in tokens):
        return True
    if any(token.upper().startswith(RAIL_PREFIXES) for token in tokens):
        return True
    core = RAIL_SUFFIX_RE.sub("", text).strip("_-/ ")
    return not core


# ---------------------------------------------------------------------------
# Small parsing helpers
# ---------------------------------------------------------------------------

def parse_ohm(value: str) -> float | None:
    """Parse resistor notation such as ``0R`` / ``33R2`` / ``4K7`` / ``10K``."""
    if not value:
        return None
    text = value.strip().upper().replace("OHM", "").replace("Ω", "").strip()
    if not text or text.startswith("NC"):
        return None
    try:
        if re.fullmatch(r"\d+R\d+", text):
            return float(text.replace("R", "."))
        if re.fullmatch(r"\d+K\d+", text):
            return float(text.replace("K", ".")) * 1_000.0
        if re.fullmatch(r"\d+M\d+", text):
            return float(text.replace("M", ".")) * 1_000_000.0
        if text.endswith("K"):
            return float(text[:-1]) * 1_000.0
        if text.endswith("M"):
            return float(text[:-1]) * 1_000_000.0
        if text.endswith("R"):
            text = text[:-1]
        return float(text)
    except ValueError:
        return None


def parse_rate(text: str) -> tuple[float, float, str]:
    """Return ``(data_mbps, freq_mhz, raw)`` best-effort from free text."""
    data = 0.0
    freq = 0.0
    raw = ""
    for match in RATE_RE.finditer(text or ""):
        value = float(match.group(1))
        unit = match.group(2).lower()
        if unit in ("gt/s", "gbps", "gbit"):
            candidate = value * 1000.0
            if candidate > data:
                data, raw = candidate, match.group(0)
        elif unit == "mbps":
            if value > data:
                data, raw = value, match.group(0)
        elif unit == "kbps":
            if value / 1000.0 > data:
                data, raw = value / 1000.0, match.group(0)
        elif unit == "ghz":
            if value * 1000.0 > freq:
                freq, raw = value * 1000.0, match.group(0)
        elif unit == "mhz":
            if value > freq:
                freq, raw = value, match.group(0)
    return data, freq, raw


def diff_pair_of(name: str) -> tuple[str, str] | None:
    upper = (name or "").upper()
    for positive, negative in DIFF_SUFFIXES:
        if upper.endswith(positive.upper()):
            return name[: -len(positive)], "+"
        if upper.endswith(negative.upper()):
            return name[: -len(negative)], "-"
    return None


def length_group_key(name: str) -> str:
    text = name or ""
    text = re.sub(r"_R$", "", text, flags=re.IGNORECASE)
    text = re.sub(r"_(3V3|2V5|1V8|1V2|1V0|5V0|12V)$", "", text, flags=re.IGNORECASE)
    text = re.sub(r"_[PN]$", "", text, flags=re.IGNORECASE)
    text = re.sub(r"\d+$", "", text)
    return text.strip("_")


def skew_spec_for(signal_class: str, topology: str) -> str:
    if signal_class == "RGMII":
        return "组内数据对时钟 ±50 mil（参考 TXC/RXC）"
    if signal_class == "DDR memory bus":
        return "byte-lane 内 ±5 mil，跨 lane ±25 mil"
    if signal_class in ("OSPI/QSPI flash", "SPI"):
        return "数据对时钟 ±100 mil"
    if topology == "Differential":
        return "对内 ≤ 5 mil，对间按协议要求"
    return ""


# ---------------------------------------------------------------------------
# Rule registry
# ---------------------------------------------------------------------------

@dataclass
class RuleContext:
    net_by_id: dict[str, NetModel]
    pins_by_net: dict[str, list[PinModel]]
    component_by_id: dict[str, ComponentModel]
    comp_rate: dict[str, tuple[float, float, str]]      # comp id -> (mbps, mhz, raw)
    net_device_rate: dict[str, tuple[float, float, str]]  # net id -> best device rate
    clock_net_freq: dict[str, float]
    series_terms: dict[str, list[HsTermination]]        # net id -> terminations
    series_net_ids: set[str]
    series_signal_net_ids: set[str]
    conn_rate: dict[str, tuple[float, str]]             # net id -> (mbps, refdes)
    protection_net_ids: set[str]
    diff_net_ids: set[str]
    diff_notes: dict[str, str] = field(default_factory=dict)


@dataclass
class Rule:
    id: str
    priority: int
    apply: Callable[[RuleContext, NetModel, HighSpeedNet], None]


def _collect_context(model: DesignModel, facts_like_protection: set[str]) -> RuleContext:
    net_by_id = {net.id: net for net in model.nets}
    component_by_id = {c.id: c for c in model.components}
    pins_by_net: dict[str, list[PinModel]] = defaultdict(list)
    pins_by_component: dict[str, list[PinModel]] = defaultdict(list)
    for pin in model.pins:
        pins_by_component[pin.component_id].append(pin)
        if pin.net_id:
            pins_by_net[pin.net_id].append(pin)

    comp_rate: dict[str, tuple[float, float, str]] = {}
    for comp in model.components:
        part_type = (comp.part_type or "").lower()
        if part_type in CONNECTOR_PART_TYPES or re.match(r"^(J|CN)\d", comp.ref_des or "", re.IGNORECASE):
            continue  # connector rated speed is handled separately
        text = " ".join([comp.description or "", comp.value or "", comp.part_number or "", comp.part_type or ""])
        data, freq, raw = parse_rate(text)
        if data or freq:
            comp_rate[comp.id] = (data, freq, raw)

    net_device_rate: dict[str, tuple[float, float, str]] = {}
    for net_id, pins in pins_by_net.items():
        best = (0.0, 0.0, "")
        for pin in pins:
            rate = comp_rate.get(pin.component_id)
            if rate and rate[0] > best[0]:
                best = rate
        net_device_rate[net_id] = best

    # clock sources (crystal / oscillator) -> frequency of their signal nets.
    clock_net_freq: dict[str, float] = {}
    for comp in model.components:
        part_type = (comp.part_type or "").lower()
        is_clock = part_type in CLOCK_PART_TYPES or re.match(r"^(X|Y)\d", comp.ref_des or "", re.IGNORECASE)
        if not is_clock:
            continue
        _, freq, _ = parse_rate(" ".join([comp.value or "", comp.description or "", comp.part_number or ""]))
        for pin in pins_by_component.get(comp.id, []):
            net = net_by_id.get(pin.net_id)
            if net is None or net.is_ground or net.is_power:
                continue
            clock_net_freq[net.id] = max(clock_net_freq.get(net.id, 0.0), freq)

    # series termination resistors: 2-pin R/FB bridging two different signal nets.
    series_terms: dict[str, list[HsTermination]] = defaultdict(list)
    series_net_ids: set[str] = set()
    series_signal_net_ids: set[str] = set()
    for comp in model.components:
        if not re.match(r"^(R|FB)\d", comp.ref_des or "", re.IGNORECASE):
            continue
        ohm = parse_ohm(comp.value or "")
        if ohm is None or ohm > 100:
            continue
        cpins = pins_by_component.get(comp.id, [])
        if len(cpins) != 2:
            continue
        net_ids = [p.net_id for p in cpins if p.net_id]
        if len(set(net_ids)) != 2:
            continue
        # A series termination sits *between* two signals - not a resistor to a rail.
        if not all(
            nid in net_by_id
            and not net_by_id[nid].is_ground
            and not _looks_like_rail(net_by_id[nid].display_name)
            for nid in net_ids
        ):
            continue
        names = [net_by_id[nid].display_name for nid in net_ids if nid in net_by_id]
        for nid in net_ids:
            series_net_ids.add(nid)
            if ohm > 0:
                series_signal_net_ids.add(nid)
            series_terms[nid].append(
                HsTermination(
                    ref_des=comp.ref_des,
                    value=comp.value,
                    kind="series",
                    net_a=names[0] if names else "",
                    net_b=names[1] if len(names) > 1 else "",
                    page=comp.page,
                )
            )

    # connector rated speed -> its signal nets.
    conn_rate: dict[str, tuple[float, str]] = {}
    for comp in model.components:
        part_type = (comp.part_type or "").lower()
        is_conn = part_type in CONNECTOR_PART_TYPES or re.match(r"^(J|CN)\d", comp.ref_des or "", re.IGNORECASE)
        if not is_conn:
            continue
        data, _, _ = parse_rate(" ".join([comp.description or "", comp.value or ""]))
        if data < DATA_MBPS_THRESHOLD:
            continue
        for pin in pins_by_component.get(comp.id, []):
            if pin.net_id:
                conn_rate[pin.net_id] = (data, comp.ref_des)

    # differential pair membership.
    diff_net_ids: set[str] = set()
    diff_notes: dict[str, str] = {}
    pair_groups: dict[str, dict[str, NetModel]] = defaultdict(dict)
    for net in model.nets:
        pair = diff_pair_of(net.display_name)
        if pair is None:
            continue
        base, sign = pair
        pair_groups[base][sign] = net
    for base, members in pair_groups.items():
        if "+" in members and "-" in members:
            for net in members.values():
                diff_net_ids.add(net.id)
            diff_notes[members["+"].id] = base

    return RuleContext(
        net_by_id=net_by_id,
        pins_by_net=dict(pins_by_net),
        component_by_id=component_by_id,
        comp_rate=comp_rate,
        net_device_rate=net_device_rate,
        clock_net_freq=clock_net_freq,
        series_terms=dict(series_terms),
        series_net_ids=series_net_ids,
        series_signal_net_ids=series_signal_net_ids,
        conn_rate=conn_rate,
        protection_net_ids=facts_like_protection,
        diff_net_ids=diff_net_ids,
        diff_notes=diff_notes,
    )


def _endpoints(ctx: RuleContext, net: NetModel) -> list[HsEndpoint]:
    endpoints: list[HsEndpoint] = []
    for pin in sorted(ctx.pins_by_net.get(net.id, []), key=lambda p: (natural_key(p.ref_des), natural_key(p.number))):
        comp = ctx.component_by_id.get(pin.component_id)
        endpoints.append(
            HsEndpoint(
                ref_des=pin.ref_des,
                pin_number=pin.number,
                pin_name=pin.name,
                pin_type=pin.type,
                part_type=comp.part_type if comp else "",
                page=pin.page,
            )
        )
    return endpoints


# ---- individual rules -----------------------------------------------------

def _rule_cadence(ctx: RuleContext, net: NetModel, out: HighSpeedNet) -> None:
    props = net.properties or {}
    lowered = {re.sub(r"[_\s-]+", " ", k.strip().lower()): v for k, v in props.items()}
    impedance = (lowered.get("impedance") or lowered.get("target impedance") or
                 lowered.get("differential impedance") or lowered.get("single ended impedance") or
                 lowered.get("zdiff") or lowered.get("z0"))
    property_source = lowered.get("impedance source", "cadence")
    net_class = lowered.get("net class") or lowered.get("class")
    diff = lowered.get("differential pair") or lowered.get("diff pair")
    hits = False
    if impedance:
        out.target_impedance = impedance
        out.impedance_control = True
        out.source = property_source
        out.confidence = _conf(out.confidence, "High")
        out.matched_by.append(f"{property_source}:Impedance={impedance}")
        hits = True
    if net_class:
        out.signal_class = net_class
        out.source = "cadence"
        out.confidence = _conf(out.confidence, "High")
        out.matched_by.append(f"cadence:NetClass={net_class}")
        hits = True
    if diff or lowered.get("differential impedance") or lowered.get("zdiff"):
        out.topology = "Differential"
        out.impedance_control = True
        out.source = "cadence"
        out.confidence = _conf(out.confidence, "High")
        out.matched_by.append(f"cadence:DiffPair={diff or 'differential impedance property'}")
        hits = True
    if lowered.get("single ended impedance") or lowered.get("z0"):
        out.topology = "Single-ended"
    if hits:
        net.is_high_speed = True


def _rule_protocol_name(ctx: RuleContext, net: NetModel, out: HighSpeedNet) -> None:
    name = net.display_name or ""
    for regex, signal_class, topology, target, tol, imp_req, rate in _COMPILED_PROTOCOLS:
        if not regex.search(name):
            continue
        out.signal_class = out.signal_class or signal_class
        out.topology = out.topology or topology
        if target and not out.target_impedance:
            out.target_impedance = target
            out.impedance_tolerance = tol
        if rate:
            out.rate_hint = out.rate_hint or rate
        if imp_req is not None:
            out.impedance_control = out.impedance_control or imp_req
        confidence = "High" if signal_class in HIGH_SPEED_CLASSES else "Medium"
        out.confidence = _conf(out.confidence, confidence)
        out.matched_by.append(f"name:{signal_class}")
        return


def _rule_pin_protocol(ctx: RuleContext, net: NetModel, out: HighSpeedNet) -> None:
    if out.signal_class:
        return
    hits = {}
    for pin in ctx.pins_by_net.get(net.id, []):
        for regex, signal_class, topology, target, tol, required, rate in _COMPILED_PROTOCOLS:
            if regex.search(pin.name or "") and signal_class in HIGH_SPEED_CLASSES:
                hits[signal_class] = (topology, target, tol, required, rate)
                break
    if len(hits) == 1:
        signal_class, (topology, target, tol, required, rate) = next(iter(hits.items()))
        out.signal_class, out.topology = signal_class, topology
        out.target_impedance = out.target_impedance or target
        out.impedance_tolerance = out.impedance_tolerance or tol
        out.impedance_control = out.impedance_control or bool(required)
        out.rate_hint = out.rate_hint or rate
        out.confidence = _conf(out.confidence, "Medium")
        out.matched_by.append(f"pin-name:{signal_class}（引脚协议名称线索，需核对接口功能）")
    elif len(hits) > 1:
        out.signal_class = "Unclassified (review)"
        out.matched_by.append("conflicting pin protocols:" + ",".join(hits))


def _rule_device_rate(ctx: RuleContext, net: NetModel, out: HighSpeedNet) -> None:
    rate = ctx.net_device_rate.get(net.id)
    if not rate or not rate[0]:
        return
    mbps, freq, raw = rate
    out.rate_hint = out.rate_hint or raw
    out.matched_by.append(f"device:{raw}")
    if mbps >= DATA_MBPS_THRESHOLD:
        out.impedance_control = True
        out.signal_class = out.signal_class or "High-speed (device rated)"
        out.confidence = _conf(out.confidence, "Medium")
    elif freq >= CLOCK_MHZ_THRESHOLD:
        out.confidence = _conf(out.confidence, "Medium")


def _rule_clock_source(ctx: RuleContext, net: NetModel, out: HighSpeedNet) -> None:
    freq = ctx.clock_net_freq.get(net.id)
    if not freq:
        return
    out.clock_mhz = freq
    out.signal_class = out.signal_class or "Clock"
    out.matched_by.append(f"clock:{freq:g}MHz")
    if freq >= CLOCK_MHZ_THRESHOLD:
        out.impedance_control = True
        out.target_impedance = out.target_impedance or "50Ω"
        out.impedance_tolerance = out.impedance_tolerance or "±10%"
        out.confidence = _conf(out.confidence, "Medium")
    else:
        # Low-frequency source may still drive a fast downstream clock: flag for review.
        if any(
            CLOCK_CONSUMER_RE.search(pin.name or "")
            for pin in ctx.pins_by_net.get(net.id, [])
        ):
            out.signal_class = out.signal_class or "Clock (review)"
            out.confidence = _conf(out.confidence, "Low")
            out.notes = out.notes or "时钟源频率低于阈值，下游可能倍频产生高速时钟，需确认。"


def _rule_series_termination(ctx: RuleContext, net: NetModel, out: HighSpeedNet) -> None:
    if net.id not in ctx.series_net_ids:
        return
    terms = ctx.series_terms.get(net.id, [])
    out.terminations.extend(terms)
    out.matched_by.append("series-R:" + ",".join(sorted({f"{t.ref_des}={t.value}" for t in terms})))
    # A series resistor is *evidence*, not a classification on its own.
    if out.signal_class:
        out.confidence = _conf(out.confidence, "Medium")
        out.notes = out.notes or "存在源端串阻（端接/匹配）。"


def _rule_connector_rating(ctx: RuleContext, net: NetModel, out: HighSpeedNet) -> None:
    entry = ctx.conn_rate.get(net.id)
    if not entry:
        return
    if out.signal_class in NON_IMPEDANCE_CLASSES:
        return  # a control/UART line on a high-speed connector is not itself impedance controlled
    mbps, ref = entry
    out.matched_by.append(f"connector:{ref}={mbps:g}Mbps")
    out.rate_hint = out.rate_hint or f"{mbps:g} Mbps (connector)"
    if out.topology == "Differential" or out.signal_class in HIGH_SPEED_CLASSES:
        out.impedance_control = True
        out.signal_class = out.signal_class or "High-speed link (connector)"
        out.confidence = _conf(out.confidence, "Medium")


def _rule_diff_pair(ctx: RuleContext, net: NetModel, out: HighSpeedNet) -> None:
    if net.id not in ctx.diff_net_ids:
        return
    out.topology = "Differential"
    out.matched_by.append("diff-pair")
    if not out.signal_class:
        out.signal_class = "Differential (unclassified)"
        out.target_impedance = out.target_impedance or "需确认介质：同轴 50Ω / STP 100Ω"
        out.impedance_tolerance = "±10%"
        out.notes = "识别为差分对但未能判定协议，需确认传输介质后确定差分阻抗。"
    out.impedance_control = True
    out.confidence = _conf(out.confidence, "Medium")


def _rule_unnamed_candidate(ctx: RuleContext, net: NetModel, out: HighSpeedNet) -> None:
    if out.signal_class:
        return
    if not re.match(r"^N\d{5,}", net.display_name or ""):
        return
    rate = ctx.net_device_rate.get(net.id, (0.0, 0.0, ""))[0]
    has_hint = (
        net.id in ctx.series_signal_net_ids
        or net.id in ctx.diff_net_ids
        or net.id in ctx.conn_rate
        or rate >= DATA_MBPS_THRESHOLD
    )
    if not has_hint:
        return
    out.signal_class = "Unclassified (review)"
    out.confidence = _conf(out.confidence, "Low")
    out.matched_by.append("unnamed")
    out.notes = "自动命名网络，可能承载高速信号，需人工确认。"


RULES: list[Rule] = [
    Rule("HS-CADENCE", 100, _rule_cadence),
    Rule("HS-NAME-PROTO", 90, _rule_protocol_name),
    Rule("HS-PIN-PROTO", 85, _rule_pin_protocol),
    Rule("HS-DEV-RATE", 80, _rule_device_rate),
    Rule("HS-CLOCK-SRC", 80, _rule_clock_source),
    Rule("HS-SERIES-R", 70, _rule_series_termination),
    Rule("HS-CONN-RATING", 70, _rule_connector_rating),
    Rule("HS-DIFFPAIR", 60, _rule_diff_pair),
    Rule("HS-UNNAMED", 20, _rule_unnamed_candidate),
]


# ---------------------------------------------------------------------------
# Public entry points
# ---------------------------------------------------------------------------

def classify_net_name(name: str) -> str | None:
    """Lightweight name-only classification (used by other modules)."""
    for regex, signal_class, *_ in _COMPILED_PROTOCOLS:
        if regex.search(name or ""):
            return signal_class
    return None


def is_high_speed_name(name: str) -> bool:
    signal_class = classify_net_name(name)
    if signal_class in HIGH_SPEED_CLASSES:
        return True
    return diff_pair_of(name) is not None


def _protection_net_ids(model: DesignModel, component_by_id: dict[str, ComponentModel]) -> set[str]:
    ids: set[str] = set()
    for net in model.nets:
        for member in net.members:
            comp = component_by_id.get(member.component_id)
            if comp is None:
                continue
            text = f"{comp.ref_des} {comp.value} {comp.part_number} {comp.description}"
            if PROTECTION_RE.search(text):
                ids.add(net.id)
                break
    return ids


def _merge_by_name(results: list[HighSpeedNet]) -> list[HighSpeedNet]:
    """A logical net can span pages (several NetModel entries). Merge for display."""
    groups: dict[str, HighSpeedNet] = {}
    for item in results:
        existing = groups.get(item.net)
        if existing is None:
            groups[item.net] = item
            continue
        # confidence picks the prevailing class/spec.
        if _CONF_ORDER.get(item.confidence, 0) > _CONF_ORDER.get(existing.confidence, 0):
            existing.signal_class = item.signal_class or existing.signal_class
            existing.target_impedance = item.target_impedance or existing.target_impedance
            existing.impedance_tolerance = item.impedance_tolerance or existing.impedance_tolerance
            existing.rate_hint = item.rate_hint or existing.rate_hint
        existing.signal_class = existing.signal_class or item.signal_class
        existing.target_impedance = existing.target_impedance or item.target_impedance
        existing.impedance_tolerance = existing.impedance_tolerance or item.impedance_tolerance
        existing.rate_hint = existing.rate_hint or item.rate_hint
        existing.skew_spec = existing.skew_spec or item.skew_spec
        existing.length_match_group = existing.length_match_group or item.length_match_group
        existing.notes = existing.notes or item.notes
        existing.clock_mhz = max(existing.clock_mhz or 0.0, item.clock_mhz or 0.0) or None
        existing.confidence = _conf(existing.confidence, item.confidence)
        existing.impedance_control = existing.impedance_control or item.impedance_control
        existing.is_high_speed = existing.is_high_speed or item.is_high_speed
        if item.topology == "Differential":
            existing.topology = "Differential"
        if item.source == "cadence":
            existing.source = "cadence"
        for reason in item.matched_by:
            if reason not in existing.matched_by:
                existing.matched_by.append(reason)
        seen_terms = {(t.ref_des, t.value, t.net_a, t.net_b) for t in existing.terminations}
        for term in item.terminations:
            key = (term.ref_des, term.value, term.net_a, term.net_b)
            if key not in seen_terms:
                seen_terms.add(key)
                existing.terminations.append(term)
        seen_eps = {(e.ref_des, e.pin_number) for e in existing.endpoints}
        for endpoint in item.endpoints:
            key = (endpoint.ref_des, endpoint.pin_number)
            if key not in seen_eps:
                seen_eps.add(key)
                existing.endpoints.append(endpoint)
        existing.pages = sorted(set(existing.pages) | set(item.pages))
        existing.evidence = "; ".join(existing.matched_by)[:800]
    return list(groups.values())


def classify(model: DesignModel, impedance_rules: list[dict] | None = None, rule_source: str = "builtin advisory rules") -> HighSpeedReport:
    component_by_id = {c.id: c for c in model.components}
    protection_net_ids = _protection_net_ids(model, component_by_id)
    ctx = _collect_context(model, protection_net_ids)

    results: list[HighSpeedNet] = []
    for net in model.nets:
        if net.is_ground or _looks_like_rail(net.display_name):
            continue
        out = HighSpeedNet(net=net.display_name, net_id=net.id)
        for rule in sorted(RULES, key=lambda r: -r.priority):
            rule.apply(ctx, net, out)

        annotation_kinds = {v.topology for a in model.annotations if _associated(a, net) and
                            (not a.source.startswith("pdf") or a.human_reviewed)
                            for v in parse_impedance(a.text, property_value=a.source == "pdf-reviewed" and bool(a.net_names), allow_bare=False) if v.topology}
        named_values = parse_impedance(net.display_name)
        annotation_kinds.update(v.topology for v in named_values if v.topology)
        if named_values:
            out.impedance_control = True
            out.matched_by.append("net-name impedance annotation")
        if not out.topology and len(annotation_kinds) == 1:
            out.topology = annotation_kinds.pop()
            out.matched_by.append("drawing annotation topology")

        is_hs = (
            out.impedance_control
            or out.signal_class in HIGH_SPEED_CLASSES
            or (out.clock_mhz or 0) >= CLOCK_MHZ_THRESHOLD
            or out.signal_class.startswith("High-speed")
        )
        has_annotation = bool(named_values) or any(_associated(a, net) and parse_impedance(a.text,
                             property_value=a.source == "pdf-reviewed" and a.human_reviewed and bool(a.net_names), allow_bare=False) for a in model.annotations)
        has_project_rule = any(re.search(r["netPattern"], net.display_name, re.I) and
                               (not r.get("pages") or net.page in r["pages"]) for r in impedance_rules or [])
        rate_notes = [a.text for a in model.annotations if _associated(a, net) and
                      (not a.source.startswith("pdf") or a.human_reviewed)]
        rate_props = [v for k, v in net.properties.items() if k.lower().replace("_", " ") in
                      {"signal rate", "data rate", "design rate", "signal clock", "clock frequency"}]
        annotated_rate = any(any(parse_signal_rate(text)) for text in [*rate_notes, *rate_props])
        if not is_hs and not out.signal_class and not has_annotation and not has_project_rule and not annotated_rate:
            continue
        if has_annotation or has_project_rule:
            out.impedance_control = True
            is_hs = True

        out.is_high_speed = is_hs or out.signal_class.startswith("Unclassified")
        out.endpoints = _endpoints(ctx, net)
        out.pages = sorted({net.page} | {p.page for p in ctx.pins_by_net.get(net.id, []) if p.page})
        out.topology = out.topology or "Single-ended"
        out.skew_spec = skew_spec_for(out.signal_class, out.topology)
        if out.impedance_control or out.topology == "Differential":
            out.length_match_group = length_group_key(net.display_name)
        out.evidence = "; ".join(out.matched_by)[:800]

        # annotate the model so design.json carries the summary fields.
        net.is_high_speed = out.is_high_speed
        net.signal_class = out.signal_class
        net.topology = out.topology
        net.target_impedance = out.target_impedance
        net.impedance_control = out.impedance_control
        net.length_match_group = out.length_match_group

        results.append(out)

    # Keep same-name nets on separate pages independent. Neither annotation nor
    # a display grouping proves cross-page electrical or constraint identity.
    results.sort(key=lambda item: (natural_key(item.signal_class), natural_key(item.net)))

    class_counts: dict[str, int] = defaultdict(int)
    for item in results:
        if item.signal_class:
            class_counts[item.signal_class] += 1

    summary = {
        "highSpeedCount": sum(1 for r in results if r.is_high_speed and not r.signal_class.startswith("Unclassified")),
        "differentialPairCount": sum(1 for r in results if r.topology == "Differential") // 2,
        "impedanceControlCount": sum(1 for r in results if r.impedance_control),
        "reviewCount": sum(1 for r in results if r.signal_class.startswith("Unclassified") or r.signal_class.endswith("(review)")),
        "totalCount": len(results),
    }

    report = HighSpeedReport(
        rule_source=rule_source,
        design_id=model.design_id,
        generated_at=datetime.now(timezone.utc),
        clock_mhz_threshold=CLOCK_MHZ_THRESHOLD,
        data_mbps_threshold=DATA_MBPS_THRESHOLD,
        summary=dict(summary),
        class_counts=dict(class_counts),
        nets=results,
    )
    audit(model, report, impedance_rules)
    return report


def write_highspeed(report: HighSpeedReport, out_dir: Path) -> None:
    out_dir.mkdir(parents=True, exist_ok=True)
    payload = report.model_dump(by_alias=True, mode="json")
    (out_dir / "highspeed.json").write_text(
        json.dumps(payload, ensure_ascii=False, indent=2),
        encoding="utf-8",
    )
