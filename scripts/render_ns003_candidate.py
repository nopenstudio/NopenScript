#!/usr/bin/env python3
"""Render the NS-003 candidate and print its Markdown SHA-256 on the cover."""
import argparse
from hashlib import sha256
from pathlib import Path

import markdown
from weasyprint import HTML

from ns003_md_to_pdf import STYLE

parser = argparse.ArgumentParser()
parser.add_argument("source", type=Path)
parser.add_argument("pdf", type=Path)
args = parser.parse_args()
source = args.source.read_bytes()
front, body = source.decode("utf-8").removeprefix("---\n").split("\n---\n", 1)
version = next(line.split('"')[1] for line in front.splitlines() if line.startswith("version:"))
content = markdown.markdown(body, extensions=["extra", "toc"])
cover = (
    f"<p>NS-003 · v{version} · Normatif aday</p>"
    f"<p>Markdown SHA-256<br><code>{sha256(source).hexdigest()}</code></p><hr>"
)
document = (
    '<!doctype html><html lang="tr"><head><meta charset="utf-8">'
    f"<title>NS-003 v{version}</title><style>{STYLE}</style></head>"
    f"<body>{cover}{content}</body></html>"
)
HTML(string=document, base_url=str(args.source.parent)).write_pdf(str(args.pdf))
