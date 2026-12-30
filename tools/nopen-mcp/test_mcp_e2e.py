#!/usr/bin/env python3
"""Automated JSON-RPC stdio E2E test suite for nopen-mcp.

Verifies initialize, tools/list, all 4 MCP tools (nopen_compile_strict, nopen_style_check,
nopen_catalog, nopen_examples), and compiles EVERY golden example across all 6 categories
with real Nopen.Compiler.dll --katı.
"""
from __future__ import annotations

import json
import os
from pathlib import Path
import subprocess
import sys

from server import find_compiler, find_sibling

MCP_DIR = Path(__file__).resolve().parent
SERVER = MCP_DIR / "server.py"


class McpClient:
    def __init__(self):
        self.proc = subprocess.Popen(
            [sys.executable, str(SERVER)],
            stdin=subprocess.PIPE,
            stdout=subprocess.PIPE,
            stderr=subprocess.PIPE,
        )
        self.next_id = 1

    def call(self, method: str, params: dict | None = None) -> dict:
        req_id = self.next_id
        self.next_id += 1
        msg = {"jsonrpc": "2.0", "id": req_id, "method": method}
        if params is not None:
            msg["params"] = params
        raw = json.dumps(msg, ensure_ascii=False).encode("utf-8") + b"\n"
        self.proc.stdin.write(raw)
        self.proc.stdin.flush()
        line = self.proc.stdout.readline()
        assert line, f"EOF waiting for response to {method}; stderr={self.proc.stderr.read().decode()}"
        resp = json.loads(line.decode("utf-8"))
        assert resp.get("id") == req_id, resp
        return resp

    def notify(self, method: str, params: dict | None = None) -> None:
        msg = {"jsonrpc": "2.0", "method": method}
        if params is not None:
            msg["params"] = params
        self.proc.stdin.write(json.dumps(msg, ensure_ascii=False).encode("utf-8") + b"\n")
        self.proc.stdin.flush()

    def tool(self, name: str, arguments: dict) -> dict:
        resp = self.call("tools/call", {"name": name, "arguments": arguments})
        assert "result" in resp, resp
        assert not resp["result"].get("isError"), resp
        return json.loads(resp["result"]["content"][0]["text"])

    def close(self):
        self.proc.stdin.close()
        self.proc.wait(timeout=5)
        stderr = self.proc.stderr.read().decode("utf-8", errors="replace")
        assert self.proc.returncode == 0, f"Server exit {self.proc.returncode}: {stderr}"


def main() -> int:
    client = McpClient()
    try:
        # 1. initialize + notifications/initialized
        init = client.call("initialize", {
            "protocolVersion": "2024-11-05",
            "capabilities": {},
            "clientInfo": {"name": "nopen-mcp-e2e", "version": "1.0.0"},
        })
        assert init["result"]["serverInfo"]["name"] == "nopen-mcp"
        assert init["result"]["serverInfo"]["version"] == "2.0.0"
        client.notify("notifications/initialized")
        print("PASS initialize:", json.dumps(init["result"]["serverInfo"]))

        client.proc.stdin.write(b"null\n")
        client.proc.stdin.flush()
        error = json.loads(client.proc.stdout.readline())
        assert error["error"]["code"] == -32600, error
        assert client.call("ping")["result"] == {}
        print("PASS invalid JSON-RPC requests leave the server connected")

        # 2. tools/list
        listed = client.call("tools/list")
        names = [t["name"] for t in listed["result"]["tools"]]
        assert names == ["nopen_compile_strict", "nopen_style_check", "nopen_catalog", "nopen_examples"], names
        print("PASS tools/list:", names)

        # 3. nopen_catalog
        summary = client.tool("nopen_catalog", {"kind": "summary"})
        assert summary["stats"]["osProviders"] == 20, summary
        assert summary["stats"]["osVerbs"] == 273, summary
        assert summary["libraries"]["topluyo"]["templates"] == ["Bot", "Komut", "Zamanlayıcı", "Duyuru"], summary
        arayuz = find_sibling("NopenEngine/build/arayüz.nbl", "NOPEN_ARAYUZ_NBL")
        assert arayuz is not None, "arayüz.nbl is required for the catalog check"
        actual_library = json.loads(subprocess.check_output([
            os.environ.get("DOTNET", "dotnet"), str(find_compiler()), "inspect-library", str(arayuz),
        ], timeout=30))
        groups = client.tool("nopen_catalog", {"provider": "arayüz"})["data"]["templates"]
        catalog_templates = [name for names in groups.values() for name in names]
        assert sorted(catalog_templates) == sorted(actual_library["templates"]), catalog_templates
        assert summary["stats"]["arayuzTemplates"] == len(catalog_templates), summary
        ag = client.tool("nopen_catalog", {"provider": "os.ag", "query": "bağlan"})
        assert ag["count"] >= 2, ag
        print(f"PASS nopen_catalog: osProviders={summary['stats']['osProviders']} osVerbs={summary['stats']['osVerbs']} topluyoTemplates={summary['libraries']['topluyo']['templates']}")

        # 4. nopen_style_check (pass + fail)
        good_style = client.tool("nopen_style_check", {"code": "Fiil oluştur topla: Tam İlk, Tam İkinci { (İlk + İkinci) tut. }\n"})
        assert good_style["ok"] and good_style["count"] == 0, good_style
        bad_style = client.tool("nopen_style_check", {"code": "Fiil oluştur Buton: {}\nPanel'i Temel Al.\n"})
        assert not bad_style["ok"] and bad_style["count"] >= 2, bad_style
        print(f"PASS nopen_style_check: valid=0 violations, invalid={bad_style['count']} violations")

        # 5. nopen_compile_strict (pass + reject parenthesized call / legacy syntax)
        ok_compile = client.tool("nopen_compile_strict", {
            "code": "Fiil oluştur topla: Tam A, Tam B { (A + B) tut. }\n30, 12 >> topla tut.\n",
        })
        assert ok_compile["ok"] and ok_compile["artifactBytes"] > 0, ok_compile
        bad_compile = client.tool("nopen_compile_strict", {
            "code": "Fiil oluştur topla: Tam A, Tam B { (A + B) tut. }\ntopla(30, 12).\n",
        })
        assert not bad_compile["ok"] and any(d.get("code") == "E_CALL_SYNTAX" for d in bad_compile["diagnostics"]), bad_compile
        print(f"PASS nopen_compile_strict: valid={ok_compile['artifactBytes']}B, parenCallRejected=E_CALL_SYNTAX")

        # 6. nopen_examples + compile EVERY golden example across all 6 categories with --katı!
        all_ex = client.tool("nopen_examples", {"category": "all"})
        expected_cats = ["temel", "arayuz", "bot", "ag", "dosya", "sistem"]
        assert all_ex["categories"] == expected_cats, all_ex["categories"]

        total = 0
        for cat in expected_cats:
            cat_res = client.tool("nopen_examples", {"category": cat})
            assert cat_res["count"] >= 1, cat
            for ex in cat_res["examples"]:
                st = client.tool("nopen_style_check", {"code": ex["code"]})
                assert st["ok"], f"Style fail in {ex['id']}: {st}"
                comp = client.tool("nopen_compile_strict", {
                    "code": ex["code"],
                    "mode": ex.get("mode", "core"),
                    "nativeVerbs": ex.get("nativeVerbs", []),
                    "hostRefs": ex.get("hostRefs", []),
                })
                assert comp["ok"], f"Strict compile fail in {ex['id']}: {comp}"
                total += 1
        print(f"PASS nopen_examples: {total}/{total} golden examples across {len(expected_cats)} categories compiled with --katı (0 violations)")
        print("NOPEN_MCP_E2E_PASS")
    finally:
        client.close()
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
