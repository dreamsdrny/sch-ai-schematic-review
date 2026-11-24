from __future__ import annotations

import json
import re
from dataclasses import dataclass
from pathlib import Path

from .models import DesignModel


@dataclass
class NetRule:
    pattern: re.Pattern[str]
    alias_sub: str = ""
    net_class: str = ""
    impedance: str = ""
    differential: bool = False


def load_netmap(path: Path) -> list[NetRule]:
    if not path.exists():
        return []
    payload = json.loads(path.read_text(encoding="utf-8"))
    rules: list[NetRule] = []
    for item in payload.get("rules", []):
        pattern = item.get("pattern")
        if not pattern:
            continue
        rules.append(
            NetRule(
                pattern=re.compile(pattern, re.IGNORECASE),
                alias_sub=item.get("alias", ""),
                net_class=item.get("netClass", ""),
                impedance=item.get("impedance", ""),
                differential=bool(item.get("differential", False)),
            )
        )
    return rules


def apply_netmap(model: DesignModel, rules: list[NetRule]) -> int:
    applied = 0
    for net in model.nets:
        hit = False
        for rule in rules:
            if not rule.pattern.search(net.display_name):
                continue
            hit = True
            if rule.alias_sub:
                alias = rule.pattern.sub(rule.alias_sub, net.display_name)
                if alias and alias != net.display_name and alias not in net.aliases:
                    net.aliases.append(alias)
            if rule.net_class:
                net.properties["Net Class"] = rule.net_class
            if rule.impedance:
                # An override is a design reference, never evidence of a drawing annotation.
                if "Impedance" not in net.properties:
                    net.properties["Impedance"] = rule.impedance
                    net.properties["Impedance Source"] = "netmap"
            if rule.differential:
                net.properties.setdefault("Differential Pair", "mapped")
        if hit:
            applied += 1
    return applied
