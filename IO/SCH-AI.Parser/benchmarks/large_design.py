"""Repeatable synthetic hot-path benchmark; outputs timings, not correctness claims."""
from __future__ import annotations

import argparse
import json
import tempfile
import time
from pathlib import Path

from schai_parser.impedance import audit
from schai_parser.models import DesignModel, HighSpeedNet, HighSpeedReport, NetModel, SchematicAnnotation
from schai_parser.pdf_geometry import Segment, nearest_segment, connected_segments
from schai_parser.pspice_sch import parse_sch


def run(size: int) -> dict:
    model = DesignModel(nets=[NetModel(id=f"n{i}", display_name=f"CUSTOM_{i}", page=f"P{i % 10}") for i in range(size)],
        annotations=[SchematicAnnotation(text=f"CUSTOM_{i} impedance single-ended 50 Ohm; design clock 80MHz", page=f"P{i % 10}")
                     for i in range(0, size, 25)])
    report = HighSpeedReport(nets=[HighSpeedNet(net_id=n.id, net=n.display_name, topology="Single-ended") for n in model.nets])
    start = time.perf_counter()
    audit(model, report)
    impedance = time.perf_counter() - start
    lines = [Segment((i * 10., 0.), (i * 10. + 5., 0.)) for i in range(size)]
    start = time.perf_counter()
    import schai_parser.pdf_geometry as geometry_module
    index = geometry_module.SegmentIndex(lines) if hasattr(geometry_module, "SegmentIndex") else None
    for i in range(0, size, 5):
        assert nearest_segment((i * 10. + 1, 0), lines, 2, index=index) == i
    geometry = time.perf_counter() - start
    start = time.perf_counter()
    roots, _ = connected_segments(lines, [])
    assert len(set(roots)) == size
    connectivity = time.perf_counter() - start
    with tempfile.TemporaryDirectory(prefix="schai-benchmark-") as directory:
        path = Path(directory)
        parts = [f"part {i} R {i * 10} 0 h\na 0 REFDES=R{i}\na 0 VALUE=10k" for i in range(size)]
        joints = [f"j {i * 10} 0\n+ p {i} 1\nj {i * 10 + 5} 0\n+ p {i} 2" for i in range(size)]
        source = path / "large.sch"
        source.write_text("*version 6.0\n@parts\n" + "\n".join(parts) + "\n@junction\n" + "\n".join(joints), encoding="utf-8")
        start = time.perf_counter()
        summary = parse_sch(source, path / "raw")
        pspice = time.perf_counter() - start
        assert summary["componentCount"] == size and summary["pinCount"] == size * 2
    return {"size": size, "annotations": len(model.annotations), "impedanceSeconds": impedance,
            "nearestSegmentSeconds": geometry, "connectivitySeconds": connectivity, "pspiceSeconds": pspice}


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("--size", type=int, default=5000)
    parser.add_argument("--out", type=Path, required=True)
    args = parser.parse_args()
    result = run(args.size)
    args.out.parent.mkdir(parents=True, exist_ok=True)
    args.out.write_text(json.dumps(result, indent=2), encoding="utf-8")
    print(json.dumps(result, indent=2))
