#!/usr/bin/env python3
"""Generates the references of the consumer skill from the guide in docs/guide. With --check, only reports stale copies.

The skill works when installed alone, so it needs its own copy. The guide is canonical: never edit the copies.
"""
import os, pathlib, re, sys

root = pathlib.Path(__file__).resolve().parents[3]
guide, references = root / "docs/guide", root / "skills/notaro/references"
header = "<!-- Generated from {} by .github/workflows/scripts/skill-references.py. Do not edit. -->\n"
online = "https://github.com/Kralizek/notaro/{}/master/{}"


def pages():
    return {p.name: p for p in sorted(guide.glob("*.md")) if p.name != "README.md"}  # The index is SKILL.md there.


def generate(source):
    def link(match):
        target, anchor = match[1], match[2] or ""
        if not target or "://" in target or target in pages():
            return match[0]
        path = pathlib.Path(os.path.normpath(source.parent / target))
        return "](" + online.format("tree" if path.is_dir() else "blob", path.relative_to(root).as_posix()) + anchor + ")"

    return header.format(source.relative_to(root).as_posix()) + "\n" + re.sub(r"\]\(([^)#\s]*)(#[^)\s]*)?\)", link, source.read_text(encoding="utf-8"))


def stale():
    expected = {references / name: generate(source) for name, source in pages().items()}
    problems = [f"{p.relative_to(root).as_posix()}: stale, run .github/workflows/scripts/skill-references.py" for p, text in expected.items() if not p.is_file() or p.read_text(encoding="utf-8") != text]
    # A reference that only agents need has no header. One with a header whose page is gone is left over.
    problems += [f"{p.relative_to(root).as_posix()}: its page is gone, delete it" for p in sorted(references.glob("*.md")) if p not in expected and p.read_text(encoding="utf-8").startswith("<!-- Generated from ")]
    return problems


if __name__ == "__main__":
    if sys.argv[1:] == ["--check"]:
        problems = stale()
        print("\n".join(problems) or "The references of the skill are current")
        sys.exit(1 if problems else 0)
    references.mkdir(parents=True, exist_ok=True)
    for name, source in pages().items():
        (references / name).write_text(generate(source), encoding="utf-8", newline="\n")
        print(f"wrote {(references / name).relative_to(root).as_posix()}")
