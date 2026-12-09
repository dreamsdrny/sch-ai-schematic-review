"""Bounded subset for user rules: no backreferences/lookaround/nested repetition."""
from __future__ import annotations

import re
from functools import lru_cache
from re import _parser, _constants

MAX_RULES = 100
MAX_PATTERN = 256
MAX_TEXT = 32768


@lru_cache(maxsize=256)
def compile_rule(pattern: str) -> re.Pattern:
    if not isinstance(pattern, str) or not pattern or len(pattern) > MAX_PATTERN:
        raise ValueError(f"规则正则必须为 1–{MAX_PATTERN} 字符。")
    parsed = _parser.parse(pattern, re.I)
    unbounded = 0
    variable_repeats = 0

    def visit(nodes, repeated=False):
        nonlocal unbounded, variable_repeats
        for op, value in nodes:
            if op in {_constants.GROUPREF, _constants.GROUPREF_EXISTS, _constants.ASSERT, _constants.ASSERT_NOT}:
                raise ValueError("用户规则不支持反向引用或前后查找。")
            if op in {_constants.MAX_REPEAT, _constants.MIN_REPEAT, _constants.POSSESSIVE_REPEAT}:
                low, high, child = value
                if repeated or (high != _constants.MAXREPEAT and high > 1000):
                    raise ValueError("用户规则不支持嵌套重复或超大重复次数。")
                if high == _constants.MAXREPEAT:
                    unbounded += 1
                if low != high:
                    variable_repeats += 1
                visit(child, True)
            elif op == _constants.SUBPATTERN:
                visit(value[-1], repeated)
            elif op == _constants.BRANCH:
                if repeated:
                    raise ValueError("用户规则不支持重复的分支组。")
                for branch in value[1]:
                    visit(branch, repeated)
            elif op == _constants.ATOMIC_GROUP:
                visit(value, repeated)
            elif op not in {_constants.LITERAL, _constants.NOT_LITERAL, _constants.ANY,
                            _constants.IN, _constants.AT, _constants.CATEGORY}:
                raise ValueError(f"用户规则不支持此正则节点: {op}")
    visit(parsed)
    if unbounded > 1:
        raise ValueError("用户规则最多一个无界重复；请拆分规则或使用明确边界。")
    if unbounded and (not parsed or parsed[0][0] != _constants.AT or parsed[0][1] not in
                      {_constants.AT_BEGINNING, _constants.AT_BEGINNING_STRING}):
        raise ValueError("无界重复规则必须从 ^ 开始，避免全字符串逐位置回溯。")
    if variable_repeats > 1:
        raise ValueError("用户规则最多一个可变重复；请拆分规则，避免组合回溯。")
    return re.compile(pattern, re.I)


def rule_search(pattern: str, text: str):
    if len(text) > MAX_TEXT:
        raise ValueError("规则匹配文本超出 32768 字符上限。")
    return compile_rule(pattern).search(text)
