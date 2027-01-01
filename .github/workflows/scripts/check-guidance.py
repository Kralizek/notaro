#!/usr/bin/env python3
"""Checks what consumers read: relative links and anchors, diagnostic codes, command options, code samples and the skill."""
import importlib.util, json, os, pathlib, re, sys

root = pathlib.Path(__file__).resolve().parents[3]
constants = lambda path: set(re.findall(r'const string \w+ = "([a-z]+\.[a-z.-]+)"', (root / path).read_text()))
core, integration = constants("src/Notaro.Engine/NotaroException.cs"), constants("src/Notaro.Build/DotnetDiagnostics.cs")
codes = core | integration
prefixes = {c.split(".")[0] for c in codes}
options = set(re.findall(r"--[a-z-]+", (root / "protocols/opencli/notaro.json").read_text()))
problems = []
# The core transports the codes of an integration without knowing them, and each of them has a remedy for consumers.
problems += [f"{c}: not in the namespace of the integration" for c in integration if not c.startswith("dotnet.")]
problems += [f"{s.relative_to(root)}: knows a code of an integration" for p in ("Engine", "Cli") for s in root.glob(f"src/Notaro.{p}/**/*.cs") if not {"bin", "obj"} & set(s.parts) and '"dotnet.' in s.read_text()]
guidance = (root / "docs/guide/troubleshooting.md").read_text()
problems += [f"troubleshooting.md: {c} is not explained" for c in sorted(integration) if f"`{c}`" not in guidance]
documents = [root / "README.md", root / "CONTRIBUTING.md", root / "SECURITY.md", root / "docs/installation.md", *root.glob("docs/guide/**/*.md"), *root.glob("skills/**/*.md"), *root.glob("features/**/*.md"), *root.glob("src/*/README.md")]


def anchors(document):
    """The fragments that GitHub creates for the headings of a Markdown file."""
    found, seen = set(), {}
    for heading in re.findall(r"^#{1,6} +(.+?) *$", re.sub(r"^ *```.*?^ *```", "", document.read_text(), flags=re.S | re.M), re.M):
        slug = re.sub(r"[^\w\- ]", "", re.sub(r"\[([^]]*)\]\([^)]*\)", r"\1", heading).lower()).replace(" ", "-")
        found.add(f"{slug}-{seen[slug]}" if slug in seen else slug)
        seen[slug] = seen.get(slug, 0) + 1
    return found


for document in documents:
    text, name = document.read_text(), document.relative_to(root)
    for target, anchor in re.findall(r"\]\(([^)#\s]*)(?:#([^)\s]*))?[^)]*\)", text):
        path = target.removeprefix("https://github.com/Kralizek/notaro/blob/master/").removeprefix("https://github.com/Kralizek/notaro/tree/master/")
        if path == target and "://" in target:
            continue
        file = pathlib.Path(os.path.normpath(root / path if path != target else document.parent / target if target else document))
        if not file.exists():
            problems.append(f"{name}: broken link {target}")
            continue
        if anchor and file.suffix == ".md" and anchor not in anchors(file):
            problems.append(f"{name}: broken anchor {target}#{anchor}")
        skill = root / "skills/notaro"
        if name.parts[0] != "skills" and file.is_relative_to(skill) and file not in (skill, skill / "SKILL.md"):
            problems.append(f"{name}: product documentation depends on the skill: {target}")
    problems += [f"{name}: unknown diagnostic {c}" for c in re.findall(r"`([a-z]+(?:\.[a-z-]+)+)`", text) if c.split(".")[0] in prefixes and c not in codes]
    for command in re.findall(r"notaro (?:run|verify|refresh|publish)([^`\n]*)", text):
        problems += [f"{name}: unknown option {o}" for o in re.findall(r"--[a-z-]+", re.split(r" -- ", command)[0]) if o not in options]
    for block in re.findall(r"^ *```json\n(.*?)```", text, re.S | re.M):
        try:
            json.loads(block if block.lstrip().startswith("{") else "{" + block + "}")
        except ValueError as e:
            problems.append(f"{name}: invalid JSON: {e}")
spec = importlib.util.spec_from_file_location("references", pathlib.Path(__file__).with_name("skill-references.py"))
references = importlib.util.module_from_spec(spec)
spec.loader.exec_module(references)
problems += references.stale()
print("\n".join(problems) or f"{len(documents)} documents are consistent")
sys.exit(1 if problems else 0)
