import json
import pytest
from schai_parser.models import DesignModel, NetModel, ComponentModel, NetMemberModel, SchematicAnnotation
from schai_parser.facts import extract_facts
from schai_parser.highspeed import classify, parse_rate
from schai_parser.analysis import analyze
from schai_parser.normalizer import normalize, raw_bool
from schai_parser.electrical import is_power_name, is_ground_name
from schai_parser.safe_regex import compile_rule
from schai_parser.pdf_geometry import Segment, connected_segments, nearest_segment
from schai_parser.pspice_sch import parse_sch
from schai_parser.netmap import NetRule, apply_netmap
import re

@pytest.mark.parametrize('pattern', ['^(?>(a+)+b)$', '^((?>a+))+b$', '^(?>(a|aa)+b)$'])
def test_atomic_group_cannot_hide_nested_repetition(pattern):
    with pytest.raises(ValueError): compile_rule(pattern)

@pytest.mark.parametrize('name', ['PWRGOOD', 'PWR_GOOD', 'VDD_SENSE', 'MCU_RGMII_TXD0_3V3', 'GND_SENSE'])
def test_signal_names_not_supply_rails(name):
    assert not is_power_name(name) and not is_ground_name(name)

def test_page_scoped_diff_pairs_and_pin_counts():
    m = DesignModel(nets=[NetModel(id='a', display_name='USB_DP', page='P1', pin_count=2),
        NetModel(id='b', display_name='USB_DN', page='P1', pin_count=1),
        NetModel(id='c', display_name='USB_DP', page='P2', pin_count=3),
        NetModel(id='d', display_name='USB_DN', page='P2', pin_count=3)])
    facts = extract_facts(m)
    assert len(facts.differential_pairs) == 2
    assert [f.page for f in analyze(m, facts).findings if f.rule_id == 'DIFF-001'] == ['P1']
    m = DesignModel(nets=[NetModel(id='a', display_name='CUSTOM_P', page='P1'), NetModel(id='b', display_name='CUSTOM_N', page='P2')])
    assert not extract_facts(m).differential_pairs
    assert not classify(m).nets

def test_third_wire_on_other_root_is_ambiguous():
    lines = [Segment((0,y),(10,y)) for y in (0,.1,.2)]
    assert nearest_segment((5,0), lines, 3, [0,0,2]) is None

def test_long_diagonal_is_rejected_with_budget_before_allocating():
    with pytest.raises(ValueError, match='预算'):
        connected_segments([Segment((0,0),(100000,100000))], [])

def test_mid_segment_t_attach_and_isolated_pin():
    import tempfile
    from pathlib import Path
    with tempfile.TemporaryDirectory() as directory:
        root = Path(directory)
        source = root/'t.sch'
        source.write_text('*version 6.0\n@parts\npart 1 R 0 0 h\na 0 REFDES=R1\npart 2 R 50 0 h\na 0 REFDES=R2\npart 3 U 200 0 h\na 0 REFDES=U1\n@conn\nw 1\ns 0 0 100 0 1\n@junction\nj 0 0\n+ p 1 1\nj 50 0\n+ p 2 1\nj 200 0\n+ p 3 RESET\n')
        parse_sch(source, root/'raw')
        m = normalize(root/'raw', root/'out','test')
        assert len(m.nets) == 1
        assert len(m.nets[0].members) == 2
        assert next(p for p in m.pins if p.ref_des == 'U1').net_id == ''
        assert any(f.rule_id == 'IC-004' for f in analyze(m).findings)

def test_false_raw_boolean_and_invalid_reference(tmp_path):
    assert raw_bool('false') is False
    raw = tmp_path/'raw'; raw.mkdir()
    (raw/'design.json').write_text('{}')
    (raw/'pins.jsonl').write_text(json.dumps({'pinKey':'p','componentKey':'missing'}))
    with pytest.raises(ValueError, match='componentKey'): normalize(raw,tmp_path/'out','test')

def test_extraction_errors_surface_and_fatal_blocks(tmp_path):
    raw = tmp_path/'raw'; raw.mkdir()
    (raw/'design.json').write_text('{}')
    (raw/'errors.jsonl').write_text(json.dumps({'kind':'properties', 'message':'missing properties'}))
    m = normalize(raw,tmp_path/'out','test')
    assert any(f.rule_id == 'EXTRACT-001' for f in analyze(m).findings)
    (raw/'errors.jsonl').write_text(json.dumps({'kind':'fatal','message':'missing pins'}))
    with pytest.raises(ValueError,match='致命'): normalize(raw,tmp_path/'out','test')

def test_mapping_provenance_and_suffix_capacitor():
    m = DesignModel(nets=[NetModel(id='n',display_name='CUSTOM')])
    apply_netmap(m,[NetRule(re.compile('CUSTOM'), net_class='LVDS', differential=True)])
    out = classify(m).nets[0]
    assert out.source == 'netmap' and out.confidence != 'High'
    assert all(not s.startswith('cadence:') for s in out.matched_by)
    m = DesignModel(components=[ComponentModel(id='c',ref_des='C1A')],nets=[NetModel(id='n',display_name='VDD',is_power=True,
        members=[NetMemberModel(component_id='c',ref_des='C1A')])])
    assert extract_facts(m).power_rails[0].decoupling_caps == ['C1A']

def test_missing_pin_count_blocks_partial_extraction(tmp_path):
    raw = tmp_path/'raw'; raw.mkdir()
    (raw/'design.json').write_text('{"pinCount":2}')
    with pytest.raises(ValueError,match='计数'): normalize(raw,tmp_path/'out','test')

def test_low_voltage_suffix_without_power_evidence_stays_signal(tmp_path):
    raw = tmp_path/'raw';raw.mkdir()
    (raw/'design.json').write_text('{}')
    (raw/'nets.jsonl').write_text(json.dumps({'netKey':'n','displayName':'RGMII_TXD0_3V3','isPower':True}))
    m=normalize(raw,tmp_path/'out','test')
    assert not m.nets[0].is_power
    assert classify(m).nets[0].signal_class == 'RGMII'

def test_three_same_root_near_segments_are_not_ambiguous():
    lines=[Segment((0,y),(10,y)) for y in (0,.1,.2)]
    assert nearest_segment((5,0),lines,3,[0,0,0]) == 0

def test_pspice_no_dot_crossing_remains_separate(tmp_path):
    source=tmp_path/'cross.sch'
    source.write_text('*version 6.0\n@parts\npart 1 R 0 50 h\na 0 REFDES=R1\npart 2 R 50 0 h\na 0 REFDES=R2\n@conn\nw 1\ns 0 50 100 50 1\nw 2\ns 50 0 50 100 2\n@junction\nj 0 50\n+ p 1 1\nj 50 0\n+ p 2 1\n')
    assert parse_sch(source,tmp_path/'raw')['netCount'] == 2

def test_transfer_rate_and_cross_page_annotations():
    assert parse_rate('8 GT/s')[0] == 0
    m = DesignModel(nets=[NetModel(id='n',display_name='CUSTOM',page='PDF-1',pages=['PDF-1','PDF-2'])],
        annotations=[SchematicAnnotation(text='CUSTOM design clock 80MHz',page='PDF-2',source='pdf-reviewed',human_reviewed=True)])
    assert classify(m).nets[0].signal_clock_mhz == 80
    assert classify(m).nets[0].pages == ['PDF-1','PDF-2']
