from __future__ import annotations

import json
from pathlib import Path
import pytest

from schai_parser.normalizer import normalize
from schai_parser.pspice_sch import parse_sch


def test_parse_pspice_sch(tmp_path: Path) -> None:
    sch = tmp_path / "demo.sch"
    sch.write_text(
        """*version 6.0
@parts
part 1 R 0 0 h
a 0 u 13 0 28 1 hln 100 VALUE=10k
a 0 a 0:13 0 0 0 hln 100 PKGREF=R1
a 0 ap 9 0 15 0 hln 100 REFDES=R1
part 2 C 100 0 h
a 0 u 13 0 28 1 hln 100 VALUE=1u
a 0 a 0:13 0 0 0 hln 100 PKGREF=C1
a 0 ap 9 0 15 0 hln 100 REFDES=C1
part 3 U 150 0 h
a 0 a 0:13 0 0 0 hln 100 PKGREF=U1
a 0 ap 9 0 15 0 hln 100 REFDES=U1
@conn
w 10
s 50 0 150 0 1000
@junction
j 0 0
+ p 1 1
+ s 100
j 50 0
+ p 1 2
+ p 2 1
+ s 101
+ w 10
j 100 20
+ p 2 2
+ s 102
j 150 0
+ p 3 1
+ w 10
@ports
port 100 interface 0 0 h
a 1 s 3 0 15 10 hcn 100 LABEL=IN
port 101 interface 50 0 h
a 1 s 3 0 15 10 hcn 100 LABEL=OUT
port 102 interface 100 20 h
a 1 s 3 0 15 10 hcn 100 LABEL=GND
""",
        encoding="utf-8",
    )

    raw = tmp_path / "raw"
    summary = parse_sch(sch, raw, "demo")

    assert summary["componentCount"] == 3
    assert summary["pinCount"] == 5
    assert summary["netCount"] == 3

    nets = [json.loads(line) for line in (raw / "nets.jsonl").read_text(encoding="utf-8").splitlines() if line]
    by_name = {net["displayName"]: net for net in nets}
    assert set(by_name) == {"IN", "OUT", "GND"}
    assert by_name["GND"]["isGround"] is True
    assert {member["refDes"] for member in by_name["OUT"]["members"]} == {"R1", "C1", "U1"}

    model = normalize(raw, tmp_path / "model", "demo-design", "hash", "demo.sch", "Demo")
    assert model.summary.component_count == 3
    assert model.summary.net_count == 3
    assert model.summary.ic_count == 1


def test_duplicate_refdes_keeps_distinct_part_members(tmp_path):
    source = tmp_path / 'duplicate.sch'
    source.write_text('*version 6.0\n@parts\npart 1 R 0 0 h\na 0 REFDES=R1\npart 2 R 20 0 h\na 0 REFDES=R1\n'
                      '@junction\nj 0 0\n+ p 1 1\nj 20 0\n+ p 2 1\n')
    parse_sch(source, tmp_path / 'raw')
    model = normalize(tmp_path / 'raw', tmp_path / 'out', 'duplicate')
    assert len({p.component_id for p in model.pins}) == 2
    assert all(not p.net_id for p in model.pins)


@pytest.mark.parametrize('data', [b'garbage', b'\x00binary', b''])
def test_bad_pspice_input_rejected(tmp_path, data):
    source = tmp_path / 'bad.sch'
    source.write_bytes(data)
    with pytest.raises(ValueError):
        parse_sch(source, tmp_path / 'raw')
