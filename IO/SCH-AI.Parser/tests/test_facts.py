from __future__ import annotations

import pytest

from schai_parser.analysis import analyze
from schai_parser.facts import extract_facts, is_regulator
from schai_parser.models import (
    ComponentModel,
    DesignModel,
    NetMemberModel,
    NetModel,
    PinModel,
)


def _pin(component_id, ref, number, name, net_id, net_name, *, power=False, ground=False):
    return PinModel(
        id=f"{component_id}/{number}",
        component_id=component_id,
        ref_des=ref,
        page="P1",
        number=number,
        name=name,
        net_id=net_id,
        net_name=net_name,
        is_power=power,
        is_ground=ground,
    )


def _member(component_id, ref, number, name):
    return NetMemberModel(
        component_id=component_id, ref_des=ref, pin_number=number, pin_name=name, page="P1"
    )


def _model() -> DesignModel:
    components = [
        ComponentModel(id="d:U1", ref_des="U1", value="MCU", is_ic=True, pin_count=8, page="P1"),
        ComponentModel(id="d:C1", ref_des="C1", value="100nF", pin_count=2, page="P1"),
        ComponentModel(id="d:X1", ref_des="X1", value="25MHz", pin_count=2, page="P1"),
        ComponentModel(id="d:J1", ref_des="J1", value="CONN", pin_count=4, page="P1"),
        ComponentModel(id="d:R1", ref_des="R1", value="10k", pin_count=2, page="P1"),
        ComponentModel(id="d:D1", ref_des="D1", description="TVS", pin_count=2, page="P1"),
        ComponentModel(id="d:TP1", ref_des="TP1", pin_count=1, page="P1"),
        ComponentModel(id="d:TP2", ref_des="TP2", pin_count=1, page="P1"),
    ]

    pins = [
        _pin("d:U1", "U1", "1", "VDD", "d:NET:VDD_3V3", "VDD_3V3", power=True),
        _pin("d:U1", "U1", "2", "GND", "d:NET:GND", "GND", ground=True),
        _pin("d:U1", "U1", "3", "NRST", "d:NET:RST_N", "RST_N"),
        _pin("d:U1", "U1", "4", "XIN", "d:NET:CLK_IN", "CLK_IN"),
        _pin("d:U1", "U1", "5", "DP", "d:NET:USB_DP", "USB_DP"),
        _pin("d:U1", "U1", "6", "DM", "d:NET:USB_DN", "USB_DN"),
        _pin("d:C1", "C1", "1", "1", "d:NET:VDD_3V3", "VDD_3V3"),
        _pin("d:C1", "C1", "2", "2", "d:NET:GND", "GND", ground=True),
        _pin("d:X1", "X1", "1", "1", "d:NET:CLK_IN", "CLK_IN"),
        _pin("d:X1", "X1", "2", "2", "d:NET:GND", "GND", ground=True),
        _pin("d:J1", "J1", "1", "1", "d:NET:USB_DP", "USB_DP"),
        _pin("d:J1", "J1", "2", "2", "d:NET:USB_DN", "USB_DN"),
        _pin("d:J1", "J1", "3", "3", "d:NET:TVS_N", "TVS_N"),
        _pin("d:J1", "J1", "4", "4", "", ""),
        _pin("d:R1", "R1", "1", "1", "d:NET:RST_N", "RST_N"),
        _pin("d:R1", "R1", "2", "2", "d:NET:VDD_3V3", "VDD_3V3", power=True),
        _pin("d:D1", "D1", "1", "1", "d:NET:TVS_N", "TVS_N"),
        _pin("d:D1", "D1", "2", "2", "d:NET:GND", "GND", ground=True),
        _pin("d:TP1", "TP1", "1", "1", "d:NET:RST_N", "RST_N"),
        _pin("d:TP2", "TP2", "1", "1", "d:NET:GND", "GND", ground=True),
    ]

    nets = [
        NetModel(
            id="d:NET:VDD_3V3",
            display_name="VDD_3V3",
            page="P1",
            is_power=True,
            pin_count=3,
            members=[
                _member("d:U1", "U1", "1", "VDD"),
                _member("d:C1", "C1", "1", "1"),
                _member("d:R1", "R1", "2", "2"),
            ],
        ),
        NetModel(
            id="d:NET:GND",
            display_name="GND",
            page="P1",
            is_ground=True,
            pin_count=4,
            members=[
                _member("d:U1", "U1", "2", "GND"),
                _member("d:C1", "C1", "2", "2"),
                _member("d:X1", "X1", "2", "2"),
                _member("d:D1", "D1", "2", "2"),
                _member("d:TP2", "TP2", "1", "1"),
            ],
        ),
        NetModel(
            id="d:NET:RST_N",
            display_name="RST_N",
            page="P1",
            pin_count=3,
            members=[
                _member("d:U1", "U1", "3", "NRST"),
                _member("d:R1", "R1", "1", "1"),
                _member("d:TP1", "TP1", "1", "1"),
            ],
        ),
        NetModel(
            id="d:NET:CLK_IN",
            display_name="CLK_IN",
            page="P1",
            pin_count=2,
            members=[
                _member("d:X1", "X1", "1", "1"),
                _member("d:U1", "U1", "4", "XIN"),
            ],
        ),
        NetModel(
            id="d:NET:USB_DP",
            display_name="USB_DP",
            page="P1",
            pin_count=2,
            members=[
                _member("d:J1", "J1", "1", "1"),
                _member("d:U1", "U1", "5", "DP"),
            ],
        ),
        NetModel(
            id="d:NET:USB_DN",
            display_name="USB_DN",
            page="P1",
            pin_count=2,
            members=[
                _member("d:J1", "J1", "2", "2"),
                _member("d:U1", "U1", "6", "DM"),
            ],
        ),
        NetModel(
            id="d:NET:TVS_N",
            display_name="TVS_N",
            page="P1",
            pin_count=2,
            members=[
                _member("d:J1", "J1", "3", "3"),
                _member("d:D1", "D1", "1", "1"),
            ],
        ),
    ]

    return DesignModel(
        design_id="demo-design",
        name="Demo",
        pages=[],
        components=components,
        pins=pins,
        nets=nets,
    )


def test_extract_facts_core_tables() -> None:
    facts = extract_facts(_model())

    rail = next(r for r in facts.power_rails if r.net == "VDD_3V3")
    assert rail.decoupling_caps == ["C1"]
    assert rail.load_ics == ["U1"]
    assert rail.voltage == "3V3"

    assert [c.ref_des for c in facts.clocks] == ["X1"]
    assert facts.clocks[0].output_nets == ["CLK_IN"]
    assert facts.clocks[0].target_refs == ["U1"]

    connector = next(c for c in facts.connectors if c.ref_des == "J1")
    assert connector.unconnected_pins == ["4"]
    assert "USB_DP" in connector.high_speed_nets

    reset = next(r for r in facts.resets if r.net == "RST_N")
    assert reset.pull_up == ["R1"]

    assert any(tp.ref_des == "TP1" and tp.near_ground_tp == "TP2" for tp in facts.test_points)

    pair = next(p for p in facts.differential_pairs if p.base == "USB")
    assert pair.positive == "USB_DP"
    assert pair.negative == "USB_DN"

    assert [p.ref_des for p in facts.protection] == ["D1"]


def test_fact_findings_via_analyze() -> None:
    model = _model()
    analysis = analyze(model)

    rule_ids = {finding.rule_id for finding in analysis.findings}
    assert "PWR-002" not in rule_ids
    assert "CON-001" in rule_ids
    assert "RST-001" not in rule_ids


@pytest.mark.parametrize("part", ["LM358", "LM393", "TPS22918", "MP1234", "ADC_CONVERTER"])
def test_non_regulators_not_inferred_from_vendor_prefix(part):
    assert not is_regulator(ComponentModel(ref_des="U1", value=part, is_ic=True))


@pytest.mark.parametrize("part", ["LM317", "AMS1117-3.3", "TPS7A4700", "MP1584EN", "BUCK REGULATOR"])
def test_known_regulator_or_explicit_type(part):
    assert is_regulator(ComponentModel(ref_des="U1", value=part, is_ic=True))


def test_lm358_does_not_hide_missing_power_source():
    model = _model()
    model.components[0].value = "LM358"
    facts = extract_facts(model)
    assert facts.power_rails[0].source_refs == []
    finding = next(f for f in analyze(model, facts).findings if f.rule_id == "PWR-001")
    assert finding.net_id == "d:NET:VDD_3V3"


def test_all_fact_finding_references_are_real_model_ids_and_old_facts_resolve():
    model = _model()
    model.pins = [p for p in model.pins if p.component_id != "d:X1"]
    model.components.append(ComponentModel(id="d:TP3", ref_des="TP3", page="P1"))
    model.pins.append(_pin("d:U1", "U1", "10", "TDI", "", ""))
    model.components = [c for c in model.components if c.ref_des != "R1"]
    facts = extract_facts(model)
    for legacy in (False, True):
        if legacy:
            for item in [*facts.power_rails, *facts.resets]:
                item.net_id = ""
            for item in [*facts.clocks, *facts.connectors]:
                item.component_id = ""
        findings = analyze(model, facts).findings
        assert {"PWR-001", "CLK-001", "CON-001", "RST-001", "TP-001", "JTAG-001"} <= {f.rule_id for f in findings}
        net_ids = {n.id for n in model.nets}
        component_ids = {c.id for c in model.components}
        pin_ids = {p.id for p in model.pins}
        assert all(f.net_id is None or f.net_id in net_ids for f in findings)
        assert all(f.component_id is None or f.component_id in component_ids for f in findings)
        assert all(f.pin_id is None or f.pin_id in pin_ids for f in findings)
        assert next(f for f in findings if f.rule_id == "CLK-001").component_id == "d:X1"
        assert next(f for f in findings if f.rule_id == "CON-001").component_id == "d:J1"


def test_connector_is_not_a_decoupling_capacitor():
    model = _model()
    model.components[1].ref_des = "CN1"
    for net in model.nets:
        for member in net.members:
            if member.component_id == "d:C1":
                member.ref_des = "CN1"
    assert not extract_facts(model).power_rails[0].decoupling_caps
    assert any(f.rule_id == "IC-003" for f in analyze(model).findings)
