import json
import re

import pytest

from schai_parser.cli import main
from schai_parser.highspeed import classify
from schai_parser.impedance import load_rules, parse_impedance, parse_signal_rate
from schai_parser.models import ComponentModel, DesignModel, NetModel, SchematicAnnotation, PinModel
from schai_parser.netmap import NetRule, apply_netmap


@pytest.mark.parametrize("text,low,high", [
    ("80Ohm", 80, 80), ("100 Ohm", 100, 100), ("100Ω", 100, 100),
    ("100 ohms ±10%", 90, 110), ("100 Ω +/- 5 Ohm", 95, 105),
    ("80–100 Ohm", 80, 100), ("100", 100, 100), ("100欧姆", 100, 100)
])
def test_impedance_units_tolerance_and_range(text, low, high):
    result = parse_impedance(text, property_value=True)
    assert len(result) == 1
    assert (result[0].low, result[0].high) == (low, high)


@pytest.mark.parametrize("text", ["R1=100Ohm", "100R", "100k", "Z0=0Ω", "impedance=-100", "unknown", "NaN"])
def test_generic_resistor_or_invalid_is_not_impedance_annotation(text):
    assert parse_impedance(text) == []


def test_negative_ohm_annotation_rejected_not_parsed_as_positive():
    assert parse_impedance("impedance -100Ohm") == []


def model(name="LVDS_P", annotation="", props=None):
    return DesignModel(design_id="test", nets=[NetModel(id="n1", display_name=name, page="P1", properties=props or {})],
                       annotations=[SchematicAnnotation(text=annotation, page="P1", source="cadence-comment")] if annotation else [])


def rule80(**overrides):
    return {"id": "PROJECT-80", "netPattern": "^LVDS_P$", "topology": "Differential",
            "targetOhm": 80, "tolerancePercent": 10, "reference": "project requirement", **overrides}


def test_100_annotation_matches_lvds_default_not_pcb_pass():
    report = classify(model(annotation="LVDS_P differential impedance 100 Ohm ±10%, data rate 400 Mbps"))
    net = report.nets[0]
    assert net.impedance_check == "Match"
    assert net.expected_impedance == "100Ω ±10%"
    assert net.signal_rate_mbps == 400
    assert "非实测" in net.check_conditions


def test_80_annotation_conflicts_with_lvds_100_but_matches_project_80():
    design = model(props={"Impedance": "80Ohm"})
    assert classify(design).nets[0].impedance_check == "Conflict"
    net = classify(design, [rule80()]).nets[0]
    assert net.impedance_check == "Match"
    assert net.expected_impedance == "80Ω ±10%"
    assert net.check_rule == "PROJECT-80"


def test_default_is_not_drawing_annotation():
    net = classify(model()).nets[0]
    assert net.target_impedance == "100Ω"
    assert net.annotated_impedance == ""
    assert net.impedance_check == "MissingAnnotation"


def test_resistor_100_ohm_does_not_prove_trace_impedance():
    design = model()
    design.components.append(ComponentModel(ref_des="R1", value="100Ohm"))
    assert classify(design).nets[0].impedance_check == "MissingAnnotation"


def test_project_rate_conditions_use_actual_annotations_not_protocol_hint():
    design = model(props={"Impedance": "80 Ohm"})
    rules = [rule80(minRateMbps=1000, maxRateMbps=6000)]
    net = classify(design, rules).nets[0]
    assert net.impedance_check == "Unknown" and net.rate_check == "Unknown"
    design.nets[0].properties["Signal Rate"] = "2 Gbps"
    net = classify(design, rules).nets[0]
    assert net.impedance_check == "Match" and net.signal_rate_mbps == 2000
    design.nets[0].properties["Signal Rate"] = "8Gbps"
    net = classify(design, rules).nets[0]
    assert net.impedance_check == "Unknown" and net.rate_check == "Conflict"


def test_topology_mismatch_cannot_match_same_numeric_impedance():
    net = classify(model(props={"Differential Impedance": "80"}), [rule80(topology="Single-ended")]).nets[0]
    assert net.impedance_check == "Unknown"


def test_comment_must_name_network_and_page_no_global_guess():
    design = model(annotation="Differential impedance 100 Ohm")
    report = classify(design)
    assert report.nets[0].impedance_check == "MissingAnnotation"
    assert len(report.unassigned_annotations) == 1
    design.annotations[0].text = "LVDS_P impedance 100 Ohm"
    design.annotations[0].page = "P2"
    assert classify(design).nets[0].impedance_check == "MissingAnnotation"


def test_conflicting_annotations_and_malformed_property_are_not_matches():
    design = model(annotation="LVDS_P impedance 80 Ohm", props={"Impedance": "100Ohm"})
    assert classify(design).nets[0].impedance_check == "Conflict"
    assert classify(model(props={"Impedance": "invalid"})).nets[0].impedance_check == "Conflict"


def test_same_name_nets_on_different_pages_not_merged_or_annotation_shared():
    design = model(props={"Impedance": "80Ohm"})
    design.nets.append(NetModel(id="n2", display_name="LVDS_P", page="P2", properties={"Impedance": "100Ω"}))
    report = classify(design)
    assert len(report.nets) == 2
    assert {n.impedance_check for n in report.nets} == {"Conflict", "Match"}


def test_ddr_range_does_not_pretend_80_or_100_is_unique_rule():
    net = classify(model("DDR_DQS_P", props={"Impedance": "100 Ohm"})).nets[0]
    assert net.impedance_check == "Unknown"
    assert "单端" in net.expected_impedance and "差分" in net.expected_impedance


def test_netmap_override_not_misreported_as_schematic_annotation():
    design = model()
    apply_netmap(design, [NetRule(re.compile("LVDS"), impedance="100Ω")])
    net = classify(design).nets[0]
    assert net.impedance_check == "MissingAnnotation"
    assert "不是原图标注" in net.check_evidence


def test_pdf_annotation_requires_review_and_binding():
    design = model()
    design.annotations.append(SchematicAnnotation(text="100 Ohm", page="P1", source="pdf-reviewed",
        net_names=["LVDS_P"], human_reviewed=False))
    assert classify(design).nets[0].impedance_check == "MissingAnnotation"
    design.annotations[0].human_reviewed = True
    assert classify(design).nets[0].impedance_check == "Match"


def test_data_rate_and_clock_and_transfer_rate_are_not_conflated():
    assert parse_signal_rate("125 MHz; 1Gbps") == (1000, 125)
    assert parse_signal_rate("DDR 1600 MT/s") == (None, None)
    assert parse_signal_rate("PCIe 8 GT/s") == (None, None)
    assert parse_signal_rate("2.5 GHz") == (None, 2500)


@pytest.mark.parametrize("override", [
    {"targetOhm": -1}, {"targetOhm": 0}, {"topology": "Bus"}, {"reference": ""},
    {"netPattern": "["}, {"minRateMbps": 2000, "maxRateMbps": 1000}, {"targetOhm": True}
])
def test_bad_project_rules_rejected(tmp_path, override):
    path = tmp_path / "rules.json"
    path.write_text(json.dumps({"schemaVersion": "schai/impedance-rules/1.0", "rules": [rule80(**override)]}), encoding="utf-8")
    with pytest.raises((ValueError, re.error)):
        load_rules(path)


def test_overlapping_project_rules_unknown_not_first_match():
    net = classify(model(props={"Impedance": "80Ohm"}), [rule80(), rule80(id="other", targetOhm=100)]).nets[0]
    assert net.impedance_check == "Unknown"


def test_cli_exports_findings_and_rule_results(tmp_path):
    raw, output = tmp_path / "raw", tmp_path / "model"
    raw.mkdir()
    (raw / "design.json").write_text(json.dumps({"name": "demo"}))
    (raw / "nets.jsonl").write_text(json.dumps({"netKey": "n1", "displayName": "LVDS_P", "page": "P1", "properties": {"Impedance": "80Ohm"}}))
    (raw / "annotations.jsonl").write_text(json.dumps({"text": "LVDS_P design rate 2Gbps", "page": "P1", "source": "cadence-comment"}))
    rules = tmp_path / "rules.json"
    rules.write_text(json.dumps({"schemaVersion": "schai/impedance-rules/1.0", "rules": [rule80(minRateMbps=1000)]}))
    assert main(["--raw", str(raw), "--out", str(output), "--design-id", "test", "--impedance-rules", str(rules)]) == 0
    report = json.loads((output / "highspeed.json").read_text(encoding="utf-8"))
    assert report["nets"][0]["impedanceCheck"] == "Match"
    findings = json.loads((output / "analysis.json").read_text(encoding="utf-8"))["findings"]
    assert any(f["ruleId"] == "IMP-001" and f["status"] == "Review" for f in findings)


def test_pin_protocol_identifies_unnamed_interface():
    design = model("N123456")
    design.pins.append(PinModel(id="p", net_id="n1", name="LVDS_OUT_P"))
    design.nets[0].properties["Impedance"] = "100Ohm"
    net = classify(design).nets[0]
    assert net.signal_class == "LVDS" and net.impedance_check == "Match"
    assert any("pin-name" in s for s in net.matched_by)


def test_annotation_infers_unknown_net_topology_but_not_requirement():
    design = model("CUSTOM_LINK", annotation="CUSTOM_LINK differential impedance 80 Ohm")
    net = classify(design).nets[0]
    assert net.topology == "Differential" and net.impedance_check == "Unknown"
    net = classify(design, [rule80(netPattern="^CUSTOM_LINK$")]).nets[0]
    assert net.impedance_check == "Match"


def test_mixed_se_diff_note_uses_stated_type():
    design = model(annotation="LVDS_P impedance Single-ended 50 Ohm; differential 100 Ohm")
    assert classify(design).nets[0].impedance_check == "Match"


def test_separate_tolerance_property_and_no_false_match_when_wider():
    design = model(props={"Impedance": "100Ohm", "Impedance Tolerance": "20%"})
    assert classify(design).nets[0].impedance_check == "Conflict"


def test_multinet_multivalue_comment_kept_unassigned():
    design = model(annotation="LVDS_P impedance 100Ohm; LVDS_N impedance 80Ohm")
    design.nets.append(NetModel(id="n2", display_name="LVDS_N", page="P1"))
    report = classify(design)
    assert all(n.impedance_check == "MissingAnnotation" for n in report.nets)
    assert len(report.unassigned_annotations) == 1


def test_diff_100ohms_comment_found_but_not_propagated_to_nearby_ethernet():
    design = model("ETH_OUT_P", annotation="Diff_100ohms_P")
    report = classify(design)
    assert report.nets[0].impedance_check == "MissingAnnotation"
    assert report.unassigned_annotations[0].text == "Diff_100ohms_P"


def test_impedance_in_network_naming_detected_with_project_condition():
    design = model("Diff_80ohms_P")
    assert classify(design).nets[0].annotated_impedance
    assert classify(design).nets[0].impedance_check == "Unknown"
    net = classify(design, [rule80(netPattern="^Diff_80ohms_P$")]).nets[0]
    assert net.impedance_check == "Match"


def test_actual_clock_annotation_drives_control_without_fabricating_required_ohms():
    design = model("CUSTOM", annotation="CUSTOM design clock 80MHz")
    report = classify(design)
    net = report.nets[0]
    assert net.signal_clock_mhz == 80
    assert net.impedance_control and net.impedance_check == "Unknown"
    assert not net.expected_impedance
    assert report.summary["highSpeedCount"] == 1
    assert report.summary["impedanceControlCount"] == 1
    assert design.nets[0].is_high_speed and design.nets[0].impedance_control


def test_cli_persists_final_flags_counts_and_ids(tmp_path):
    raw, output = tmp_path / "raw", tmp_path / "model"
    raw.mkdir()
    (raw / "design.json").write_text('{"name":"regression"}')
    (raw / "nets.jsonl").write_text(json.dumps({"netKey": "custom", "displayName": "CUSTOM", "page": "P1"}))
    (raw / "annotations.jsonl").write_text(json.dumps({"text": "CUSTOM design clock 80MHz", "page": "P1"}))
    assert main(["--raw", str(raw), "--out", str(output), "--design-id", "regression"]) == 0
    design = json.loads((output / "design.json").read_text(encoding="utf-8"))
    report = json.loads((output / "highspeed.json").read_text(encoding="utf-8"))
    assert report["summary"]["highSpeedCount"] == sum(n["isHighSpeed"] for n in report["nets"]) == 1
    assert design["nets"][0]["isHighSpeed"] == report["nets"][0]["isHighSpeed"]
    assert design["nets"][0]["id"] == report["nets"][0]["netId"]


def test_reviewed_annotation_binding_is_case_insensitive():
    design = model()
    design.annotations = [SchematicAnnotation(text="100 Ohm", page="P1", source="pdf-reviewed",
        net_names=["lvds_p"], human_reviewed=True)]
    assert classify(design).nets[0].impedance_check == "Match"


def test_reclassification_clears_old_high_speed_flags():
    design = model("CUSTOM", annotation="CUSTOM design clock 80MHz")
    assert classify(design).summary["highSpeedCount"] == 1
    design.annotations[0].text = "CUSTOM design clock 25MHz"
    assert classify(design).summary["highSpeedCount"] == 0
    assert not design.nets[0].is_high_speed


def test_connector_facts_use_final_custom_net_flag():
    from schai_parser.facts import extract_facts
    design = model("CUSTOM", annotation="CUSTOM design clock 80MHz")
    design.components = [ComponentModel(id="c1", ref_des="J1", pin_count=1, page="P1")]
    design.pins = [PinModel(id="p1", component_id="c1", ref_des="J1", net_id="n1", page="P1")]
    classify(design)
    assert extract_facts(design).connectors[0].high_speed_nets == ["CUSTOM"]


def test_numeric_property_and_separate_tolerance():
    design = model(props={"Impedance": "100", "Impedance Tolerance": "10%"})
    assert classify(design).nets[0].impedance_check == "Match"


def test_identical_nominal_with_explicit_tolerance_is_not_false_conflict():
    design = model(props={"Impedance": "100Ohm"}, annotation="LVDS_P differential impedance 100Ω ±10%")
    assert classify(design).nets[0].impedance_check == "Match"


def test_manual_rule_can_bind_drawing_note_but_does_not_fabricate_annotation():
    design = model("ETH_OUT_P", annotation="Diff_100ohms_P")
    rule = rule80(netPattern="^ETH_OUT_P$", targetOhm=100, annotationPattern="^Diff_100ohms_P$")
    report = classify(design, [rule])
    assert report.nets[0].impedance_check == "Match"
    assert "人工项目作用域" in report.nets[0].check_evidence
    assert not report.unassigned_annotations
    design.annotations.clear()
    assert classify(design, [rule]).nets[0].impedance_check == "MissingAnnotation"


def test_rated_connector_note_is_not_actual_design_rate():
    design = model(annotation="LVDS_P connector rated 16Gbps", props={"Impedance": "80Ohm"})
    net = classify(design, [rule80(minRateMbps=1000)]).nets[0]
    assert net.signal_rate_mbps is None
    assert net.impedance_check == "Unknown"


def test_unknown_topology_not_proven_by_display_default():
    design = model("CUSTOM", props={"Impedance": "100Ohm"})
    rules = [rule80(netPattern="^CUSTOM$", topology="Single-ended", targetOhm=100)]
    assert classify(design, rules).nets[0].impedance_check == "Unknown"
    design.nets[0].properties = {"Single Ended Impedance": "100Ohm"}
    assert classify(design, rules).nets[0].impedance_check == "Match"


def test_manually_scoped_plain_ohm_note_can_be_used_without_impedance_keyword():
    design = model(annotation="100 Ohm")
    net = classify(design, [rule80(targetOhm=100, annotationPattern="^100 Ohm$")]).nets[0]
    assert net.impedance_check == "Match"
