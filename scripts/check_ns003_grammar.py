#!/usr/bin/env python3
"""Validate NS-003 token grammar and fixture inventory without running source programs."""
import json
import re
import sys
from pathlib import Path

from lark import Lark, UnexpectedInput

root = Path(__file__).resolve().parents[1]
spec = Path(sys.argv[1]) if len(sys.argv) > 1 else root / "Specifications/NS-003-SOZ-DIZIMI-v0.2.md"
grammar = spec.read_text(encoding="utf-8").split("~~~ebnf\n", 1)[1].split("\n~~~", 1)[0]
rules = re.findall(r"^(\w+):", grammar, re.MULTILINE)
data = json.loads((root / "Tests/NS-003/fixtures.json").read_text(encoding="utf-8"))
parser = Lark(grammar, parser="earley", lexer="basic", ambiguity="explicit", start=rules)
coverage = {rule: set() for rule in rules}
ids = set()
semantic = 0
for case in data["cases"]:
    label, rule = case["id"], case["rule"]
    assert label not in ids and rule in coverage and case["source"], case
    ids.add(label)
    if case["phase"] == "semantic":
        semantic += 1
        assert case["environment"] in data["environments"] and case["position"][0] >= 1, case
        assert case["accept"] or str(case["expected"]).startswith("E_"), case
        continue
    try:
        tree = parser.parse(" ".join(case["tokens"]), start=rule)
    except UnexpectedInput:
        assert not case["accept"] and case["expected"] == "E_PARSE", label
    else:
        assert case["accept"] and tree.data == case["expected"], label
        assert not list(tree.find_data("_ambig")), label
        nodes = {subtree.data for subtree in tree.iter_subtrees()}
        assert set(case.get("ast_contains", [])) <= nodes, label
        assert set(case.get("ast_excludes", [])).isdisjoint(nodes), label
    coverage[rule].add(case["accept"])
assert all(outcomes == {True, False} for outcomes in coverage.values()), coverage
print(f"PASS {len(rules)} EBNF productions, {len(ids) - semantic} resolved-token parse/negative fixtures")
print(f"PASS inventory only: {semantic} raw-source semantic fixtures (not compiled or executed)")
