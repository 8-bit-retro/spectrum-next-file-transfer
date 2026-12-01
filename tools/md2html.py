"""Convert the NXFT user guide Markdown to print-ready HTML.

Usage (needs `pip install markdown`):
    python tools/md2html.py docs/user-guide.md <tmp>/user-guide.html
    chrome --headless=new --no-pdf-header-footer --user-data-dir=<tmp>/chrome
           --print-to-pdf=<tmp>/user-guide.pdf file:///<tmp>/user-guide.html
then copy the PDF to docs/. (Headless Edge wrote nothing here; Chrome works.)
"""
import base64
import re
import sys
from pathlib import Path

import markdown

CSS = """
@page { size: A4; margin: 18mm 16mm 18mm 16mm; }
body { font-family: "Segoe UI", Arial, sans-serif; font-size: 10.5pt; line-height: 1.45; color: #1a1a1a; }
h1 { font-size: 24pt; margin: 0 0 6pt; color: #0b3d6e; border-bottom: 3px solid #0b3d6e; padding-bottom: 4pt; }
h2 { font-size: 16pt; color: #0b3d6e; border-bottom: 1px solid #b8c7d9; padding-bottom: 2pt;
     margin-top: 0; break-before: page; }
h3 { font-size: 12.5pt; color: #0b3d6e; margin-top: 16pt; }
h2, h3 { break-after: avoid; }
p:has(+ table), p:has(+ ul), p:has(+ ol), p:has(+ pre) { break-after: avoid; }
table { border-collapse: collapse; width: 100%; margin: 6pt 0 10pt; break-inside: avoid; font-size: 10pt; }
th, td { border: 1px solid #c4ccd6; padding: 4pt 6pt; vertical-align: top; text-align: left; }
th { background: #e8eef5; }
tr:nth-child(even) td { background: #f7f9fb; }
pre { background: #f4f6f8; border: 1px solid #d5dbe2; padding: 6pt 8pt; font-size: 8.5pt;
      line-height: 1.3; break-inside: avoid; white-space: pre; overflow: hidden; }
code { font-family: Consolas, "Courier New", monospace; font-size: 0.95em; }
blockquote { margin: 8pt 0; padding: 6pt 10pt; background: #fff7e0; border-left: 4px solid #e0a800;
             break-inside: avoid; }
blockquote p { margin: 0; }
blockquote p + p { margin-top: 6pt; }
a { color: #0b5cad; text-decoration: none; }
li { margin: 2pt 0; }
hr { display: none; }
.docinfo { position: absolute; left: 0; right: 0; bottom: 0; font-size: 9pt; color: #444;
           border-top: 1px solid #b8c7d9; padding-top: 6pt; }
.docinfo table { margin: 0 0 4pt; font-size: 9pt; }
.docinfo td { border: none; padding: 1pt 8pt 1pt 0; background: none !important; }
.docinfo td:first-child { font-weight: 600; white-space: nowrap; width: 1%; }
.docinfo p { margin: 0; font-style: italic; }
p:has(> img) { margin: 6pt 0; break-inside: avoid; }
p:has(+ p > img) { break-after: avoid; }
p:has(> img) + table { break-inside: auto; }
p:has(> img) + table tr { break-inside: avoid; }
img { display: block; max-width: 100%; margin: 0 auto; border: 1px solid #c4ccd6; }
"""

FENCE = re.compile(r"^\s*```")


def widen_indents(text: str) -> str:
    """Python-Markdown needs 4-space nesting; the guide uses 3-space list indents."""
    out, in_fence = [], False
    for line in text.splitlines():
        if FENCE.match(line):
            in_fence = not in_fence
        elif not in_fence:
            n = len(line) - len(line.lstrip(" "))
            if n and n % 3 == 0:
                line = " " * (n // 3 * 4) + line.lstrip(" ")
        out.append(line)
    return "\n".join(out)


IMG = re.compile(r'<img alt="([^"]*)" src="([^":]+\.png)"')


def embed_images(body: str, base: Path) -> str:
    """Inline relative PNGs as data URIs, so the HTML can be printed from any folder."""
    def repl(m: re.Match) -> str:
        data = base64.b64encode((base / m.group(2)).read_bytes()).decode("ascii")
        return f'<img alt="{m.group(1)}" src="data:image/png;base64,{data}"'
    return IMG.sub(repl, body)


def main(src: str, dst: str) -> None:
    text = open(src, encoding="utf-8").read()
    text = widen_indents(text)
    text = text.replace("- [ ] ", "- &#9744; ")
    body = markdown.markdown(text, extensions=["tables", "fenced_code", "toc", "sane_lists"])
    body = embed_images(body, Path(src).resolve().parent)
    html = (
        "<!doctype html><html lang='en-GB'><head><meta charset='utf-8'>"
        f"<title>NXFT User Guide</title><style>{CSS}</style></head><body>{body}</body></html>"
    )
    open(dst, "w", encoding="utf-8").write(html)


if __name__ == "__main__":
    main(sys.argv[1], sys.argv[2])
