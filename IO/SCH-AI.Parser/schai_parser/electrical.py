"""One conservative naming policy. Domain-voltage suffixes are not supply rails."""
import re

GROUND_RE = re.compile(r"^(?:[+-]?0V|GND|AGND|DGND|PGND|SGND|VSS|EARTH|CHASSIS|SHIELD)(?:\d+)?$", re.I)
POWER_RE = re.compile(r"^[+]?(?:(?:VCC|VDD|VDDA|VDDIO|VBAT|VIN|VEE|PWR|POWER)(?:\d+|[_-](?:\d+(?:V\d*|\.\d+V)|[A-Z0-9]+))?|\d+(?:V\d*|\.\d+V))$", re.I)

def is_ground_name(name):
    return bool(name and GROUND_RE.fullmatch(name.strip()))

def is_power_name(name):
    if name and re.search(r'(?:GOOD|SENSE|FAULT|ENABLE|STATUS|MONITOR)(?:$|[_-])',name,re.I): return False
    return bool(name and (is_ground_name(name) or POWER_RE.fullmatch(name.strip())))

def is_reference(name, prefix):
    return bool(name and re.fullmatch(re.escape(prefix) + r"\d+[A-Z]?", name, re.I))

DIFF_SUFFIXES = (("_DP", "_DN"), ("_P", "_N"), ("_TX+", "_TX-"), ("_RX+", "_RX-"), ("+", "-"))

def diff_pair_of(name):
    if is_power_name(name) or is_ground_name(name):
        return None
    for positive, negative in DIFF_SUFFIXES:
        for suffix, sign in ((positive, "+"), (negative, "-")):
            if name.upper().endswith(suffix):
                return name[:-len(suffix)], sign
    return None

def net_pages(net):
    return set(net.pages or [net.page])

def differential_pairs(nets):
    groups = {}
    for net in nets:
        pair = diff_pair_of(net.display_name)
        if pair:
            base, sign = pair
            groups.setdefault((tuple(sorted(net_pages(net))), base.casefold()), {}).setdefault(sign, []).append(net)
    return [(parts['+'][0], parts['-'][0]) for parts in groups.values()
            if len(parts.get('+', [])) == 1 and len(parts.get('-', [])) == 1]
