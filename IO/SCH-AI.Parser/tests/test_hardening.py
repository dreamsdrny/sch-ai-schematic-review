import json
import random
import re
import pytest

from schai_parser.models import DesignModel, CheckFinding, HighSpeedNet
from schai_parser.pdf_geometry import Segment, SegmentIndex, nearest_segment
from schai_parser.pdf_schematic import materialize
from schai_parser.safe_regex import compile_rule, rule_search
from schai_parser.normalizer import normalize
from schai_parser.annotation_index import AnnotationIndex
from schai_parser.impedance import _associated


@pytest.mark.parametrize("pattern", ["(a+)+$", "(a|aa)+$", r"(a)\1", "(?=a)a", "a{100000}", "a*a*$", "a" * 257, ".*X$"])
def test_unsafe_user_regex_rejected(pattern):
    with pytest.raises(ValueError):
        compile_rule(pattern)


def test_safe_patterns_cached_and_text_limited():
    assert compile_rule('^CUSTOM_[0-9]+$') is compile_rule('^CUSTOM_[0-9]+$')
    assert rule_search('^CUSTOM_[0-9]+$', 'CUSTOM_123')
    with pytest.raises(ValueError):
        rule_search('.*', 'x' * 32769)


@pytest.mark.parametrize("model,payload", [(DesignModel, {'schemaVersion': 'sch-data/2.0'}),
    (DesignModel, {'components': None}), (CheckFinding, {'status': 'Typo'}),
    (CheckFinding, {'severity': 'Typo'}), (HighSpeedNet, {'clockMhz': float('nan')})])
def test_model_contract_rejects_invalid_values(model, payload):
    with pytest.raises(ValueError):
        model.model_validate(payload)


def test_segment_index_matches_linear_nearest_and_preserves_ambiguity():
    rng = random.Random(7)
    lines = [Segment((rng.uniform(-100, 100), rng.uniform(-100, 100)),
                     (rng.uniform(-100, 100), rng.uniform(-100, 100))) for _ in range(100)]
    index = SegmentIndex(lines)
    roots = list(range(len(lines)))
    for _ in range(100):
        point = (rng.uniform(-100, 100), rng.uniform(-100, 100))
        assert nearest_segment(point, lines, 3, roots, index) == nearest_segment(point, lines, 3, roots)


def test_annotation_index_matches_page_and_name_scopes():
    from schai_parser.models import NetModel, SchematicAnnotation
    model = DesignModel(nets=[NetModel(id='a', display_name='A+B', page='P1'),
        NetModel(id='b', display_name='A+B', page='P2'), NetModel(id='c', display_name='DATA_1', aliases=['别名'], page='P1')],
        annotations=[SchematicAnnotation(text='A+B impedance 50 Ohm', page='P1'),
            SchematicAnnotation(text='DATA_10 is not DATA_1x; 别名 80MHz'),
            SchematicAnnotation(text='50 Ohm', net_names=['data_1'], page='P1', human_reviewed=True)])
    index = AnnotationIndex(model)
    for net in model.nets:
        assert index.notes(net.id) == [i for i, note in enumerate(model.annotations) if _associated(note, net)]


@pytest.mark.parametrize('field', ['components', 'nets'])
def test_normalizer_rejects_duplicate_keys(tmp_path, field):
    raw = tmp_path / 'raw'
    raw.mkdir()
    (raw / 'design.json').write_text('{}')
    key = 'componentKey' if field == 'components' else 'netKey'
    (raw / (field + '.jsonl')).write_text('\n'.join([json.dumps({key: 'same'})] * 2))
    with pytest.raises(ValueError, match='duplicate'):
        normalize(raw, tmp_path / 'out', 'test')


@pytest.mark.parametrize('bbox', [None, [0, 0, float('nan'), 1], [2, 0, 1, 1], [0, 1, 2]])
def test_review_invalid_bounds_rejected(tmp_path, bbox):
    review = {'schemaVersion': 'schai/pdf-review/1.0', 'pages': [{'number': 1, 'width': 100, 'height': 100}],
              'candidates': [{'id': 'bad', 'bbox': bbox}]}
    with pytest.raises(ValueError, match='bbox'):
        materialize(review, tmp_path)
