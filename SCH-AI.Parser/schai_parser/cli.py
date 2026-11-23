from __future__ import annotations

import argparse
import json
import sys
import traceback
from pathlib import Path

from .analysis import analyze, write_analysis
from .facts import extract_facts, write_facts
from .highspeed import classify, write_highspeed
from .netmap import apply_netmap, load_netmap
from .normalizer import normalize, write_model


def build_parser() -> argparse.ArgumentParser:
    parser = argparse.ArgumentParser(
        prog="schai-parser",
        description="Normalize and analyze OrCAD Capture extraction output.",
    )
    parser.add_argument("--raw", required=True, help="Directory containing raw JSONL extraction output.")
    parser.add_argument("--out", required=True, help="Directory for normalized model and analysis output.")
    parser.add_argument("--design-id", required=True, help="Stable design id assigned by SCH-AI.Data.")
    parser.add_argument("--source-hash", default="", help="SHA256 of the source design file.")
    parser.add_argument("--source-file", default=None, help="Original source design path.")
    parser.add_argument("--name", default=None, help="Display name override.")
    parser.add_argument("--netmap", default=None, help="Optional JSON net map (alias/class overrides).")
    return parser


def main(argv: list[str] | None = None) -> int:
    args = build_parser().parse_args(argv)
    raw_dir = Path(args.raw).resolve()
    out_dir = Path(args.out).resolve()

    try:
        model = normalize(
            raw_dir=raw_dir,
            out_dir=out_dir,
            design_id=args.design_id,
            source_hash=args.source_hash,
            source_file=args.source_file,
            name=args.name,
        )
        if args.netmap:
            netmap_path = Path(args.netmap).resolve()
            if netmap_path.exists():
                applied = apply_netmap(model, load_netmap(netmap_path))
                print(f"NETMAP: applied to {applied} nets from {netmap_path}")
        facts = extract_facts(model)
        write_facts(facts, out_dir)
        highspeed = classify(model)
        write_highspeed(highspeed, out_dir)
        write_model(model, out_dir)

        analysis = analyze(model, facts)
        write_analysis(analysis, out_dir)

        summary = {
            "designId": model.design_id,
            "name": model.name,
            "pageCount": model.summary.page_count,
            "componentCount": model.summary.component_count,
            "pinCount": model.summary.pin_count,
            "netCount": model.summary.net_count,
            "icCount": model.summary.ic_count,
            "findingCount": len(analysis.findings),
            "icRelationCount": len(analysis.ic_relations),
            "powerRailCount": facts.summary.get("powerRailCount", 0),
            "connectorCount": facts.summary.get("connectorCount", 0),
            "clockCount": facts.summary.get("clockCount", 0),
            "highSpeedCount": highspeed.summary.get("highSpeedCount", 0),
            "impedanceControlCount": highspeed.summary.get("impedanceControlCount", 0),
            "modelPath": str(out_dir / "design.json"),
            "analysisPath": str(out_dir / "analysis.json"),
            "factsPath": str(out_dir / "facts.json"),
            "highSpeedPath": str(out_dir / "highspeed.json"),
        }
        print(json.dumps(summary, ensure_ascii=False))
        return 0
    except Exception as exc:
        print(f"SCH-AI parser failed: {exc}", file=sys.stderr)
        traceback.print_exc()
        return 1
