from __future__ import annotations

import json
import re
from dataclasses import dataclass
from pathlib import Path

from .models import DesignModel
from .safe_regex import compile_rule, MAX_RULES, MAX_TEXT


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
    if path.stat().st_size > 1024 * 1024:
        raise ValueError("netmap 文件超过 1MiB。")
    payload = json.loads(path.read_text(encoding="utf-8-sig"))
    if len(payload.get("rules", [])) > MAX_RULES:
        raise ValueError("netmap 规则超过上限。")
    rules: list[NetRule] = []
    for item in payload.get("rules", []):
        pattern = item.get("pattern")
        if not pattern:
            continue
        rules.append(
            NetRule(
                pattern=compile_rule(pattern),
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
        if len(net.display_name) > MAX_TEXT:
            raise ValueError("网络名过长，拒绝正则匹配。")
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
                net.properties['Net Class Source'] = 'netmap'
            if rule.impedance:
                # An override is a design reference, never evidence of a drawing annotation.
                if "Impedance" not in net.properties:
                    net.properties["Impedance"] = rule.impedance
                    net.properties["Impedance Source"] = "netmap"
            if rule.differential:
                if 'Differential Pair' not in net.properties:
                    net.properties['Differential Pair'] = 'mapped'
                    net.properties['Differential Pair Source'] = 'netmap'
        if hit:
            applied += 1
    return applied
