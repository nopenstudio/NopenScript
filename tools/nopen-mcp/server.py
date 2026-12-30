#!/usr/bin/env python3
"""Lightweight local stdio MCP (Model Context Protocol) server for NopenScript v2 (--katı).

Exposes 4 tools over JSON-RPC 2.0 stdio (supports both Content-Length and newline framing):
  - nopen_compile_strict : Compile/validate NopenScript v2 source with `--katı`
  - nopen_style_check    : Run v2 naming & operator constitution check (`ns-style-check.py`)
  - nopen_catalog        : Query 20 NopenOS providers (273 short verbs), arayüz.nbl & topluyo-bot.nbl
  - nopen_examples       : Fetch `--katı`-verified golden examples by category
"""
from __future__ import annotations

import importlib.util
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile

MCP_DIR = Path(__file__).resolve().parent
REPO_ROOT = MCP_DIR.parents[1]
STYLE_SCRIPT = REPO_ROOT / "scripts/ns-style-check.py"
CATALOG_PATH = MCP_DIR / "catalog.json"
EXAMPLES_PATH = MCP_DIR / "examples.json"
MAX_MESSAGE_BYTES = 1024 * 1024

SERVER_INFO = {
    "name": "nopen-mcp",
    "version": "2.0.0",
}
PROTOCOL_VERSION = "2024-11-05"

TOOLS = [
    {
        "name": "nopen_compile_strict",
        "description": "Validate or compile NopenScript v2 source code using the real Nopen.Compiler with --katı (zero warnings/errors).",
        "inputSchema": {
            "type": "object",
            "properties": {
                "code": {"type": "string", "description": "NopenScript v2 source code to compile in --katı mode."},
                "mode": {
                    "type": "string",
                    "enum": ["core", "arayuz", "topluyo", "os"],
                    "description": "Optional preset adding arayüz.nbl, topluyo-bot.nbl, or NopenOS API 4 manifests.",
                    "default": "core",
                },
                "nativeVerbs": {
                    "type": "array",
                    "items": {"type": "string"},
                    "description": "Optional NopenOS SDK verb aliases (e.g. ['Sistem.sürüm', 'Saat.milisaniye']).",
                },
                "hostRefs": {
                    "type": "array",
                    "items": {"type": "array", "items": {"type": "string"}},
                    "description": "Optional host refs [[alias, module, type, kind, policy], ...].",
                },
            },
            "required": ["code"],
        },
    },
    {
        "name": "nopen_style_check",
        "description": "Check NopenScript v2 source code against the language naming and operator constitution (ns-style-check).",
        "inputSchema": {
            "type": "object",
            "properties": {
                "code": {"type": "string", "description": "NopenScript v2 source code to inspect."},
            },
            "required": ["code"],
        },
    },
    {
        "name": "nopen_catalog",
        "description": "Query the live NopenScript v2 catalog: 20 NopenOS providers (273 short Turkish verbs), arayüz.nbl templates, and topluyo-bot.nbl v2.0.0 templates/verbs.",
        "inputSchema": {
            "type": "object",
            "properties": {
                "query": {"type": "string", "description": "Optional case-insensitive substring filter across providers, verbs, and templates."},
                "provider": {"type": "string", "description": "Optional exact provider or library name (e.g. 'os.ag', 'os.metin', 'arayüz', 'topluyo')."},
                "kind": {
                    "type": "string",
                    "enum": ["all", "os", "libraries", "summary"],
                    "default": "summary",
                    "description": "Scope of catalog data to return.",
                },
            },
        },
    },
    {
        "name": "nopen_examples",
        "description": "Retrieve --katı-verified golden NopenScript v2 examples across categories: temel, arayuz, bot, ag, dosya, sistem.",
        "inputSchema": {
            "type": "object",
            "properties": {
                "category": {
                    "type": "string",
                    "enum": ["all", "temel", "arayuz", "bot", "ag", "dosya", "sistem"],
                    "default": "all",
                    "description": "Example category to retrieve.",
                },
            },
        },
    },
]


def load_style_checker():
    spec = importlib.util.spec_from_file_location("ns_style_check", STYLE_SCRIPT)
    mod = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(mod)
    return mod


STYLE_MOD = load_style_checker()
CATALOG = json.loads(CATALOG_PATH.read_text(encoding="utf-8"))
EXAMPLES = json.loads(EXAMPLES_PATH.read_text(encoding="utf-8"))


def find_compiler() -> Path:
    candidates = [
        Path(os.environ["NOPEN_COMPILER"]) if "NOPEN_COMPILER" in os.environ else None,
        REPO_ROOT / "Compiler/bin/Release/net10.0/Nopen.Compiler.dll",
        REPO_ROOT / "Compiler/bin/Debug/net10.0/Nopen.Compiler.dll",
    ]
    for c in candidates:
        if c and c.exists():
            return c
    raise FileNotFoundError("Nopen.Compiler.dll not found; build Compiler/Nopen.Compiler.csproj first.")


def find_sibling(rel: str, env_var: str | None = None) -> Path | None:
    if env_var and env_var in os.environ:
        p = Path(os.environ[env_var])
        if p.exists():
            return p
    p = REPO_ROOT.parent / rel
    return p if p.exists() else None


def os_aliases() -> dict[str, tuple[str, str]]:
    return {
        entry["alias"]: (prov, entry["symbol"])
        for prov, entries in CATALOG["osProviders"].items()
        for entry in entries
    }


def tool_compile_strict(args: dict) -> dict:
    code = args.get("code", "")
    mode = args.get("mode", "core")
    native_verbs = list(args.get("nativeVerbs") or [])
    host_refs = list(args.get("hostRefs") or [])

    compiler = find_compiler()
    dotnet = os.environ.get("DOTNET", "dotnet")
    sdk_dir = find_sibling("nopenos/build/api4-sdk", "NOPENOS_SDK_DIR")
    arayuz_nbl = find_sibling("NopenEngine/build/arayüz.nbl", "NOPEN_ARAYUZ_NBL")
    arayuz_npm2 = find_sibling("NopenEngine/build/nopen.ui.tree.npm2", "NOPEN_ARAYUZ_MANIFEST")
    topluyo_nbl = find_sibling("topluyo-ns/build/topluyo-bot.nbl", "NOPEN_TOPLUYO_NBL")

    aliases = os_aliases()
    extra_args: list[str] = []
    seen_manifests: set[str] = set()

    def add_manifest(path: Path | None):
        if path and path.exists():
            key = str(path.resolve())
            if key not in seen_manifests:
                extra_args.extend(["--native-manifest", key])
                seen_manifests.add(key)

    def add_os_verbs(verbs: list[str]):
        for alias in verbs:
            if alias not in aliases:
                raise ValueError(f"Unknown NopenOS verb alias: {alias}")
            prov, sym = aliases[alias]
            if sdk_dir:
                add_manifest(sdk_dir / f"{prov}.npm2")
            extra_args.extend(["--native-import", alias, prov, sym])

    if mode == "arayuz":
        if not arayuz_nbl or not arayuz_npm2:
            return {"ok": False, "exitCode": 2, "errors": [{"code": "E_ENV", "message": "arayüz.nbl or nopen.ui.tree.npm2 not available locally."}]}
        extra_args.extend(["--reference", str(arayuz_nbl)])
        add_manifest(arayuz_npm2)
        for alias, sym in [
            ("Köprü.düğüm", "düğüm"), ("Köprü.olay", "olay"), ("Köprü.girdi", "girdi"),
            ("Köprü.ekle", "ekle"), ("Köprü.temizle", "temizle"), ("Köprü.yenile", "yenile"),
            ("Köprü.adlı girdi", "adlı girdi"), ("Köprü.adlı ekle", "adlı ekle"), ("Köprü.adlı temizle", "adlı temizle"),
        ]:
            extra_args.extend(["--native-import", alias, "nopen.ui.tree", sym])
    elif mode == "topluyo":
        if not topluyo_nbl or not sdk_dir:
            return {"ok": False, "exitCode": 2, "errors": [{"code": "E_ENV", "message": "topluyo-bot.nbl or api4-sdk not available locally."}]}
        extra_args.extend(["--reference", str(topluyo_nbl)])
        for prov in ("os.ag", "os.bayt", "os.json", "os.koleksiyon", "os.metin", "os.zaman"):
            add_manifest(sdk_dir / f"{prov}.npm2")
        if "Sistem'deki argüman" in code and "Sistem.argüman" not in native_verbs:
            native_verbs.append("Sistem.argüman")
        if "Sistem'deki argüman adedi" in code and "Sistem.argüman adedi" not in native_verbs:
            native_verbs.append("Sistem.argüman adedi")

    if native_verbs:
        if not sdk_dir:
            return {"ok": False, "exitCode": 2, "errors": [{"code": "E_ENV", "message": "NopenOS api4-sdk directory not found."}]}
        add_os_verbs(native_verbs)

    for hr in host_refs:
        if len(hr) == 5:
            extra_args.extend(["--host-ref", *hr])

    with tempfile.TemporaryDirectory(prefix="nopen-mcp-") as tmp:
        src = Path(tmp) / "girdi.ns"
        out = Path(tmp) / "cikti.app"
        src.write_text(code, encoding="utf-8")
        cmd = [dotnet, str(compiler), "compile", str(src), "--katı", "-o", str(out), *extra_args]
        proc = subprocess.run(cmd, capture_output=True, text=True, timeout=30)
        if proc.returncode == 0:
            return {
                "ok": True,
                "exitCode": 0,
                "mode": mode,
                "artifactBytes": out.stat().st_size if out.exists() else 0,
                "diagnostics": [],
            }
        # Collect structured JSON diagnostics for failures
        diag_proc = subprocess.run(
            [dotnet, str(compiler), "diagnostics", str(src), "--katı", *extra_args],
            capture_output=True, text=True, timeout=30,
        )
        try:
            diagnostics = json.loads(diag_proc.stdout)
        except json.JSONDecodeError:
            diagnostics = [{"severity": "error", "message": (proc.stderr or proc.stdout).strip()}]
        return {
            "ok": False,
            "exitCode": proc.returncode,
            "mode": mode,
            "diagnostics": diagnostics,
            "stderr": proc.stderr.strip(),
        }


def tool_style_check(args: dict) -> dict:
    code = args.get("code", "")
    violations = []
    for at, vcode, message in STYLE_MOD.names(code):
        line = code.count("\n", 0, at) + 1
        col = at - code.rfind("\n", 0, at)
        violations.append({"line": line, "column": col, "code": vcode, "message": message})
    return {
        "ok": len(violations) == 0,
        "count": len(violations),
        "violations": violations,
    }


def tool_catalog(args: dict) -> dict:
    query = (args.get("query") or "").strip().lower()
    provider = (args.get("provider") or "").strip()
    kind = args.get("kind") or "summary"

    if provider:
        if provider in CATALOG["osProviders"]:
            entries = CATALOG["osProviders"][provider]
            if query:
                entries = [e for e in entries if query in e["alias"].lower() or query in e["symbol"].lower()]
            return {"provider": provider, "count": len(entries), "verbs": entries}
        if provider in CATALOG["libraries"]:
            return {"library": provider, "data": CATALOG["libraries"][provider]}
        return {"error": f"Provider or library '{provider}' not found.", "available": list(CATALOG["osProviders"].keys()) + list(CATALOG["libraries"].keys())}

    if query:
        os_matches = []
        for prov, entries in CATALOG["osProviders"].items():
            for e in entries:
                if query in prov.lower() or query in e["alias"].lower() or query in e["symbol"].lower():
                    os_matches.append({"provider": prov, **e})
        lib_matches = []
        for lib_name, lib in CATALOG["libraries"].items():
            if query in lib_name.lower():
                lib_matches.append({"library": lib_name, "module": lib["module"]})
            if lib_name == "topluyo":
                for t in lib["templates"]:
                    if query in t["name"].lower() or any(query in v["name"].lower() for v in t["verbs"]):
                        lib_matches.append({"library": lib_name, "template": t["name"], "verbs": [v["name"] for v in t["verbs"]]})
                for ex in lib["exports"]:
                    if query in ex["name"].lower():
                        lib_matches.append({"library": lib_name, "export": ex["name"], "returns": ex["returns"]})
            elif lib_name == "arayüz":
                for group, tlist in lib["templates"].items():
                    for tname in tlist:
                        if query in tname.lower():
                            lib_matches.append({"library": lib_name, "group": group, "template": tname})
        return {"query": query, "osMatches": os_matches, "libraryMatches": lib_matches}

    if kind == "os":
        return {"stats": CATALOG["stats"], "osProviders": CATALOG["osProviders"]}
    if kind == "libraries":
        return {"stats": CATALOG["stats"], "libraries": CATALOG["libraries"]}
    if kind == "all":
        return CATALOG

    return {
        "schemaVersion": CATALOG["schemaVersion"],
        "language": CATALOG["language"],
        "stats": CATALOG["stats"],
        "osProviders": {k: len(v) for k, v in CATALOG["osProviders"].items()},
        "libraries": {
            "arayüz": {"templates": sum(len(v) for v in CATALOG["libraries"]["arayüz"]["templates"].values()), "exports": len(CATALOG["libraries"]["arayüz"]["exports"])},
            "topluyo": {"version": CATALOG["libraries"]["topluyo"]["version"], "templates": [t["name"] for t in CATALOG["libraries"]["topluyo"]["templates"]], "exports": len(CATALOG["libraries"]["topluyo"]["exports"])},
        },
    }


def tool_examples(args: dict) -> dict:
    category = (args.get("category") or "all").strip().lower()
    cats = EXAMPLES["categories"]
    if category == "all":
        return {"categories": list(cats.keys()), "total": sum(len(v) for v in cats.values()), "examples": cats}
    if category not in cats:
        return {"error": f"Unknown category '{category}'", "available": list(cats.keys())}
    return {"category": category, "count": len(cats[category]), "examples": cats[category]}


def handle_request(req: dict) -> dict | None:
    if not isinstance(req, dict) or req.get("jsonrpc") != "2.0" or not isinstance(req.get("method"), str):
        return {"jsonrpc": "2.0", "id": None, "error": {"code": -32600, "message": "Invalid Request"}}
    if "id" not in req:
        return None
    req_id = req.get("id")
    method = req["method"]
    params = req.get("params", {})
    if not isinstance(params, dict):
        return {"jsonrpc": "2.0", "id": req_id, "error": {"code": -32602, "message": "Invalid params"}}

    if method == "initialize":
        return {
            "jsonrpc": "2.0",
            "id": req_id,
            "result": {
                "protocolVersion": PROTOCOL_VERSION,
                "capabilities": {"tools": {}},
                "serverInfo": SERVER_INFO,
            },
        }
    if method == "ping":
        return {"jsonrpc": "2.0", "id": req_id, "result": {}}
    if method == "tools/list":
        return {"jsonrpc": "2.0", "id": req_id, "result": {"tools": TOOLS}}
    if method == "tools/call":
        name = params.get("name")
        arguments = params.get("arguments") or {}
        try:
            if name == "nopen_compile_strict":
                payload = tool_compile_strict(arguments)
            elif name == "nopen_style_check":
                payload = tool_style_check(arguments)
            elif name == "nopen_catalog":
                payload = tool_catalog(arguments)
            elif name == "nopen_examples":
                payload = tool_examples(arguments)
            else:
                return {"jsonrpc": "2.0", "id": req_id, "error": {"code": -32601, "message": f"Unknown tool: {name}"}}
            return {
                "jsonrpc": "2.0",
                "id": req_id,
                "result": {
                    "content": [{"type": "text", "text": json.dumps(payload, ensure_ascii=False)}],
                    "isError": False,
                },
            }
        except Exception as exc:
            return {
                "jsonrpc": "2.0",
                "id": req_id,
                "result": {
                    "content": [{"type": "text", "text": json.dumps({"ok": False, "error": str(exc)}, ensure_ascii=False)}],
                    "isError": True,
                },
            }
    return {"jsonrpc": "2.0", "id": req_id, "error": {"code": -32601, "message": f"Method not found: {method}"}}


def read_message(stream) -> tuple[object, bool]:
    """Read one JSON-RPC message; returns (message, use_content_length_framing)."""
    while True:
        line = stream.readline(MAX_MESSAGE_BYTES + 1)
        if not line:
            raise EOFError
        if len(line) > MAX_MESSAGE_BYTES:
            raise OverflowError("MCP message exceeds 1 MiB")
        stripped = line.strip()
        if not stripped:
            continue
        if stripped.lower().startswith(b"content-length:"):
            length = int(stripped.split(b":", 1)[1].strip())
            if not 0 < length <= MAX_MESSAGE_BYTES:
                raise OverflowError("Invalid MCP Content-Length")
            while True:
                hdr = stream.readline(MAX_MESSAGE_BYTES + 1)
                if len(hdr) > MAX_MESSAGE_BYTES:
                    raise OverflowError("MCP header exceeds 1 MiB")
                if not hdr or hdr in (b"\r\n", b"\n"):
                    break
            body = stream.read(length)
            return json.loads(body.decode("utf-8")), True
        return json.loads(stripped.decode("utf-8")), False


def write_message(stream, msg: dict, framed: bool) -> None:
    raw = json.dumps(msg, ensure_ascii=False).encode("utf-8")
    if framed:
        stream.write(f"Content-Length: {len(raw)}\r\n\r\n".encode("ascii") + raw)
    else:
        stream.write(raw + b"\n")
    stream.flush()


def main() -> int:
    stdin = sys.stdin.buffer
    stdout = sys.stdout.buffer
    while True:
        try:
            req, framed = read_message(stdin)
        except EOFError:
            break
        except OverflowError as exc:
            write_message(stdout, {"jsonrpc": "2.0", "id": None, "error": {"code": -32700, "message": str(exc)}}, False)
            return 1
        except Exception as exc:
            write_message(stdout, {"jsonrpc": "2.0", "id": None, "error": {"code": -32700, "message": str(exc)}}, False)
            continue
        resp = handle_request(req)
        if resp is not None:
            write_message(stdout, resp, framed)
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
