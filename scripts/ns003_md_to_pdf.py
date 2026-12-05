#!/usr/bin/env python3
"""Build a searchable UTF-8 Turkish PDF from NS-003 Markdown source.

This is documentation tooling only; it does not run or compile Nopen Script.
"""
from pathlib import Path
import argparse
import html
import re

import markdown
from weasyprint import HTML


STYLE = """
@page {
  size: A4;
  margin: 18mm 17mm 19mm 17mm;
  @bottom-center {
    content: counter(page);
    font: 8pt "DejaVu Sans", sans-serif;
    color: #667085;
  }
}
html, body { font-family: "DejaVu Sans", sans-serif; color: #18263a; }
body { font-size: 9.2pt; line-height: 1.5; }
h1 { color: #183a66; font-size: 22pt; line-height: 1.18; margin: 0 0 12pt; }
h2 { color: #20517f; font-size: 14pt; margin: 18pt 0 5pt; break-after: avoid; }
h3 { color: #20517f; font-size: 11pt; margin: 11pt 0 4pt; break-after: avoid; }
p { margin: 0 0 7pt; }
ul, ol { margin: 0 0 8pt 10pt; }
li { margin: 2pt 0; }
blockquote { border-left: 3pt solid #b6c9dd; padding: 7pt 9pt; margin: 9pt 0 12pt; background: #f0f5fa; }
blockquote p:last-child { margin-bottom: 0; }
code, pre { font-family: "DejaVu Sans Mono", monospace; }
code { font-size: 8.1pt; overflow-wrap: anywhere; }
pre { font-size: 7.3pt; line-height: 1.35; padding: 9pt; background: #f1f4f7; border: 0.5pt solid #d9e1ea;
      border-radius: 4pt; white-space: pre-wrap; overflow-wrap: anywhere; }
table { width: 100%; border-collapse: collapse; margin: 8pt 0 12pt; font-size: 8.1pt; }
th { background: #dfeaf5; text-align: left; color: #244364; }
td, th { padding: 5pt; border: 0.4pt solid #cbd6e0; vertical-align: top; overflow-wrap: anywhere; }
thead { display: table-header-group; }
tr { break-inside: avoid; }
a { color: #1a5794; text-decoration: none; }
hr { border: 0; border-top: 0.6pt solid #b6c9dd; }
"""

def main() -> None:
    ap = argparse.ArgumentParser()
    ap.add_argument("source", type=Path)
    ap.add_argument("output", type=Path)
    args = ap.parse_args()

    source = args.source.read_text(encoding="utf-8")
    # Strip the hand-maintained YAML front matter; not part of the PDF body.
    source = re.sub(r"\A---\n.*?\n---\n", "", source, count=1, flags=re.S)
    content = markdown.markdown(source, extensions=["extra", "toc", "fenced_code", "tables"])
    cover = (
        "<section><h1>NOPEN SCRIPT<br>SÖZ DİZİM TEORİSİ</h1>"
        '<p style="font-size:12pt;color:#4c6481">Nesne / Fiil / Türkçe Erişim / C Native Köprüsü</p>'
        '<p style="color:#62758b">7 Kasım 2026 · v0.1 TASLAK · NS-003</p>'
        '<p style="color:#a24f29"><b>Proje sahibinin nihai onayı bekleniyor</b></p></section><hr>'
    )
    document = (
        '<!doctype html><html lang="tr"><head><meta charset="utf-8">'
        f"<style>{STYLE}</style></head><body>{cover}{content}</body></html>"
    )
    args.output.parent.mkdir(parents=True, exist_ok=True)
    HTML(string=document, base_url=str(args.source.parent)).write_pdf(str(args.output))
    print(f"PDF GENERATED: {args.output} ({args.output.stat().st_size} bytes)")

if __name__ == "__main__":
    main()
