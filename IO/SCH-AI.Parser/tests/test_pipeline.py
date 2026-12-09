from __future__ import annotations

import json
import pytest
from pathlib import Path

from schai_parser.analysis import analyze
from schai_parser.normalizer import normalize


def write_json(path: Path, payload: dict) -> None:
    path.write_text(json.dumps(payload, ensure_ascii=False), encoding="utf-8")


def write_jsonl(path: Path, rows: list[dict]) -> None:
    path.write_text(
        "\n".join(json.dumps(row, ensure_ascii=False) for row in rows) + "\n",
        encoding="utf-8",
    )


def test_normalize_and_analyze(tmp_path: Path) -> None:
    raw = tmp_path / "raw"
    out = tmp_path / "model"
    raw.mkdir()

    write_json(raw / "design.json", {"name": "demo", "sourceFile": "demo.dsn"})
    write_jsonl(raw / "pages.jsonl", [{"name": "P1", "number": 1, "partCount": 2, "wireCount": 3}])
    write_jsonl(
        raw / "components.jsonl",
        [
            {
                "componentKey": "P1|U1",
                "refDes": "U1",
                "value": "MCU",
                "partNumber": "MCU-1",
                "footprint": "QFN",
                "page": "P1",
                "pinCount": 3,
                "isIc": True,
                "properties": {},
            },
            {
                "componentKey": "P1|C1",
                "refDes": "C1",
                "value": "100nF",
                "partNumber": "CAP-1",
                "footprint": "0402",
                "page": "P1",
                "pinCount": 2,
                "isIc": False,
                "properties": {},
            },
        ],
    )
    write_jsonl(
        raw / "pins.jsonl",
        [
            {
                "pinKey": "P1|U1|1|VDD|0",
                "componentKey": "P1|U1",
                "refDes": "U1",
                "page": "P1",
                "pinIndex": 0,
                "pinNumber": "1",
                "pinName": "VDD",
                "pinTypeCode": 7,
                "netKey": "net_1",
                "netName": "VDD_3V3",
                "isNoConnect": False,
            },
            {
                "pinKey": "P1|U1|2|GND|1",
                "componentKey": "P1|U1",
                "refDes": "U1",
                "page": "P1",
                "pinIndex": 1,
                "pinNumber": "2",
                "pinName": "GND",
                "pinTypeCode": 7,
                "netKey": "net_2",
                "netName": "GND",
                "isNoConnect": False,
            },
            {
                "pinKey": "P1|U1|3|IN|2",
                "componentKey": "P1|U1",
                "refDes": "U1",
                "page": "P1",
                "pinIndex": 2,
                "pinNumber": "3",
                "pinName": "IN",
                "pinTypeCode": 1,
                "netKey": "net_3",
                "netName": "SIGNAL",
                "isNoConnect": False,
            },
            {
                "pinKey": "P1|C1|1|1|0",
                "componentKey": "P1|C1",
                "refDes": "C1",
                "page": "P1",
                "pinIndex": 0,
                "pinNumber": "1",
                "pinName": "1",
                "pinTypeCode": 4,
                "netKey": "net_1",
                "netName": "VDD_3V3",
                "isNoConnect": False,
            },
            {
                "pinKey": "P1|C1|2|2|1",
                "componentKey": "P1|C1",
                "refDes": "C1",
                "page": "P1",
                "pinIndex": 1,
                "pinNumber": "2",
                "pinName": "2",
                "pinTypeCode": 4,
                "netKey": "net_2",
                "netName": "GND",
                "isNoConnect": False,
            },
        ],
    )
    write_jsonl(
        raw / "nets.jsonl",
        [
            {
                "netKey": "net_1",
                "sourceNetId": 1,
                "name": "",
                "netName": "VDD_3V3",
                "displayName": "VDD_3V3",
                "page": "P1",
                "isPower": True,
                "isGround": False,
                "members": [
                    {"componentKey": "P1|U1", "refDes": "U1", "pinNumber": "1", "pinName": "VDD", "pinTypeCode": 7, "page": "P1"},
                    {"componentKey": "P1|C1", "refDes": "C1", "pinNumber": "1", "pinName": "1", "pinTypeCode": 4, "page": "P1"},
                ],
            },
            {
                "netKey": "net_2",
                "sourceNetId": 2,
                "name": "",
                "netName": "GND",
                "displayName": "GND",
                "page": "P1",
                "isPower": False,
                "isGround": True,
                "members": [
                    {"componentKey": "P1|U1", "refDes": "U1", "pinNumber": "2", "pinName": "GND", "pinTypeCode": 7, "page": "P1"},
                    {"componentKey": "P1|C1", "refDes": "C1", "pinNumber": "2", "pinName": "2", "pinTypeCode": 4, "page": "P1"},
                ],
            },
            {
                "netKey": "net_3",
                "sourceNetId": 3,
                "name": "",
                "netName": "SIGNAL",
                "displayName": "SIGNAL",
                "page": "P1",
                "isPower": False,
                "isGround": False,
                "members": [
                    {"componentKey": "P1|U1", "refDes": "U1", "pinNumber": "3", "pinName": "IN", "pinTypeCode": 1, "page": "P1"},
                ],
            },
        ],
    )

    model = normalize(raw, out, "demo-design", "hash", "demo.dsn", "Demo")
    analysis = analyze(model)

    assert model.summary.page_count == 1
    assert model.summary.component_count == 2
    assert model.summary.pin_count == 5
    assert model.summary.net_count == 3
    assert model.summary.ic_count == 1
    assert model.summary.single_pin_net_count == 1
    assert len(analysis.ic_relations) == 1
    assert analysis.ic_relations[0].ref_des == "U1"
    power_pin = next(pin for pin in analysis.ic_relations[0].pins if pin.pin_name == "VDD")
    assert "C1" in power_pin.decoupling_capacitors
    assert any(finding.rule_id == "NET-001" for finding in analysis.findings)


def test_bom_json_and_bad_jsonl_has_filename_and_line(tmp_path):
    from schai_parser.normalizer import read_json, read_jsonl
    path = tmp_path / "design.json"
    path.write_text('{"name":"BOM"}', encoding="utf-8-sig")
    assert read_json(path)["name"] == "BOM"
    rows = tmp_path / "pins.jsonl"
    rows.write_text('{}\ninvalid\n', encoding="utf-8-sig")
    with pytest.raises(ValueError, match=r"pins.jsonl: line 2"):
        read_jsonl(rows)
