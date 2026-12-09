from __future__ import annotations

from schai_parser.highspeed import (
    classify,
    length_group_key,
    parse_ohm,
    parse_rate,
)
from schai_parser.models import (
    ComponentModel,
    DesignModel,
    NetMemberModel,
    NetModel,
    PinModel,
)


def _pin(component_id, ref, number, name, net_id):
    return PinModel(
        id=f"{component_id}/{number}",
        component_id=component_id,
        ref_des=ref,
        page="P1",
        number=number,
        name=name,
        net_id=net_id,
        net_name=net_id,
    )


def _net(net_id, name, *members):
    return NetModel(
        id=net_id,
        display_name=name,
        page="P1",
        pin_count=len(members),
        members=[NetMemberModel(component_id=c, ref_des=r, pin_number=n, pin_name=n, page="P1")
                 for c, r, n in members],
    )


def _model() -> DesignModel:
    components = [
        ComponentModel(id="d:U1", ref_des="U1", value="MCU", part_type="MCU",
                       description="IC,MCU,500MHZ", is_ic=True, pin_count=8, page="P1"),
        ComponentModel(id="d:U2", ref_des="U2", value="PHY", part_type="Communication_IC",
                       description="IC,PHY,1000BASE-T1", is_ic=True, pin_count=8, page="P1"),
        ComponentModel(id="d:J1", ref_des="J1", value="BTB", part_type="BTB",
                       description="CONN 40POS 16Gbps", pin_count=40, page="P1"),
        ComponentModel(id="d:X1", ref_des="X1", value="25MHz", part_type="OSC", pin_count=4, page="P1"),
        ComponentModel(id="d:R1", ref_des="R1", value="22R", part_type="RES_SMD", pin_count=2, page="P1"),
        ComponentModel(id="d:R2", ref_des="R2", value="10R", part_type="RES_SMD", pin_count=2, page="P1"),
    ]

    pins = [
        _pin("d:U1", "U1", "1", "ETH_P", "d:ETH_OUT_P"),
        _pin("d:U2", "U2", "1", "MDI_P", "d:ETH_OUT_P"),
        _pin("d:U1", "U1", "2", "ETH_N", "d:ETH_OUT_N"),
        _pin("d:U2", "U2", "2", "MDI_N", "d:ETH_OUT_N"),
        _pin("d:U1", "U1", "3", "RGMII_TXC", "d:MCU_RGMII_TXC_3V3"),
        _pin("d:U2", "U2", "3", "TXC", "d:MCU_RGMII_TXC_3V3"),
        _pin("d:U1", "U1", "4", "TXC_R", "d:MCU_RGMII_TXC_3V3_R"),
        _pin("d:R1", "R1", "1", "1", "d:MCU_RGMII_TXC_3V3"),
        _pin("d:R1", "R1", "2", "2", "d:MCU_RGMII_TXC_3V3_R"),
        _pin("d:U1", "U1", "5", "CAN_TX", "d:CAN_H"),
        _pin("d:U1", "U1", "6", "XIN", "d:OSC_OUT"),
        _pin("d:X1", "X1", "1", "OUT", "d:OSC_OUT"),
        _pin("d:U1", "U1", "7", "CH_P", "d:DB_CHA_P"),
        _pin("d:U2", "U2", "7", "CH_P2", "d:DB_CHA_P"),
        _pin("d:U1", "U1", "8", "CH_N", "d:DB_CHA_N"),
        _pin("d:U2", "U2", "8", "CH_N2", "d:DB_CHA_N"),
        _pin("d:J1", "J1", "9", "9", "d:DB_CHA_P"),
        _pin("d:J1", "J1", "10", "10", "d:DB_CHA_N"),
        _pin("d:U2", "U2", "9", "DFE", "d:N1234567"),
        _pin("d:R2", "R2", "2", "2", "d:N1234567"),
        _pin("d:U2", "U2", "10", "DFE2", "d:N1234568"),
        _pin("d:R2", "R2", "1", "1", "d:N1234568"),
    ]

    nets = [
        _net("d:ETH_OUT_P", "ETH_OUT_P", ("d:U1", "U1", "1"), ("d:U2", "U2", "1")),
        _net("d:ETH_OUT_N", "ETH_OUT_N", ("d:U1", "U1", "2"), ("d:U2", "U2", "2")),
        _net("d:MCU_RGMII_TXC_3V3", "MCU_RGMII_TXC_3V3", ("d:U1", "U1", "3")),
        _net("d:MCU_RGMII_TXC_3V3_R", "MCU_RGMII_TXC_3V3_R", ("d:R1", "R1", "2")),
        _net("d:CAN_H", "CAN_H", ("d:U1", "U1", "5")),
        _net("d:OSC_OUT", "OSC_OUT", ("d:U1", "U1", "6"), ("d:X1", "X1", "1")),
        _net("d:DB_CHA_P", "DB_CHA_P", ("d:U1", "U1", "7"), ("d:J1", "J1", "9")),
        _net("d:DB_CHA_N", "DB_CHA_N", ("d:U1", "U1", "8"), ("d:J1", "J1", "10")),
        _net("d:N1234567", "N1234567", ("d:U2", "U2", "9")),
        _net("d:N1234568", "N1234568", ("d:R2", "R2", "1")),
    ]

    return DesignModel(design_id="hs", name="hs", components=components, pins=pins, nets=nets)


def _by_name(report, name):
    return next(n for n in report.nets if n.net == name)


def test_parse_helpers() -> None:
    assert parse_ohm("33R2") == 33.2
    assert parse_ohm("4K7") == 4700
    assert parse_ohm("0R") == 0
    assert parse_ohm("NC(10K)") is None
    assert parse_ohm("10m") == .01
    assert parse_ohm("10M") == 10_000_000
    assert parse_ohm("R100") == .1
    assert parse_ohm("1.2R3") is None
    data, freq, _ = parse_rate("CONN 40POS 16Gbps")
    assert data == 16000
    data, freq, _ = parse_rate("IC,FLASH,133MHZ")
    assert freq == 133
    assert length_group_key("MCU_PHY_RGMII_TXD0_3V3_R") == "MCU_PHY_RGMII_TXD"


def test_diff_pair_classified_as_ethernet() -> None:
    report = classify(_model())
    net = _by_name(report, "ETH_OUT_P")
    assert net.signal_class == "Ethernet MDI (BASE-T1)"
    assert net.topology == "Differential"
    assert net.target_impedance == "100Ω"
    assert net.impedance_control is True
    assert "diff-pair" in net.matched_by


def test_rgmii_single_ended_50ohm() -> None:
    report = classify(_model())
    net = _by_name(report, "MCU_RGMII_TXC_3V3")
    assert net.signal_class == "RGMII"
    assert net.target_impedance == "50Ω"
    assert net.impedance_control is True
    # series resistor R1=22R recorded as termination evidence.
    term = _by_name(report, "MCU_RGMII_TXC_3V3_R")
    assert any(t.ref_des == "R1" and t.value == "22R" for t in term.terminations)


def test_can_not_impedance_controlled() -> None:
    report = classify(_model())
    net = _by_name(report, "CAN_H")
    assert net.signal_class == "CAN/CAN-FD"
    assert net.impedance_control is False


def test_low_frequency_clock_is_not_impedance_controlled() -> None:
    report = classify(_model())
    net = _by_name(report, "OSC_OUT")
    assert net.signal_class.startswith("Clock")
    assert net.clock_mhz == 25
    assert net.impedance_control is False


def test_high_speed_connector_diff_pair() -> None:
    report = classify(_model())
    net = _by_name(report, "DB_CHA_P")
    assert net.topology == "Differential"
    assert net.impedance_control is True
    assert any("connector" in reason for reason in net.matched_by)


def test_unnamed_with_series_resistor_is_review_candidate() -> None:
    report = classify(_model())
    net = _by_name(report, "N1234567")
    assert net.signal_class == "Unclassified (review)"
    assert net.confidence == "Low"


def test_rail_like_net_is_excluded() -> None:
    model = _model()
    model.nets.append(_net("d:VDD_3V3", "VDD_3V3", ("d:U1", "U1", "1")))
    report = classify(model)
    assert all(n.net != "VDD_3V3" for n in report.nets)
