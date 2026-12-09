"""Local PDF schematic extraction, review and raw-model export.

PDF topology is a hypothesis, not a native netlist. Every component, pin, label,
junction and cross-page union requires an explicit review decision. Unapproved
objects are retained as evidence, but excluded from the analysis graph.
"""
from __future__ import annotations

import argparse
import hashlib
import json
import math
import os
import re
import shutil
import sys
import traceback
from collections import defaultdict
from pathlib import Path

from .pdf_geometry import Segment, SegmentIndex, Union, connected_segments, nearest_segment
from .impedance import parse_impedance, RATE_RE

REF = re.compile(r"^(?:R|C|L|U|IC|Q|D|J|CN|P|TP|FB|F|Y|X|VR|RV)\d+[A-Z]?$", re.I)
NET = re.compile(r"^(?:[A-Z_][A-Z0-9_./+\-]*|\+?\d+(?:V\d*|\.\d+V))$", re.I)
VALUE = re.compile(r"^(?:\d+(?:\.\d+)?\s*[RkKmMuUnNpP](?:\d+)?(?:[FfHhΩ])?|\d+(?:\.\d+)?(?:[FfHhΩ]|MHz|kHz)|[A-Z][A-Z0-9_\-]{3,})$")
MARKER = re.compile(r"(?:\[\s*\d+(?:\s*[,./-]\s*\d+)*\s*\]|(?:PAGE|SHEET)\s*\d+)", re.I)


def write_json(path: Path, payload: dict) -> None:
    path.write_text(json.dumps(payload, ensure_ascii=False, indent=2, allow_nan=False), encoding="utf-8")


def center(box: list[float]) -> tuple[float, float]:
    return ((box[0] + box[2]) / 2, (box[1] + box[3]) / 2)


def inside(point: tuple[float, float], box: list[float], margin: float = 0) -> bool:
    return box[0] - margin <= point[0] <= box[2] + margin and box[1] - margin <= point[1] <= box[3] + margin


def candidate(items: list[dict], page: int, kind: str, box: list[float], **fields) -> dict:
    item = {"id": f"p{page}-{kind}-{len(items) + 1:05d}", "page": page, "kind": kind,
            "bbox": [round(float(x), 3) for x in box], "x": round(center(box)[0], 3),
            "y": round(center(box)[1], 3), "confidence": "Low", "decision": "Pending",
            "refDes": "", "pinNumber": "", "pinName": "", "netName": "", "value": "",
            "componentId": "", "targetId": "", "targetPage": 0, "x2": 0., "y2": 0., "reason": "", **fields}
    items.append(item)
    return item


def ocr_image(image, language: str, tesseract: str | None = None) -> list[dict]:
    import pytesseract
    executable = tesseract or os.environ.get("SCHAI_TESSERACT") or shutil.which("tesseract")
    if not executable:
        default = Path(r"C:\Program Files\Tesseract-OCR\tesseract.exe")
        executable = str(default) if default.exists() else None
    if not executable or not Path(executable).is_file():
        raise RuntimeError("扫描 PDF 需要本地 Tesseract OCR。请安装 Tesseract 5 与语言包，"
                           "设置 SCHAI_TESSERACT 指向 tesseract.exe；不会上传文件或用空结果代替 OCR。")
    pytesseract.pytesseract.tesseract_cmd = executable
    data = pytesseract.image_to_data(image, lang=language, config="--psm 11",
                                     output_type=pytesseract.Output.DICT, timeout=90)
    words = []
    for i, text in enumerate(data["text"]):
        text = text.strip()
        confidence = float(data["conf"][i])
        if not text or confidence < 0:
            continue
        x, y, w, h = (data[key][i] for key in ("left", "top", "width", "height"))
        words.append({"text": text, "bbox": [x, y, x + w, y + h], "ocrConfidence": confidence})
    return words


def raster_geometry(image, words: list[dict], scale: float) -> tuple[list[Segment], list[list[float]], list[tuple[float, float]]]:
    import cv2
    import numpy as np
    gray = cv2.cvtColor(np.asarray(image.convert("RGB")), cv2.COLOR_RGB2GRAY)
    binary = cv2.threshold(gray, 0, 255, cv2.THRESH_BINARY_INV | cv2.THRESH_OTSU)[1]
    # Keep text pixels out of the wire detector (text is still in the review evidence).
    for word in words:
        x0, y0, x1, y1 = [int(x) for x in word["bbox"]]
        cv2.rectangle(binary, (max(0, x0 - 2), max(0, y0 - 2)), (x1 + 2, y1 + 2), 0, -1)
    horizontal = cv2.morphologyEx(binary, cv2.MORPH_OPEN, cv2.getStructuringElement(cv2.MORPH_RECT, (max(8, int(8 * scale)), 1)))
    vertical = cv2.morphologyEx(binary, cv2.MORPH_OPEN, cv2.getStructuringElement(cv2.MORPH_RECT, (1, max(8, int(8 * scale)))))
    lines = []
    for mask, is_horizontal in ((horizontal, True), (vertical, False)):
        count, _, stats, _ = cv2.connectedComponentsWithStats(mask)
        for x, y, w, h, area in stats[1:count]:
            if area < 8:
                continue
            a = (x / scale, (y + h / 2) / scale) if is_horizontal else ((x + w / 2) / scale, y / scale)
            b = ((x + w) / scale, a[1]) if is_horizontal else (a[0], (y + h) / scale)
            lines.append(Segment(a, b))
    boxes, dots = [], []
    contours, _ = cv2.findContours(binary, cv2.RETR_LIST, cv2.CHAIN_APPROX_SIMPLE)
    for contour in contours:
        x, y, w, h = cv2.boundingRect(contour)
        area = cv2.contourArea(contour)
        if 10 * scale <= w <= 250 * scale and 10 * scale <= h <= 250 * scale:
            approx = cv2.approxPolyDP(contour, .025 * cv2.arcLength(contour, True), True)
            if len(approx) == 4 and area / (w * h) > .7:
                boxes.append([x / scale, y / scale, (x + w) / scale, (y + h) / scale])
        if 1.5 * scale <= w <= 6 * scale and .65 <= w / max(h, 1) <= 1.5 and area / (w * h) > .5:
            dots.append(((x + w / 2) / scale, (y + h / 2) / scale))
    return lines, boxes, dots


def vector_geometry(page) -> tuple[list[Segment], list[list[float]], list[tuple[float, float]]]:
    lines, boxes, dots = [], [], []
    for drawing in page.get_drawings():
        rect = drawing["rect"]
        # Small filled vector paths (often circles) are junction candidates, not approved dots.
        if drawing.get("fill") is not None and 1 <= rect.width <= 6 and 1 <= rect.height <= 6:
            dots.append((rect.x0 + rect.width / 2, rect.y0 + rect.height / 2))
            continue
        for item in drawing["items"]:
            if item[0] == "l":
                line = Segment(tuple(item[1]), tuple(item[2]))
                if line.length >= 2:
                    lines.append(line)
            elif item[0] == "re":
                r = item[1]
                if 4 <= r.width <= 250 and 4 <= r.height <= 250:
                    boxes.append(list(r))
                else:
                    points = [(r.x0, r.y0), (r.x1, r.y0), (r.x1, r.y1), (r.x0, r.y1)]
                    lines.extend(Segment(points[i], points[(i + 1) % 4]) for i in range(4))
        # Non-rectangular symbols (zigzag/plates/diode) are potential body bounds.
        if 4 <= rect.width <= 50 and 4 <= rect.height <= 50:
            boxes.append(list(rect))
        elif drawing.get("closePath") and 4 <= rect.width <= 250 and 4 <= rect.height <= 250:
            boxes.append(list(rect))
    # Rectangles may be listed both as explicit items and drawing bounds.
    boxes = list({tuple(round(x, 3) for x in box): box for box in boxes}.values())
    return lines, boxes, dots


def detect_page(number: int, width: float, height: float, words: list[dict], lines: list[Segment],
                boxes: list[list[float]], dots: list[tuple[float, float]], mode: str, items: list[dict]) -> dict:
    components = []
    used_boxes: set[int] = set()
    ref_words = [word for word in words if REF.fullmatch(word["text"].strip())]
    for word in ref_words:
        point = center(word["bbox"])
        ranked = sorted((math.dist(point, center(box)), i) for i, box in enumerate(boxes)
                        if i not in used_boxes and min(box[2] - box[0], box[3] - box[1]) >= 4)
        body = None
        if ranked and ranked[0][0] < 75:
            used_boxes.add(ranked[0][1])
            body = boxes[ranked[0][1]]
        nearby = [w for w in words if w is not word and not REF.fullmatch(w["text"]) and
                  VALUE.fullmatch(w["text"]) and math.dist(center(w["bbox"]), point) < 35]
        value = min(nearby, key=lambda w: math.dist(center(w["bbox"]), point))["text"] if nearby else ""
        component = candidate(items, number, "component", body or word["bbox"],
                              refDes=word["text"], value=value, bodyBox=body,
                              confidence="Medium" if body and mode == "vector" else "Low",
                              reason="位号 + 邻近图形关联；须核对符号范围与 Value，不能把跨页引用/标题当器件。")
        components.append(component)
    bodies = [c["bodyBox"] for c in components if c.get("bodyBox")]
    # Remove borders/internal symbol strokes. Body contact stays at the outer edge.
    # Do not conduct through symbol internals or around rectangular symbol outlines.
    wires = [line for line in lines if not any(
        inside(center([*line.a, *line.b]), box, -0.5) or
        (inside(line.a, box, .5) and inside(line.b, box, .5)) for box in bodies)]
    roots, crossings = connected_segments(wires, [], 1.5 if mode == "vector" else 2)
    wire_index = SegmentIndex(wires)
    # Join horizontally adjacent words into note lines (e.g. '100 Ohm differential').
    # They remain review candidates, never automatic constraints or net labels.
    note_lines: list[list[dict]] = []
    for word in sorted(words, key=lambda w: (center(w["bbox"])[1], w["bbox"][0])):
        row = next((r for r in reversed(note_lines) if abs(center(r[0]["bbox"])[1] - center(word["bbox"])[1]) < 4), None)
        if row is None:
            note_lines.append([word])
        else:
            row.append(word)
    for row in note_lines:
        row.sort(key=lambda w: w["bbox"][0])
        chunks: list[list[dict]] = [[]]
        for word in row:
            if chunks[-1] and word["bbox"][0] - chunks[-1][-1]["bbox"][2] > 24:
                chunks.append([])
            chunks[-1].append(word)
        for chunk in chunks:
            text = " ".join(w["text"] for w in chunk)
            if not parse_impedance(text, property_value=True, allow_bare=False) and not RATE_RE.search(text):
                continue
            box = [min(w["bbox"][0] for w in chunk), min(w["bbox"][1] for w in chunk),
                   max(w["bbox"][2] for w in chunk), max(w["bbox"][3] for w in chunk)]
            candidate(items, number, "annotation", box, value=text,
                      reason="阻抗/设计速率注释：填 Net name 明确绑定网络后批准；不能把电阻标值当走线阻抗，PDF/OCR 内容须核对。")
    seen_pins: set[tuple[str, float, float]] = set()
    used_pin_words: set[int] = set()
    for component in components:
        box = component.get("bodyBox")
        if not box:
            continue
        for line in wires:
            for endpoint, outer in ((line.a, line.b), (line.b, line.a)):
                if not inside(endpoint, box, 2) or inside(outer, box, -2):
                    continue
                edge_distance = min(abs(endpoint[0] - box[0]), abs(endpoint[0] - box[2]),
                                    abs(endpoint[1] - box[1]), abs(endpoint[1] - box[3]))
                if edge_distance > 2:
                    continue
                key = (component["id"], round(endpoint[0]), round(endpoint[1]))
                if key in seen_pins:
                    continue
                seen_pins.add(key)
                numbers = [(math.dist(center(w["bbox"]), endpoint), i, w) for i, w in enumerate(words)
                           if re.fullmatch(r"\d{1,4}", w["text"]) and math.dist(center(w["bbox"]), endpoint) < 16]
                number_word = min(numbers, default=None)
                if number_word:
                    used_pin_words.add(number_word[1])
                names = [w for w in words if NET.fullmatch(w["text"]) and inside(center(w["bbox"]), box) and
                         math.dist(center(w["bbox"]), endpoint) < 30 and not REF.fullmatch(w["text"])]
                name = min(names, key=lambda w: math.dist(center(w["bbox"]), endpoint))["text"] if names else ""
                candidate(items, number, "pin", [endpoint[0] - 2, endpoint[1] - 2, endpoint[0] + 2, endpoint[1] + 2],
                          refDes=component["refDes"], componentId=component["id"],
                          pinNumber=number_word[2]["text"] if number_word else "", pinName=name,
                          reason="符号边界与线端接触；必须确认引脚编号/名称（缺编号不导出，禁止虚构编号）。")
    for i, word in enumerate(words):
        text = word["text"].strip()
        if i in used_pin_words or REF.fullmatch(text) or not NET.fullmatch(text) or len(text) < 2:
            continue
        if any(inside(center(word["bbox"]), box) for box in bodies):
            continue
        idx = nearest_segment(center(word["bbox"]), wires, 14, roots, wire_index)
        if idx is not None:
            point = center(word["bbox"])
            # Position of label-to-wire association remains editable during review.
            line = wires[idx]
            dx, dy = line.b[0] - line.a[0], line.b[1] - line.a[1]
            t = max(0., min(1., ((point[0] - line.a[0]) * dx + (point[1] - line.a[1]) * dy) / max(dx * dx + dy * dy, 1e-8)))
            item = candidate(items, number, "label", word["bbox"], netName=text,
                             reason="邻近文字可能是网名，也可能是标值/注释；确认后同页同名标签才合并。")
            item["x"], item["y"] = round(line.a[0] + t * dx, 3), round(line.a[1] + t * dy, 3)
        if MARKER.search(text):
            candidate(items, number, "marker", word["bbox"], value=text, reason="跨页标记需核对目标页。")
    # Preserve cross-page tokens even when the words were not viable net labels.
    for word in words:
        if MARKER.search(word["text"]) and not any(c["kind"] == "marker" and c["page"] == number and c["value"] == word["text"] for c in items):
            candidate(items, number, "marker", word["bbox"], value=word["text"], reason="跨页标记证据；使用 crossPage 候选明确合并目标。")
    for point in dots:
        candidate(items, number, "junction", [point[0] - 3, point[1] - 3, point[0] + 3, point[1] + 3],
                  reason="小实心图形/圆点候选，确认后才能合并交叉线。")
    for point in crossings:
        candidate(items, number, "crossing", [point[0] - 3, point[1] - 3, point[0] + 3, point[1] + 3],
                  reason="无连接点的交叉默认不相连；确为连接时将 Kind 改成 junction 后批准。")
    for index, line in enumerate(wires):
        candidate(items, number, "wire", [min(line.a[0], line.b[0]), min(line.a[1], line.b[1]),
                                          max(line.a[0], line.b[0]), max(line.a[1], line.b[1])],
                  segmentIndex=index, confidence="Medium" if mode == "vector" else "Low",
                  x=line.a[0], y=line.a[1], x2=line.b[0], y2=line.b[1],
                  reason="线段候选；确认是导线而非边框/符号/尺寸线后批准。")
    return {"number": number, "name": f"PDF-{number}", "width": width, "height": height,
            "mode": mode, "words": words, "segments": [{"a": list(line.a), "b": list(line.b)} for line in wires],
            "candidateWireCount": len(wires), "candidateNetCount": len(set(roots))}


def extract_pdf(source: Path, out: Path, name: str | None = None, *, ocr: str = "auto",
                language: str = "eng", tesseract: str | None = None, dpi: int = 200) -> dict:
    import pymupdf
    from PIL import Image
    out.mkdir(parents=True, exist_ok=True)
    source_hash = hashlib.sha256(source.read_bytes()).hexdigest()
    items, pages = [], []
    with pymupdf.open(source) as document:
        if document.needs_pass:
            raise ValueError("PDF 已加密，请在原软件中导出未加密副本。")
        if len(document) == 0:
            raise ValueError("PDF 没有页面。")
        if len(document) > 200:
            raise ValueError("单次 PDF 提取最多 200 页，请拆分后读取。")
        for index, page in enumerate(document):
            # Text/drawings use unrotated coordinates; render the same coordinate space.
            # This changes only the in-memory document, never saves the source PDF.
            page.set_rotation(0)
            words = [{"text": w[4], "bbox": list(w[:4]), "ocrConfidence": None} for w in page.get_text("words")]
            if len(words) > 50000:
                raise ValueError("PDF 单页文字超过 50000 项，请裁剪有效区域。")
            lines, boxes, dots = vector_geometry(page)
            # Raster-only or sparse hybrid pages must not silently become empty netlists.
            image_area = sum(info["bbox"][2] - info["bbox"][0] > page.rect.width * .3 and
                             info["bbox"][3] - info["bbox"][1] > page.rect.height * .3
                             for info in page.get_image_info())
            scanned = ocr == "always" or (ocr == "auto" and bool(image_area))
            if ocr == "never" and image_area and (len(lines) < 3 or not words):
                raise ValueError(f"PDF 第 {index + 1} 页是扫描/图片页，不能在 --ocr never 下重建电路。")
            mode = "vector"
            preview_scale = min(2., 3000 / max(page.rect.width, page.rect.height))
            preview = page.get_pixmap(matrix=pymupdf.Matrix(preview_scale, preview_scale), alpha=False)
            preview.save(out / f"page-{index + 1:04d}.png")
            if scanned:
                scale = dpi / 72
                if page.rect.width * page.rect.height * scale * scale > 40_000_000:
                    raise ValueError("扫描页超过 4000 万像素，请降低 --dpi 或裁剪页面。")
                pix = page.get_pixmap(matrix=pymupdf.Matrix(scale, scale), alpha=False)
                image = Image.frombytes("RGB", [pix.width, pix.height], pix.samples)
                pixel_words = ocr_image(image, language, tesseract)
                lines, boxes, dots = raster_geometry(image, pixel_words, scale)
                words = [{**w, "bbox": [x / scale for x in w["bbox"]]} for w in pixel_words]
                mode = "ocr"
            if not words and not lines:
                raise ValueError(f"PDF 第 {index + 1} 页没有可提取的文字/线条；扫描件请启用 OCR。")
            data = detect_page(index + 1, page.rect.width, page.rect.height, words, lines, boxes, dots, mode, items)
            data["previewPath"] = str((out / f"page-{index + 1:04d}.png").resolve())
            pages.append(data)
            print(f"PDF page {index + 1}: {mode}, words={len(words)}, wires={len(lines)}")
    labels = [item for item in items if item["kind"] == "label"]
    groups: dict[str, list[dict]] = defaultdict(list)
    for item in labels:
        groups[item["netName"]].append(item)
    for net_name, labels in groups.items():
        anchor = labels[0]
        for label in labels[1:]:
            if label["page"] != anchor["page"]:
                candidate(items, anchor["page"], "crossPage", anchor["bbox"], netName=net_name,
                          componentId=anchor["id"], targetId=label["id"], targetPage=label["page"],
                          reason="跨页同名网不自动相连；核对端口作用域、层级和标记后批准。")
    review = {"schemaVersion": "schai/pdf-review/1.0", "sourceHash": source_hash,
              "sourceFile": str(source.resolve()), "name": name or source.stem,
              "pages": pages, "candidates": items, "completed": False}
    write_json(out / "pdf-review.json", review)
    # Output empty/unapproved model too: service may not parse it until the review callback.
    return materialize(review, out)


def materialize(review: dict, out: Path) -> dict:
    if review.get("schemaVersion") != "schai/pdf-review/1.0":
        raise ValueError("不支持的 PDF 确认文件版本。")
    items = review["candidates"]
    if not isinstance(items, list) or len(items) > 100000:
        raise ValueError("PDF 候选必须为数组且不超过 100000 项。")
    page_by_number = {p["number"]: p for p in review["pages"]}
    if len(page_by_number) != len(review["pages"]) or not page_by_number:
        raise ValueError("PDF 页面编号重复或为空。")
    for page in review["pages"]:
        if not all(isinstance(page.get(key), (int, float)) and not isinstance(page[key], bool) and
                   math.isfinite(page[key]) and 0 < page[key] <= 100000 for key in ("width", "height")):
            raise ValueError("PDF 页面尺寸不合法。")
    if len({c["id"] for c in items}) != len(items):
        raise ValueError("PDF 候选 ID 重复，无法安全关联。")
    valid_kinds = {"component", "pin", "label", "wire", "junction", "crossing", "crossPage", "marker", "annotation"}
    for c in items:
        box = c.get("bbox")
        if not isinstance(box, list) or len(box) != 4 or not all(
                isinstance(v, (int, float)) and not isinstance(v, bool) and math.isfinite(v) for v in box):
            raise ValueError(f"{c.get('id')}: bbox 必须包含四个有限坐标。")
        if box[0] > box[2] or box[1] > box[3]:
            raise ValueError(f"{c.get('id')}: bbox 范围倒置。")
        if c["kind"] not in valid_kinds or c["decision"] not in {"Accepted", "Rejected", "Pending"}:
            raise ValueError(f"{c['id']}: Kind 或 Decision 不合法。")
        if c["page"] not in page_by_number:
            raise ValueError(f"{c['id']}: 页面不存在。")
        page = page_by_number[c["page"]]
        if not all(isinstance(c.get(key), (int, float)) and not isinstance(c[key], bool) and math.isfinite(c[key]) for key in ("x", "y")) or not inside((c["x"], c["y"]), [0, 0, page["width"], page["height"]], 3):
            raise ValueError(f"{c['id']}: 坐标超出页面或不合法。")
        if c["kind"] == "wire":
            if "segmentIndex" in c and not 0 <= c["segmentIndex"] < len(page["segments"]):
                raise ValueError(f"{c['id']}: 线段索引无效。")
            end = (c.get("x2", 0), c.get("y2", 0))
            if not all(isinstance(v, (int, float)) and not isinstance(v, bool) and math.isfinite(v) for v in end) or not inside(end, [0, 0, page["width"], page["height"]], 3):
                raise ValueError(f"{c['id']}: 线段终点超出页面。")
            if math.dist((c["x"], c["y"]), end) < .5:
                raise ValueError(f"{c['id']}: 线段长度不足。")
    accepted = [c for c in items if c["decision"] == "Accepted"]
    components, pins, nets, pages = [], [], [], []
    component_keys: dict[str, str] = {}
    component_by_candidate = {c["id"]: c for c in accepted if c["kind"] == "component"}
    ref_keys = set()
    for c in accepted:
        if c["kind"] != "component":
            continue
        if not REF.fullmatch(c["refDes"].strip()):
            raise ValueError(f"{c['id']}: 器件位号必须如 U1/R1/J1。")
        if (c["page"], c["refDes"].upper()) in ref_keys:
            raise ValueError(f"{c['id']}: 同页器件位号重复，请拒绝重复候选。")
        ref_keys.add((c["page"], c["refDes"].upper()))
        page = f"PDF-{c['page']}"
        key = f"{page}|{c['refDes']}|{c['id']}"
        component_keys[c["id"]] = key
        components.append({"componentKey": key, "refDes": c["refDes"], "value": c["value"], "page": page,
                           "partNumber": "", "footprint": "", "pinCount": 0,
                           "locationX": round(c["x"]), "locationY": round(c["y"]),
                           "properties": {"Source": "PDF", "PDFCandidateId": c["id"], "PDFConfidence": c["confidence"],
                                          "PDFBounds": json.dumps(c["bbox"]), "PDFHumanDecision": "Accepted"}})
    graph_groups = []
    label_groups: dict[str, int] = {}
    errors = []
    for page in review["pages"]:
        number = page["number"]
        lines = [Segment((c["x"], c["y"]), (c["x2"], c["y2"]))
                 for c in accepted if c["page"] == number and c["kind"] == "wire"]
        dots = [(c["x"], c["y"]) for c in accepted if c["page"] == number and c["kind"] == "junction"]
        roots, _ = connected_segments(lines, dots, 1.5 if page["mode"] == "vector" else 2)
        line_index = SegmentIndex(lines)
        roots_to_group: dict[int, int] = {}
        same_names: dict[str, list[int]] = defaultdict(list)
        for c in accepted:
            if c["page"] != number or c["kind"] not in {"pin", "label"}:
                continue
            idx = nearest_segment((c["x"], c["y"]), lines, 3, roots, line_index)
            if idx is None:
                raise ValueError(f"{c['id']}: 坐标没有唯一邻近线段，请修正或拒绝候选。")
            root = roots[idx]
            if root not in roots_to_group:
                roots_to_group[root] = len(graph_groups)
                graph_groups.append({"pages": {number}, "labels": [], "pins": []})
            group_id = roots_to_group[root]
            group = graph_groups[group_id]
            if c["kind"] == "label":
                if not c["netName"].strip():
                    raise ValueError(f"{c['id']}: 批准的网名不能为空。")
                group["labels"].append(c)
                label_groups[c["id"]] = group_id
                same_names[c["netName"]].append(group_id)
            else:
                if c["componentId"] not in component_keys or not c["pinNumber"].strip():
                    raise ValueError(f"{c['id']}: 请先批准所属器件并填写真实引脚编号。")
                if component_by_candidate[c["componentId"]]["page"] != c["page"]:
                    raise ValueError(f"{c['id']}: 引脚与所属器件不在同一页。")
                group["pins"].append(c)
        pages.append({"name": page["name"], "pageKey": page["name"], "number": number,
                      "wireCount": len(lines), "partCount": sum(c["page"] == page["name"] for c in components)})
        # Defer union of same-page named nets until all groups have stable global indexes.
        for ids in same_names.values():
            for other in ids[1:]:
                errors.append((ids[0], other))
    union = Union(len(graph_groups))
    for left, right in errors:
        union.join(left, right)
    for c in accepted:
        if c["kind"] != "crossPage":
            continue
        a, b = c["componentId"], c["targetId"]
        if a not in label_groups or b not in label_groups:
            raise ValueError(f"{c['id']}: 跨页关系两端网名必须先批准。")
        union.join(label_groups[a], label_groups[b])
    merged: dict[int, dict] = {}
    for index, group in enumerate(graph_groups):
        root = union.find(index)
        target = merged.setdefault(root, {"pages": set(), "labels": [], "pins": []})
        target["pages"].update(group["pages"])
        target["labels"].extend(group["labels"])
        target["pins"].extend(group["pins"])
    pin_keys = set()
    for index, group in enumerate(merged.values()):
        key = f"pdf_net_{index + 1}"
        names = sorted({c["netName"] for c in group["labels"]})
        if len(names) > 1:
            raise ValueError(f"网络包含冲突网名 {names}，请核对连接点与标签，禁止静默合并。")
        net_name = names[0] if names else f"net_pdf_{index + 1}"
        members = []
        for c in group["pins"]:
            component_key = component_keys[c["componentId"]]
            pin_key = (component_key, c["pinNumber"])
            if pin_key in pin_keys:
                raise ValueError(f"{c['refDes']}.{c['pinNumber']} 引脚重复，请修正候选。")
            pin_keys.add(pin_key)
            page_name = f"PDF-{c['page']}"
            member = {"componentKey": component_key, "refDes": component_by_candidate[c["componentId"]]["refDes"], "pinNumber": c["pinNumber"],
                      "pinName": c["pinName"], "pinTypeCode": 0, "page": page_name}
            members.append(member)
            pins.append({**member, "pinKey": c["id"], "pinIndex": len(pins), "netKey": key, "netName": net_name,
                         "isNoConnect": False, "properties": {"Source": "PDF", "PDFCandidateId": c["id"],
                         "PDFBounds": json.dumps(c["bbox"]), "PDFPosition": f"{c['x']},{c['y']}",
                         "PDFConfidence": c["confidence"], "PDFHumanDecision": "Accepted"}})
        nets.append({"netKey": key, "name": net_name, "displayName": net_name, "page": f"PDF-{min(group['pages'])}",
                     "pages": [f"PDF-{p}" for p in sorted(group['pages'])],
                     "aliases": names, "members": members, "properties": {"Source": "PDF", "HumanReviewed": "true",
                     "PDFPages": ",".join(str(p) for p in sorted(group["pages"])),
                     "PDFLabelCandidates": ",".join(c["id"] for c in group["labels"])}})
    if review.get("completed") and (not components or not pins or not nets):
        raise ValueError("至少须批准器件、真实引脚和关联导线才能分析；仅有文字不能生成有效电气报告。")
    for c in components:
        c["pinCount"] = sum(p["componentKey"] == c["componentKey"] for p in pins)
        c["isIc"] = c["refDes"].upper().startswith(("U", "IC"))
    pending = sum(c["decision"] == "Pending" for c in items)
    summary = {"pageCount": len(pages), "componentCount": len(components), "pinCount": len(pins), "netCount": len(nets),
               "pendingReviewCount": pending}
    out.mkdir(parents=True, exist_ok=True)
    write_json(out / "design.json", {"schemaVersion": "sch-data/raw/1.0", "name": review["name"],
               "sourceFile": review["sourceFile"], "sourceKind": "Pdf", "cadenceVersion": "N/A (PDF)",
               "extractorVersion": "schai-pdf/0.1.0",
               "extractionConfidence": "Low" if any(p["mode"] == "ocr" for p in review["pages"]) or
                   any(c["confidence"] == "Low" for c in accepted) else "Medium",
               "humanReviewed": bool(review.get("completed")), "pendingReviewCount": pending,
               "reviewer": review.get("reviewer", ""), "reviewedUtc": review.get("reviewedUtc"), **summary})
    for filename, rows in (("pages", pages), ("components", components), ("pins", pins), ("nets", nets)):
        (out / f"{filename}.jsonl").write_text("".join(json.dumps(row, ensure_ascii=False) + "\n" for row in rows), encoding="utf-8")
    write_json(out / "summary.json", summary)
    annotations = [{"text": c["value"], "page": f"PDF-{c['page']}", "source": "pdf-reviewed",
                    "netNames": [n.strip() for n in c["netName"].split(";") if n.strip()], "humanReviewed": True,
                    "evidence": f"candidate={c['id']}; bbox={c['bbox']}; reviewer={review.get('reviewer', '')}"}
                   for c in accepted if c["kind"] == "annotation"]
    (out / "annotations.jsonl").write_text("".join(json.dumps(a, ensure_ascii=False) + "\n" for a in annotations), encoding="utf-8")
    (out / "errors.jsonl").write_text(json.dumps({"kind": "pdf-review", "message": "PDF 是人工确认后的局部图形重建，不是完整原生网表。",
                                                  "pendingReviewCount": pending}, ensure_ascii=False) + "\n", encoding="utf-8")
    return summary


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description="Local PDF schematic extraction and human-reviewed topology export")
    parser.add_argument("--input", required=True)
    parser.add_argument("--out", required=True)
    parser.add_argument("--name")
    parser.add_argument("--apply-review", help="Review JSON produced by extraction and edited by a reviewer")
    parser.add_argument("--ocr", choices=["auto", "always", "never"], default="auto")
    parser.add_argument("--ocr-lang", default=os.environ.get("SCHAI_OCR_LANG", "eng"))
    parser.add_argument("--tesseract")
    parser.add_argument("--dpi", type=int, default=200)
    args = parser.parse_args(argv)
    try:
        source, out = Path(args.input).resolve(), Path(args.out).resolve()
        if args.apply_review:
            review = json.loads(Path(args.apply_review).read_text(encoding="utf-8"))
            if review["sourceHash"].lower() != hashlib.sha256(source.read_bytes()).hexdigest():
                raise ValueError("PDF 确认文件与输入 SHA256 不匹配，请重新提取。")
            if not review.get("completed"):
                raise ValueError("请先人工确认 PDF 候选再导出网表。")
            result = materialize(review, out)
        else:
            if not 72 <= args.dpi <= 400:
                raise ValueError("OCR DPI 必须在 72–400 之间。")
            result = extract_pdf(source, out, args.name, ocr=args.ocr, language=args.ocr_lang,
                                 tesseract=args.tesseract, dpi=args.dpi)
        print(json.dumps(result, ensure_ascii=False))
        return 0
    except Exception as exc:
        print(f"PDF 提取失败: {exc}", file=sys.stderr)
        traceback.print_exc()
        return 1


if __name__ == "__main__":
    raise SystemExit(main())
