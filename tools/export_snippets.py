#!/usr/bin/env python3
"""Exports the tested .NET examples to the docs site (tf-corra-docs content/snippets/net/).

    python3 tools/export_snippets.py ../tf-corra-docs            # write
    python3 tools/export_snippets.py ../tf-corra-docs --check    # fail if the docs differ

Examples live in test/Corra.Tests/DocsSnippetTests.cs between "// snippet: <name>" (or
"snippet-resume: <name>") and "end-snippet" lines, so they compile against the SDK and run in its
tests. Lines "// using …;", "// using var … = new …;", "// await using var … = await X.ConnectAsync();" and "// .AddX()" are shown uncommented (the test
gives the client a test HTTP handler instead). Every example runs in the test suite against the in-memory
Corra (test/Corra.Tests/InMemoryProducts.cs); tools/snippets_static/*.cs, if any, are copied as they are.
The region "ng" becomes the docs' {{ cfg.default_region }}.
"""
import re
import sys
import textwrap
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
SOURCE = ROOT / "test" / "Corra.Tests" / "DocsSnippetTests.cs"
START = re.compile(r"(?://|/\*)\s*snippet(?:-resume)?:\s*([a-z0-9-]+)")
UNCOMMENT = re.compile(r"^(\s*)// ((?:using [^()]*;)|(?:using var \w+ = new \w+\(\);)|(?:await using var \w+ = await [\w.]+\(\);)|(?:\.\w+\(\)))\s*$")


def extract() -> dict:
    snippets: dict = {}
    current = None
    for line in SOURCE.read_text().splitlines():
        m = START.search(line)
        if m:
            current = m.group(1)
            snippets.setdefault(current, [])
            continue
        if "end-snippet" in line:
            current = None
            continue
        if current:
            u = UNCOMMENT.match(line)
            if u:
                line = u.group(1) + u.group(2)
            elif line.strip() == "//":
                line = ""
            snippets[current].append(line)
    out = {}
    for name, lines in snippets.items():
        text = textwrap.dedent("\n".join(lines)).strip("\n") + "\n"
        text = text.replace('"ng"', '"{{ cfg.default_region }}"')
        out[name] = re.sub(r"\n{3,}", "\n\n", text)
    for f in sorted((ROOT / "tools" / "snippets_static").glob("*.cs")):
        out[f.stem] = f.read_text()
    return out


def main() -> int:
    if len(sys.argv) < 2:
        print(__doc__)
        return 2
    dest = Path(sys.argv[1]) / "content" / "snippets" / "net"
    check = "--check" in sys.argv
    snippets = extract()
    differs = []
    for name, text in sorted(snippets.items()):
        p = dest / f"{name}.cs"
        if not p.exists() or p.read_text() != text:
            differs.append(name)
            if not check:
                p.write_text(text)
    print(f"{len(snippets)} snippets; {'differ' if check else 'written'}: {', '.join(differs) or 'none'}")
    return 1 if check and differs else 0


if __name__ == "__main__":
    sys.exit(main())
