from __future__ import annotations

import copy
import hashlib
import json

import pymupdf
import pytest
from PIL import Image, ImageDraw

from schai_parser.analysis import analyze
from schai_parser.normalizer import normalize, write_model
from schai_parser.pdf_geometry import Segment, connected_segments
from schai_parser.pdf_schematic import candidate, extract_pdf, main, materialize, ocr_image, raster_geometry
from schai_parser.highspeed import classify


def make_vector_pdf(path, pages=1):
    with pymupdf.open() as doc:
        for _ in range(pages):
            p = doc.new_page(width=420, height=260)
            p.draw_rect(pymupdf.Rect(50, 80, 100, 140))
            p.insert_text((60, 70), "U1", fontsize=12)
            p.insert_text((88, 106), "1", fontsize=8)
            p.insert_text((62, 110), "OUT", fontsize=8)
            p.draw_line((100, 110), (250, 110))
            p.draw_rect(pymupdf.Rect(250, 90, 300, 130))
            p.insert_text((260, 80), "R1", fontsize=12)
            p.insert_text((240, 106), "1", fontsize=8)
            p.insert_text((150, 106), "RESET_N", fontsize=10)
            p.insert_text((150, 95), "[2]", fontsize=8)
        doc.save(path)


def accept_electrical(review):
    for c in review["candidates"]:
        c["decision"] = "Accepted" if c["kind"] in {"component", "pin", "wire"} or (
            c["kind"] == "label" and c["netName"] == "RESET_N") else "Rejected"
    review["completed"] = True
    review["reviewer"] = "test engineer"
    review["reviewedUtc"] = "2026-11-23T00:00:00Z"


def test_vector_extract_review_normalize_and_relations(tmp_path):
    source, raw = tmp_path / "schematic.pdf", tmp_path / "raw"
    make_vector_pdf(source)
    before = hashlib.sha256(source.read_bytes()).digest()
    result = extract_pdf(source, raw)
    assert result["componentCount"] == result["pinCount"] == result["netCount"] == 0
    review = json.loads((raw / "pdf-review.json").read_text(encoding="utf-8"))
    assert all(c["decision"] == "Pending" for c in review["candidates"])
    assert (raw / "page-0001.png").exists()
    assert {c["refDes"] for c in review["candidates"] if c["kind"] == "component"} == {"U1", "R1"}
    assert len([c for c in review["candidates"] if c["kind"] == "pin"]) == 2
    assert any(c["kind"] == "marker" for c in review["candidates"])
    accept_electrical(review)
    result = materialize(review, raw)
    assert result["pinCount"] == result["componentCount"] == 2
    assert result["netCount"] == 1
    model = normalize(raw, tmp_path / "model", "test-pdf")
    assert model.source_kind == "Pdf" and model.human_reviewed
    assert model.reviewer == "test engineer"
    assert model.nets[0].display_name == "RESET_N"
    assert all(pin.properties["PDFCandidateId"] for pin in model.pins)
    relations = analyze(model)
    assert any(f.rule_id == "PDF-001" for f in relations.findings)
    assert relations.ic_relations[0].pins[0].connected_components[0].ref_des == "R1"
    write_model(model, tmp_path / "model")
    assert hashlib.sha256(source.read_bytes()).digest() == before


@pytest.mark.parametrize("lines,dots,expected", [
    ([Segment((0, 10), (20, 10)), Segment((10, 0), (10, 20))], [], 2),
    ([Segment((0, 10), (20, 10)), Segment((10, 0), (10, 20))], [(10, 10)], 1),
    ([Segment((0, 10), (20, 10)), Segment((10, 0), (10, 10))], [], 1),
    ([Segment((0, 0), (10, 0)), Segment((9, 0), (20, 0))], [], 1),
    ([Segment((0, 0), (10, 0)), Segment((15, 0), (20, 0))], [], 2),
])
def test_geometry_crossing_dot_t_overlap_and_gap(lines, dots, expected):
    groups, _ = connected_segments(lines, dots)
    assert len(set(groups)) == expected


def test_cross_page_names_require_explicit_union(tmp_path):
    source, raw = tmp_path / "multi.pdf", tmp_path / "raw"
    make_vector_pdf(source, pages=2)
    extract_pdf(source, raw)
    review = json.loads((raw / "pdf-review.json").read_text(encoding="utf-8"))
    accept_electrical(review)
    assert materialize(review, raw)["netCount"] == 2
    unions = [c for c in review["candidates"] if c["kind"] == "crossPage" and c["netName"] == "RESET_N"]
    assert unions
    for c in unions:
        c["decision"] = "Accepted"
    assert materialize(review, raw)["netCount"] == 1
    model = normalize(raw, tmp_path / "model", "multi")
    assert {m.page for m in model.nets[0].members} == {"PDF-1", "PDF-2"}


def vector_review(tmp_path):
    source, raw = tmp_path / "schematic.pdf", tmp_path / "raw"
    make_vector_pdf(source)
    extract_pdf(source, raw)
    review = json.loads((raw / "pdf-review.json").read_text(encoding="utf-8"))
    accept_electrical(review)
    return source, raw, review


def test_unapproved_wire_cannot_conduct(tmp_path):
    _, raw, review = vector_review(tmp_path)
    for c in review["candidates"]:
        if c["kind"] in {"wire", "pin", "label"}:
            c["decision"] = "Pending"
    with pytest.raises(ValueError, match="至少须批准"):
        materialize(review, raw)


@pytest.mark.parametrize("error", ["missing_pin", "unknown_kind", "duplicate_ref", "conflicting_label", "wrong_page", "bad_wire"])
def test_invalid_review_rejected(tmp_path, error):
    _, raw, review = vector_review(tmp_path)
    pin = next(c for c in review["candidates"] if c["kind"] == "pin")
    if error == "missing_pin":
        pin["pinNumber"] = ""
    elif error == "unknown_kind":
        pin["kind"] = "typo"
    elif error == "duplicate_ref":
        c = copy.deepcopy(next(c for c in review["candidates"] if c["kind"] == "component"))
        c["id"] = "dup-ref"
        review["candidates"].append(c)
    elif error == "conflicting_label":
        c = copy.deepcopy(next(c for c in review["candidates"] if c["kind"] == "label" and c["decision"] == "Accepted"))
        c["id"], c["netName"] = "conflict", "OTHER_NET"
        review["candidates"].append(c)
    elif error == "wrong_page":
        pin["page"] = 999
    else:
        next(c for c in review["candidates"] if c["kind"] == "wire")["segmentIndex"] = 9999
    with pytest.raises(ValueError):
        materialize(review, raw)


def test_pin_uses_confirmed_component_reference(tmp_path):
    _, raw, review = vector_review(tmp_path)
    next(c for c in review["candidates"] if c["kind"] == "component" and c["refDes"] == "R1")["refDes"] = "R2"
    materialize(review, raw)
    model = normalize(raw, tmp_path / "model", "test")
    assert "R2" in {p.ref_des for p in model.pins}
    assert "R1" not in {p.ref_des for p in model.pins}


def test_review_hash_and_completion_guard(tmp_path):
    source, raw, review = vector_review(tmp_path)
    path = raw / "pdf-review.json"
    review["sourceHash"] = "wrong"
    path.write_text(json.dumps(review), encoding="utf-8")
    assert main(["--input", str(source), "--out", str(raw), "--apply-review", str(path)]) == 1
    review["sourceHash"] = hashlib.sha256(source.read_bytes()).hexdigest().upper()
    review["completed"] = False
    path.write_text(json.dumps(review), encoding="utf-8")
    assert main(["--input", str(source), "--out", str(raw), "--apply-review", str(path)]) == 1


def make_scan(path):
    image = Image.new("RGB", (840, 520), "white")
    draw = ImageDraw.Draw(image)
    draw.rectangle((100, 160, 200, 280), outline="black", width=3)
    draw.line((200, 220, 500, 220), fill="black", width=3)
    import io
    stream = io.BytesIO()
    image.save(stream, "PNG")
    with pymupdf.open() as doc:
        page = doc.new_page(width=420, height=260)
        page.insert_image(page.rect, stream=stream.getvalue())
        doc.save(path)


def test_scan_requires_ocr_and_never_mode_is_rejected(tmp_path):
    path = tmp_path / "scan.pdf"
    make_scan(path)
    with pytest.raises(ValueError, match="扫描/图片页"):
        extract_pdf(path, tmp_path / "raw", ocr="never")
    with pytest.raises(RuntimeError, match="Tesseract"):
        ocr_image(Image.new("RGB", (100, 100)), "eng", str(tmp_path / "missing.exe"))


def test_scan_pipeline_with_injected_ocr(tmp_path, monkeypatch):
    """Exercise real PDF rendering/OpenCV; OCR adapter output is a test double."""
    source = tmp_path / "scan.pdf"
    make_scan(source)
    def words(image, language, executable):
        scale = image.width / 420
        return [{"text": "U1", "bbox": [60 * scale, 60 * scale, 75 * scale, 72 * scale], "ocrConfidence": 95}]
    monkeypatch.setattr("schai_parser.pdf_schematic.ocr_image", words)
    extract_pdf(source, tmp_path / "raw")
    review = json.loads((tmp_path / "raw" / "pdf-review.json").read_text(encoding="utf-8"))
    assert review["pages"][0]["mode"] == "ocr"
    assert any(c["kind"] == "component" and c["confidence"] == "Low" for c in review["candidates"])
    assert review["pages"][0]["segments"]


def test_raster_horizontal_vertical_detection():
    image = Image.new("RGB", (400, 400), "white")
    draw = ImageDraw.Draw(image)
    draw.line((20, 200, 380, 200), fill="black", width=3)
    draw.line((200, 20, 200, 380), fill="black", width=3)
    lines, _, _ = raster_geometry(image, [], 2)
    assert len(lines) == 2
    assert len(set(connected_segments(lines, [], 2)[0])) == 2


def test_encrypted_pdf_rejected(tmp_path):
    source = tmp_path / "encrypted.pdf"
    with pymupdf.open() as doc:
        doc.new_page()
        doc.save(source, encryption=pymupdf.PDF_ENCRYPT_AES_256, owner_pw="owner", user_pw="secret")
    with pytest.raises(ValueError, match="加密"):
        extract_pdf(source, tmp_path / "raw")


def test_four_stroke_crossing_does_not_short_without_dot():
    lines = [Segment((10, 0), (10, 10)), Segment((10, 10), (10, 20)),
             Segment((0, 10), (10, 10)), Segment((10, 10), (20, 10))]
    assert len(set(connected_segments(lines, [])[0])) == 2
    assert len(set(connected_segments(lines, [(10, 10)])[0])) == 1


@pytest.mark.parametrize("center", [0.70, 1.45, -0.05, 31.45])
def test_four_stroke_crossing_across_neighbor_buckets(center):
    lines = [Segment((center - 10, center), (center, center)),
             Segment((center + .1, center), (center + 10, center)),
             Segment((center, center - 10), (center, center)),
             Segment((center, center + .1), (center, center + 10))]
    groups, crossings = connected_segments(lines, [])
    assert len(set(groups)) == 2
    assert crossings
    assert len(set(connected_segments(lines, [(center, center)])[0])) == 1


def test_rotated_pdf_preview_matches_geometry(tmp_path):
    source = tmp_path / "rotated.pdf"
    make_vector_pdf(source)
    with pymupdf.open(source) as doc:
        doc[0].set_rotation(90)
        rotated = tmp_path / "input.pdf"
        doc.save(rotated)
    before = rotated.read_bytes()
    extract_pdf(rotated, tmp_path / "raw")
    review = json.loads((tmp_path / "raw" / "pdf-review.json").read_text(encoding="utf-8"))
    assert review["pages"][0]["width"] == 420
    assert review["pages"][0]["height"] == 260
    assert Image.open(tmp_path / "raw" / "page-0001.png").size == (840, 520)
    assert rotated.read_bytes() == before


def test_manual_wire_and_pin_can_complete_missing_detection(tmp_path):
    _, raw, review = vector_review(tmp_path)
    for c in review["candidates"]:
        if c["kind"] == "wire":
            c["decision"] = "Rejected"
    wire = candidate(review["candidates"], 1, "wire", [100, 110, 250, 110],
                     x=100., y=110., x2=250., y2=110., confidence="Manual")
    wire["decision"] = "Accepted"
    assert materialize(review, raw)["pinCount"] == 2


def test_attachment_at_approved_t_junction_is_not_ambiguous(tmp_path):
    _, raw, review = vector_review(tmp_path)
    candidate(review["candidates"], 1, "wire", [175, 110, 175, 150],
              x=175., y=110., x2=175., y2=150., decision="Accepted")
    for c in review["candidates"]:
        if c["kind"] == "label" and c["netName"] == "RESET_N":
            c["x"], c["y"] = 175., 110.
    assert materialize(review, raw)["netCount"] == 1


def test_pdf_impedance_note_review_and_scope_reaches_shared_model(tmp_path):
    source = tmp_path / "notes.pdf"
    make_vector_pdf(source)
    amended = tmp_path / "annotated.pdf"
    with pymupdf.open(source) as doc:
        doc[0].insert_text((50, 220), "RESET_N impedance 100 Ohm; data rate 400 Mbps", fontsize=10)
        doc.save(amended)
    raw = tmp_path / "raw"
    extract_pdf(amended, raw)
    review = json.loads((raw / "pdf-review.json").read_text(encoding="utf-8"))
    notes = [c for c in review["candidates"] if c["kind"] == "annotation"]
    assert any("100 Ohm" in c["value"] for c in notes)
    accept_electrical(review)
    for c in notes:
        c["decision"], c["netName"] = "Accepted", "RESET_N"
    materialize(review, raw)
    design = normalize(raw, tmp_path / "model", "test")
    assert design.annotations[0].human_reviewed
    report = classify(design, [{"id": "TEST-100", "netPattern": "^RESET_N$", "topology": "Single-ended",
        "targetOhm": 100, "reference": "synthetic test requirement", "minRateMbps": 100}])
    assert report.nets[0].impedance_check == "Match"
    assert report.nets[0].signal_rate_mbps == 400
    assert report.nets[0].annotation_source == "pdf-reviewed"
