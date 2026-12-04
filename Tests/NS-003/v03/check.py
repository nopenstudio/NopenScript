#!/usr/bin/env python3
"""Compare raw source against independently authored semantic expectations."""
import argparse
import json
from pathlib import Path

from prototype import Deferred, Rejected, environment, evidence, parse_source, position, source_tokens

options = argparse.ArgumentParser()
options.add_argument("--evidence", type=Path)
args = options.parse_args()
data = json.loads(Path(__file__).with_name("cases.json").read_text())
results = []
for case in data["cases"]:
    source = case["source"]
    env = environment(data["environments"], case["environment"])
    record = {"id": case["id"]}
    try:
        result, syntax, binder = parse_source(source, env)
        last = result[-1]
        actual = result if case.get("whole") else last
        if case.get("value"):
            actual = binder.value(last)
        if case.get("observe") is True:
            actual = binder.observations[-1]
        record.update(evidence(source, result, syntax), inspected=actual)
        matches = case["accept"] and actual == case["expected"]
        if isinstance(case.get("observe"), list):
            record["observations"] = binder.observations
            matches = matches and binder.observations == case["observe"]
        if "tokens" in case:
            record["tokens"] = list(source_tokens(syntax))
            matches = matches and record["tokens"] == case["tokens"]
        if matches and case.get("pending"):
            record.update(status="BLOCKED", reason=case["pending"])
        else:
            record["status"] = "PASS" if matches else "FAIL"
    except Rejected as error:
        span = position(source, error.offset)
        matches = not case["accept"] and error.code == case["expected"] and span == case["position"]
        record.update(status="PASS" if matches else "FAIL", diagnostic=error.code, position=span)
    except Deferred as error:
        record.update(status="BLOCKED", reason=str(error))
    results.append(record)
    if record["status"] == "FAIL":
        print(f"FAIL {case['id']} expected {case['expected']} @ {case.get('position')} got {record}")
    elif record["status"] == "BLOCKED":
        print(f"BLOCKED {case['id']} — {record['reason']}")
counts = {status: sum(row["status"] == status for row in results) for status in ("PASS", "FAIL", "BLOCKED")}
print("raw-source conformance:", counts)
if args.evidence:
    args.evidence.write_text(json.dumps({"counts": counts, "results": results}, ensure_ascii=False, indent=2)+"\n")
raise SystemExit(1 if counts["FAIL"] else 0)
