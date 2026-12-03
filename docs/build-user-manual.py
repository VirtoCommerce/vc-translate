"""Builds docs/user-manual.html from docs/user-manual.md.

Run after editing the Markdown manual:  python docs/build-user-manual.py
Needs the Python package "markdown" (pip install markdown).
"""

import html
import pathlib
import re

import markdown

DOCS = pathlib.Path(__file__).resolve().parent
SOURCE = DOCS / "user-manual.md"
TARGET = DOCS / "user-manual.html"

CSS = """
:root {
  --bg: #ffffff; --fg: #1f2328; --muted: #59636e; --border: #d1d9e0;
  --code-bg: #f3f5f7; --accent: #0b63c4; --th-bg: #f6f8fa; --side-bg: #f8fafc;
}
@media (prefers-color-scheme: dark) {
  :root:not([data-theme="light"]) {
    --bg: #0f1115; --fg: #e6e8eb; --muted: #9aa4af; --border: #2f353d;
    --code-bg: #1a1e24; --accent: #6cb6ff; --th-bg: #171b21; --side-bg: #13161b;
  }
}
* { box-sizing: border-box; }
body {
  margin: 0; background: var(--bg); color: var(--fg);
  font: 16px/1.6 "Segoe UI", system-ui, -apple-system, Helvetica, Arial, sans-serif;
}
.layout { display: flex; max-width: 1200px; margin: 0 auto; }
nav.toc {
  position: sticky; top: 0; align-self: flex-start; width: 270px; flex: none;
  max-height: 100vh; overflow-y: auto; padding: 24px 16px; font-size: 14px;
  background: var(--side-bg); border-right: 1px solid var(--border);
}
nav.toc .title { font-weight: 600; margin-bottom: 8px; }
nav.toc ul { list-style: none; margin: 0; padding-left: 12px; }
nav.toc > div > ul { padding-left: 0; }
nav.toc li { margin: 3px 0; }
main { flex: 1; min-width: 0; padding: 24px 40px 64px; }
h1 { font-size: 2em; margin-top: 0; }
h2 { font-size: 1.5em; margin-top: 2em; padding-bottom: .3em; border-bottom: 1px solid var(--border); }
h3 { font-size: 1.2em; margin-top: 1.6em; }
a { color: var(--accent); text-decoration: none; }
a:hover { text-decoration: underline; }
hr { border: 0; border-top: 1px solid var(--border); margin: 2em 0; }
code {
  font: 0.88em "Cascadia Code", Consolas, "SFMono-Regular", Menlo, monospace;
  background: var(--code-bg); padding: .15em .35em; border-radius: 4px;
}
pre { background: var(--code-bg); padding: 12px 16px; border-radius: 6px; overflow-x: auto; }
pre code { background: none; padding: 0; font-size: 0.85em; }
table { border-collapse: collapse; margin: 1em 0; display: block; overflow-x: auto; }
th, td { border: 1px solid var(--border); padding: 6px 12px; text-align: left; vertical-align: top; }
th { background: var(--th-bg); }
.source { color: var(--muted); font-size: 13px; margin-top: 3em; }
@media (max-width: 860px) {
  .layout { display: block; }
  nav.toc { position: static; width: auto; max-height: none; border-right: 0; border-bottom: 1px solid var(--border); }
  main { padding: 16px; }
}
@media print {
  nav.toc { display: none; }
  main { padding: 0; }
  pre, table { break-inside: avoid; }
}
"""


def main() -> None:
    text = SOURCE.read_text(encoding="utf-8")
    md = markdown.Markdown(extensions=["tables", "fenced_code", "toc"], extension_configs={"toc": {"toc_depth": "2-3"}})
    body = md.convert(text)
    # The HTML copy sits next to the Markdown one; README links keep pointing at README.md.
    title = re.search(r"^# (.+)$", text, re.MULTILINE).group(1)
    page = f"""<!doctype html>
<html lang="en">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width, initial-scale=1">
<title>{html.escape(title)}</title>
<style>{CSS}</style>
</head>
<body>
<div class="layout">
<nav class="toc"><div class="title">Contents</div>{md.toc}</nav>
<main>
{body}
<p class="source">Generated from user-manual.md by build-user-manual.py. Edit the Markdown file, then rebuild.</p>
</main>
</div>
</body>
</html>
"""
    TARGET.write_bytes(page.encode("utf-8"))
    print(f"Wrote {TARGET}")


if __name__ == "__main__":
    main()
