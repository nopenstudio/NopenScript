#!/usr/bin/env python3
"""Verify EVERY NopenScript code block in docs/portal/index.html and docs/portal/llms-full.txt
with real Nopen.Compiler.dll --katı and ns-style-check.py, then package Cloudflare Pages archive.
"""
from __future__ import annotations

import argparse
import hashlib
import html
import importlib.util
from pathlib import Path
import re
import zipfile

PORTAL_DIR = Path(__file__).resolve().parent
REPO_ROOT = PORTAL_DIR.parents[1]
MCP_SERVER = REPO_ROOT / "tools/nopen-mcp/server.py"

PORTAL_ASSETS = ["index.html", "llms.txt", "llms-full.txt", "favicon.svg", "CNAME"]
BANNED_PATTERNS = [
    (re.compile(r"\bTemel Al\b", re.IGNORECASE), "Legacy 'Temel Al' operator forbidden"),
    (re.compile(r"\byok et\b", re.IGNORECASE), "Legacy 'yok et' operator forbidden"),
    (re.compile(r"\bbuton\b", re.IGNORECASE), "'buton' forbidden; use 'Düğme'"),
]


def load_mcp():
    spec = importlib.util.spec_from_file_location("nopen_mcp_server", MCP_SERVER)
    mod = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(mod)
    return mod


def parse_meta(meta_str: str) -> dict:
    out = {"mode": "core", "nativeVerbs": [], "hostRefs": []}
    for token in re.findall(r'(\w+)=([^\s]+(?:\s+[^\s=]+)*?)(?=\s+\w+=|$)', meta_str.strip()):
        k, v = token
        if k == "mode":
            out["mode"] = v.strip()
        elif k == "verbs":
            out["nativeVerbs"] = [x.strip() for x in v.split(",") if x.strip()]
        elif k == "hostref":
            out["hostRefs"].append([x.strip() for x in v.split("|")])
    return out


def extract_llms_full_blocks(text: str) -> list[dict]:
    blocks = []
    pattern = re.compile(r"(?:<!--\s*nopen:([^\n>]+?)\s*-->\s*)?```nopenscript\n(.*?)```", re.DOTALL)
    for idx, m in enumerate(pattern.finditer(text), 1):
        meta = parse_meta(m.group(1) or "")
        blocks.append({"source": f"llms-full.txt#{idx}", "code": m.group(2), **meta})
    return blocks


def extract_html_blocks(text: str) -> list[dict]:
    blocks = []
    pattern = re.compile(r'<code\s+class="language-nopenscript"([^>]*)>(.*?)</code>', re.DOTALL)
    for idx, m in enumerate(pattern.finditer(text), 1):
        attrs = m.group(1)
        mode_m = re.search(r'data-mode="([^"]+)"', attrs)
        mode = mode_m.group(1) if mode_m else "core"
        code = html.unescape(m.group(2))
        blocks.append({"source": f"index.html#{idx}", "code": code, "mode": mode, "nativeVerbs": [], "hostRefs": []})
    return blocks


def build_zip(dest: Path) -> tuple[int, str]:
    dest.parent.mkdir(parents=True, exist_ok=True)
    with zipfile.ZipFile(dest, "w", compression=zipfile.ZIP_DEFLATED) as zf:
        for name in PORTAL_ASSETS:
            p = PORTAL_DIR / name
            assert p.exists(), f"Missing portal asset: {p}"
            info = zipfile.ZipInfo(name, date_time=(2026, 1, 1, 0, 0, 0))
            info.compress_type = zipfile.ZIP_DEFLATED
            zf.writestr(info, p.read_bytes())
    raw = dest.read_bytes()
    return len(raw), hashlib.sha256(raw).hexdigest()


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--output", type=Path, default=REPO_ROOT / "build/script-nopenstudio-net-v2.zip")
    args = parser.parse_args()
    mcp = load_mcp()
    for name in PORTAL_ASSETS:
        p = PORTAL_DIR / name
        assert p.exists() and p.stat().st_size > 0, f"Missing/empty asset {p}"
        content = p.read_text(encoding="utf-8")
        for rx, msg in BANNED_PATTERNS:
            assert not rx.search(content), f"Banned pattern in {name}: {msg}"

    index_text = (PORTAL_DIR / "index.html").read_text(encoding="utf-8")
    llms_full_text = (PORTAL_DIR / "llms-full.txt").read_text(encoding="utf-8")

    blocks = extract_html_blocks(index_text) + extract_llms_full_blocks(llms_full_text)
    assert len(blocks) >= 8, f"Expected >= 8 portal code blocks, found {len(blocks)}"

    passed = 0
    for b in blocks:
        st = mcp.tool_style_check({"code": b["code"]})
        assert st["ok"], f"Style fail in {b['source']}: {st}"
        res = mcp.tool_compile_strict({
            "code": b["code"],
            "mode": b["mode"],
            "nativeVerbs": b["nativeVerbs"],
            "hostRefs": b["hostRefs"],
        })
        assert res["ok"], f"Strict compile fail in {b['source']}: {res}"
        passed += 1
        print(f"PASS {b['source']} (mode={b['mode']}, {res['artifactBytes']}B)")

    print(f"PORTAL_STRICT_VERIFY PASS: {passed}/{len(blocks)} PASS (0 failed)")

    size, digest = build_zip(args.output)
    print(f"PACKAGED {args.output} size={size} sha256={digest}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
