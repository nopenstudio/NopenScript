#!/usr/bin/env python3
import argparse
import json
from pathlib import Path
import sys
import unicodedata

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "v03"))
from probe import audit, Deferred, Rejected, position

parser = argparse.ArgumentParser()
parser.add_argument("--evidence", type=Path)
args = parser.parse_args()
if unicodedata.unidata_version != "15.0.0":
    raise SystemExit("The pinned v0.4 evidence uses Python 3.12 / UCD 15.0.0")
data = json.loads(Path(__file__).with_name("cases.json").read_text())
results = []
for case in data["cases"]:
    raw = bytes.fromhex(case["hex"]) if "hex" in case else case["source"].encode()
    status = "FAIL"
    try:
        actual = audit(raw, data["environments"][case["environment"]])
        actual["last"] = actual["ast"][1][-1] if actual["ast"][1] else None
        expected = case.get("expected")
        matches = "diagnostic" not in case and (
            actual["last"] == expected if case.get("project") == "last" else
            all((all(actual[k].get(p) == v for p, v in x.items()) if k == "links" else actual[k] == x)
                for k, x in (expected or {}).items())
        )
        if matches:
            status = "BLOCKED" if "pending" in case else "PASS"
    except Rejected as e:
        actual = {"diagnostic": e.code}
        if e.code == "E_UTF8":
            actual["offset"] = e.offset
        else:
            actual["position"] = position(raw.decode(), e.offset)
        if actual == {k: case[k] for k in ("diagnostic", "offset", "position") if k in case}:
            status = "PASS"
    except Deferred as e:
        actual = {"pending": str(e)}
        if actual["pending"] == case.get("pending"):
            status = "BLOCKED"
    record = {"id": case["id"], "status": status, "actual": actual}
    results.append(record)
    if status == "FAIL":
        print(json.dumps({"case": case["id"], "actual": actual, "expected": case.get("expected"),
                          "diagnostic": case.get("diagnostic"), "position": case.get("position")}, ensure_ascii=False))
counts = {s: sum(t["status"] == s for t in results) for s in ("PASS", "FAIL", "BLOCKED")}
print("v0.4 source/symbolic:", counts)
if args.evidence:
    args.evidence.write_text(json.dumps({"counts": counts, "results": results}, ensure_ascii=False, indent=2) + "\n")
raise SystemExit(bool(counts["FAIL"]))
