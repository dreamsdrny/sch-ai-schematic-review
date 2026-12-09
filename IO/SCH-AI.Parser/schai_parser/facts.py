from __future__ import annotations

import json
import re
from collections import defaultdict
from datetime import datetime, timezone
from pathlib import Path

from .highspeed import is_high_speed_name
from .models import (
    ComponentModel,
    DesignFacts,
    DesignModel,
    FactClock,
    FactComponent,
    FactConnector,
    FactDiffPair,
    FactJtagPin,
    FactPowerRail,
    FactReset,
    FactTestPoint,
    NetModel,
    PinModel,
)
from .normalizer import is_ground_name, is_power_name, natural_key
from .electrical import is_reference, differential_pairs, diff_pair_of

PROTECTION_RE = re.compile(r"TVS|ESD|VARISTOR|GDT|SURGE|MOV|SIDACTOR", re.IGNORECASE)
CLOCK_RE = re.compile(r"CRYSTAL|XTAL|\bOSC|OSCILLATOR|TCXO|VCXO|\bXO\b|CLOCK", re.IGNORECASE)
OSCILLATOR_RE = re.compile(r"OSC|OSCILLATOR|TCXO|VCXO|\bXO\b", re.IGNORECASE)
REGULATOR_RE = re.compile(
    r"\b(?:LDO|BUCK|BOOST|DCDC|DC-DC|REGULATOR|REG|PMIC|SWITCHER|DC/DC)\b|"
    r"\b(?:VOLTAGE|POWER)\s+CONVERTER\b|稳压|降压|升压|电源转换",
    re.IGNORECASE,
)
REGULATOR_PART_RE = re.compile(r"\b(?:AMS1117|LM(?:1117|317|337|2596|2576|7805|7812)|"
                               r"TPS(?:7[AB]\d+|7\d+|54\d+|56\d+)|MP(?:1584|2307))\w*\b", re.I)
NON_REGULATOR_RE = re.compile(r"\b(?:OP[ -]?AMP|AMPLIFIER|COMPARATOR|ADC|DAC)\b|运放|比较器", re.I)
DDR_RE = re.compile(r"DDR|LPDDR|SDRAM", re.IGNORECASE)
ETHERNET_RE = re.compile(r"\bPHY\b|RGMII|RMII|GMII|SGMII|MDIO|MDC|ETHERNET|\bETH\b", re.IGNORECASE)
RESET_NET_RE = re.compile(r"(?:^|[_\-/])RST(?:$|[_\-/0-9])|RESET|NRST|SYS_RESET|N_RESET", re.IGNORECASE)
JTAG_PIN_RE = re.compile(r"\b(TRST|TDI|TMS|TCK|TDO)\b", re.IGNORECASE)
VOLTAGE_RE = re.compile(r"(\d+(?:\.\d+)?V\d*|\d+V\d*)", re.IGNORECASE)

DIFF_SUFFIXES = (
    ("_DP", "_DN"),
    ("_P", "_N"),
    ("_TX+", "_TX-"),
    ("_RX+", "_RX-"),
    ("+", "-"),
)


def _text(component: ComponentModel) -> str:
    return " ".join(
        [
            component.ref_des or "",
            component.value or "",
            component.part_number or "",
            component.description or "",
            component.part_type or "",
        ]
    )


def _ref(ref_des: str, prefix: str) -> bool:
    return is_reference(ref_des, prefix)


def is_regulator(component: ComponentModel) -> bool:
    text = _text(component).replace("_", " ")
    if NON_REGULATOR_RE.search(text):
        return False
    if REGULATOR_RE.search(text):
        return True
    if REGULATOR_PART_RE.search(" ".join((component.value, component.part_number))):
        return True
    return _ref(component.ref_des, "VR")


def is_clock(component: ComponentModel) -> bool:
    if _ref(component.ref_des, "X") or _ref(component.ref_des, "Y"):
        return True
    return bool(CLOCK_RE.search(_text(component)))


def is_protection(component: ComponentModel) -> bool:
    ref = (component.ref_des or "").upper()
    if ref.startswith("RV") or ref.startswith("MOV"):
        return True
    return bool(PROTECTION_RE.search(_text(component)))


def is_connector(component: ComponentModel) -> bool:
    ref = (component.ref_des or "").upper()
    if ref.startswith("J") or ref.startswith("CN"):
        return True
    return ref.startswith("P") and component.pin_count >= 2 and not component.is_ic


def is_test_point(component: ComponentModel) -> bool:
    return (component.ref_des or "").upper().startswith("TP")


def voltage_of(name: str) -> str:
    match = VOLTAGE_RE.search(name or "")
    if not match:
        return ""
    raw = match.group(1).upper()
    return raw




def extract_facts(model: DesignModel) -> DesignFacts:
    components = model.components
    pins = model.pins
    nets = model.nets

    component_by_id = {component.id: component for component in components}
    net_by_id = {net.id: net for net in nets}

    pins_by_component: dict[str, list[PinModel]] = defaultdict(list)
    for pin in pins:
        pins_by_component[pin.component_id].append(pin)

    components_by_net: dict[str, dict[str, ComponentModel]] = defaultdict(dict)
    for net in nets:
        for member in net.members:
            component = component_by_id.get(member.component_id)
            if component is not None:
                components_by_net[net.id][component.id] = component

    power_rails = _power_rails(nets, components_by_net)
    connectors = _connectors(components, pins_by_component, net_by_id)
    clocks = _clocks(components, pins_by_component, net_by_id, components_by_net)
    protection = _protection(components, pins_by_component, net_by_id)
    resets = _resets(nets, components_by_net, pins_by_component, net_by_id)
    jtag_pins = _jtag_pins(pins, net_by_id, components_by_net, pins_by_component)
    test_points = _test_points(components, pins_by_component, net_by_id)
    differential_pairs = _differential_pairs(nets)
    ddr_refs = _matching_refs(components, DDR_RE)
    ethernet_refs = _matching_refs(components, ETHERNET_RE)

    summary = {
        "powerRailCount": len(power_rails),
        "connectorCount": len(connectors),
        "clockCount": len(clocks),
        "protectionCount": len(protection),
        "resetNetCount": len(resets),
        "jtagPinCount": len(jtag_pins),
        "testPointCount": len(test_points),
        "differentialPairCount": len(differential_pairs),
        "ddrCount": len(ddr_refs),
        "ethernetCount": len(ethernet_refs),
    }

    return DesignFacts(
        design_id=model.design_id,
        generated_at=datetime.now(timezone.utc),
        power_rails=power_rails,
        connectors=connectors,
        clocks=clocks,
        protection=protection,
        resets=resets,
        jtag_pins=jtag_pins,
        test_points=test_points,
        differential_pairs=differential_pairs,
        ddr_refs=ddr_refs,
        ethernet_refs=ethernet_refs,
        summary=summary,
    )


def _power_rails(
    nets: list[NetModel],
    components_by_net: dict[str, dict[str, ComponentModel]],
) -> list[FactPowerRail]:
    rails: list[FactPowerRail] = []
    for net in nets:
        if not net.is_power or net.is_ground:
            continue
        members = list(components_by_net.get(net.id, {}).values())
        caps = _sorted_refs(c.ref_des for c in members if _ref(c.ref_des, "C"))
        ics = _sorted_refs(c.ref_des for c in members if c.is_ic)
        sources = _sorted_refs(c.ref_des for c in members if is_regulator(c))
        known = {c.ref_des for c in members if _ref(c.ref_des, "C") or c.is_ic or is_regulator(c)}
        others = _sorted_refs({c.ref_des for c in members} - known)
        rails.append(
            FactPowerRail(
                net_id=net.id,
                net=net.display_name,
                voltage=voltage_of(net.display_name),
                source_refs=sources,
                load_ics=ics,
                decoupling_caps=caps,
                other_refs=others,
                pin_count=net.pin_count,
                page=net.page,
            )
        )
    rails.sort(key=lambda rail: natural_key(rail.net))
    return rails


def _connectors(
    components: list[ComponentModel],
    pins_by_component: dict[str, list[PinModel]],
    net_by_id: dict[str, NetModel],
) -> list[FactConnector]:
    connectors: list[FactConnector] = []
    for component in components:
        if not is_connector(component):
            continue
        component_pins = pins_by_component.get(component.id, [])
        nets: set[str] = set()
        high_speed_nets: set[str] = set()
        gnd_pins = 0
        unconnected: list[str] = []
        for pin in component_pins:
            net = net_by_id.get(pin.net_id) if pin.net_id else None
            if net is not None:
                nets.add(net.display_name)
                if net.is_high_speed or is_high_speed_name(net.display_name):
                    high_speed_nets.add(net.display_name)
                if net.is_ground or pin.is_ground:
                    gnd_pins += 1
            elif not pin.is_no_connect:
                unconnected.append(pin.number or pin.name)
        ordered_nets = sorted(nets, key=natural_key)
        connectors.append(
            FactConnector(
                component_id=component.id,
                ref_des=component.ref_des,
                value=component.value,
                pin_count=component.pin_count or len(component_pins),
                gnd_pins=gnd_pins,
                nets=ordered_nets,
                high_speed_nets=sorted(high_speed_nets, key=natural_key),
                unconnected_pins=sorted(unconnected, key=natural_key),
                page=component.page,
            )
        )
    connectors.sort(key=lambda connector: natural_key(connector.ref_des))
    return connectors


def _clocks(
    components: list[ComponentModel],
    pins_by_component: dict[str, list[PinModel]],
    net_by_id: dict[str, NetModel],
    components_by_net: dict[str, dict[str, ComponentModel]],
) -> list[FactClock]:
    clocks: list[FactClock] = []
    for component in components:
        if not is_clock(component):
            continue
        output_nets: set[str] = set()
        for pin in pins_by_component.get(component.id, []):
            net = net_by_id.get(pin.net_id) if pin.net_id else None
            if net is None or net.is_ground:
                continue
            output_nets.add(net.display_name)
        ordered = sorted(output_nets, key=natural_key)
        load_caps: set[str] = set()
        targets: set[str] = set()
        for net_name in ordered:
            for net in net_by_id.values():
                if net.display_name != net_name:
                    continue
                for member in components_by_net.get(net.id, {}).values():
                    if _ref(member.ref_des, "C"):
                        load_caps.add(member.ref_des)
                    elif member.is_ic and member.ref_des != component.ref_des:
                        targets.add(member.ref_des)
        clocks.append(
            FactClock(
                component_id=component.id,
                ref_des=component.ref_des,
                value=component.value or component.part_number,
                kind="oscillator" if OSCILLATOR_RE.search(_text(component)) else "crystal",
                output_nets=ordered,
                load_caps=_sorted_refs(load_caps),
                target_refs=_sorted_refs(targets),
                page=component.page,
            )
        )
    clocks.sort(key=lambda clock: natural_key(clock.ref_des))
    return clocks


def _protection(
    components: list[ComponentModel],
    pins_by_component: dict[str, list[PinModel]],
    net_by_id: dict[str, NetModel],
) -> list[FactComponent]:
    protection: list[FactComponent] = []
    for component in components:
        if not is_protection(component):
            continue
        nets = {
            net_by_id[pin.net_id].display_name
            for pin in pins_by_component.get(component.id, [])
            if pin.net_id and pin.net_id in net_by_id
        }
        protection.append(
            FactComponent(
                component_id=component.id,
                ref_des=component.ref_des,
                value=component.value,
                part_number=component.part_number,
                description=component.description,
                kind="protection",
                nets=sorted(nets, key=natural_key),
                page=component.page,
            )
        )
    protection.sort(key=lambda item: natural_key(item.ref_des))
    return protection


def _resets(
    nets: list[NetModel],
    components_by_net: dict[str, dict[str, ComponentModel]],
    pins_by_component: dict[str, list[PinModel]],
    net_by_id: dict[str, NetModel],
) -> list[FactReset]:
    resets: list[FactReset] = []
    for net in nets:
        if not RESET_NET_RE.search(net.display_name or ""):
            continue
        members = list(components_by_net.get(net.id, {}).values())
        pull_up: set[str] = set()
        pull_down: set[str] = set()
        series: set[str] = set()
        caps: set[str] = set()
        receivers: set[str] = set()
        for member in members:
            if _ref(member.ref_des, "R"):
                for pin in pins_by_component.get(member.id, []):
                    if not pin.net_id or pin.net_id == net.id:
                        continue
                    other = net_by_id.get(pin.net_id)
                    if other is None:
                        continue
                    if other.is_power and not other.is_ground:
                        pull_up.add(member.ref_des)
                    elif other.is_ground:
                        pull_down.add(member.ref_des)
                    else:
                        series.add(member.ref_des)
            elif _ref(member.ref_des, "C"):
                for pin in pins_by_component.get(member.id, []):
                    other = net_by_id.get(pin.net_id) if pin.net_id else None
                    if other is not None and other.is_ground:
                        caps.add(member.ref_des)
            else:
                receivers.add(member.ref_des)
        resets.append(
            FactReset(
                net_id=net.id,
                net=net.display_name,
                receivers=_sorted_refs(receivers),
                pull_up=_sorted_refs(pull_up),
                pull_down=_sorted_refs(pull_down),
                series_resistors=_sorted_refs(series),
                caps_to_gnd=_sorted_refs(caps),
                page=net.page,
            )
        )
    resets.sort(key=lambda reset: natural_key(reset.net))
    return resets


def _jtag_pins(
    pins: list[PinModel],
    net_by_id: dict[str, NetModel],
    components_by_net: dict[str, dict[str, ComponentModel]],
    pins_by_component: dict[str, list[PinModel]],
) -> list[FactJtagPin]:
    result: list[FactJtagPin] = []
    seen: set[tuple[str, str, str]] = set()
    for pin in pins:
        if not pin.name or not JTAG_PIN_RE.search(pin.name):
            continue
        key = (pin.ref_des, pin.number, pin.name)
        if key in seen:
            continue
        seen.add(key)
        net = net_by_id.get(pin.net_id) if pin.net_id else None
        pull = ""
        if net is not None:
            for member in components_by_net.get(net.id, {}).values():
                if not _ref(member.ref_des, "R"):
                    continue
                for candidate in pins_by_component.get(member.id, []):
                    if not candidate.net_id or candidate.net_id == net.id:
                        continue
                    other = net_by_id.get(candidate.net_id)
                    if other is None:
                        continue
                    if other.is_power and not other.is_ground:
                        pull = "pull-up"
                    elif other.is_ground:
                        pull = "pull-down"
        result.append(
            FactJtagPin(
                component_id=pin.component_id,
                pin_id=pin.id,
                ref_des=pin.ref_des,
                pin_number=pin.number,
                pin_name=pin.name,
                net=net.display_name if net is not None else "",
                pull=pull,
                page=pin.page,
            )
        )
    result.sort(key=lambda item: (natural_key(item.ref_des), natural_key(item.pin_number)))
    return result


def _test_points(
    components: list[ComponentModel],
    pins_by_component: dict[str, list[PinModel]],
    net_by_id: dict[str, NetModel],
) -> list[FactTestPoint]:
    test_points: list[FactTestPoint] = []
    ground_points: list[ComponentModel] = []
    for component in components:
        if not is_test_point(component):
            continue
        net_name = ""
        is_ground_point = False
        for pin in pins_by_component.get(component.id, []):
            net = net_by_id.get(pin.net_id) if pin.net_id else None
            if net is None:
                continue
            net_name = net.display_name
            if net.is_ground:
                is_ground_point = True
            break
        if is_ground_point:
            ground_points.append(component)
        test_points.append(
            FactTestPoint(component_id=component.id, ref_des=component.ref_des, net=net_name, page=component.page)
        )

    for test_point in test_points:
        source = next(
            (component for component in components if component.ref_des == test_point.ref_des),
            None,
        )
        if source is None or not ground_points:
            continue
        nearest = min(
            ground_points,
            key=lambda ground: _distance(source, ground),
        )
        test_point.near_ground_tp = nearest.ref_des
    test_points.sort(key=lambda item: natural_key(item.ref_des))
    return test_points


def _differential_pairs(nets: list[NetModel]) -> list[FactDiffPair]:
    pairs: list[FactDiffPair] = []
    for positive, negative in differential_pairs(nets):
        base = diff_pair_of(positive.display_name)[0]
        pairs.append(
            FactDiffPair(
                base=base,
                positive_id=positive.id,
                negative_id=negative.id,
                positive=positive.display_name,
                negative=negative.display_name,
                page=positive.page,
            )
        )
    pairs.sort(key=lambda pair: natural_key(pair.base))
    return pairs


def _matching_refs(components: list[ComponentModel], pattern: re.Pattern[str]) -> list[str]:
    refs = [component.ref_des for component in components if pattern.search(_text(component))]
    return _sorted_refs(refs)


def _sorted_refs(refs) -> list[str]:
    unique = {ref for ref in refs if ref}
    return sorted(unique, key=natural_key)


def _distance(left: ComponentModel, right: ComponentModel) -> int:
    dx = (left.location_x or 0) - (right.location_x or 0)
    dy = (left.location_y or 0) - (right.location_y or 0)
    return dx * dx + dy * dy


def write_facts(facts: DesignFacts, out_dir: Path) -> None:
    out_dir.mkdir(parents=True, exist_ok=True)
    payload = facts.model_dump(by_alias=True, mode="json")
    (out_dir / "facts.json").write_text(
        json.dumps(payload, ensure_ascii=False, indent=2),
        encoding="utf-8",
    )


def read_facts(path: Path) -> dict:
    if not path.exists():
        return {}
    return json.loads(path.read_text(encoding="utf-8"))
