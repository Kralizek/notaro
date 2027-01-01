#!/usr/bin/env python3
"""Checks what consumers read: relative links, diagnostic codes, command options and code samples."""
import json, pathlib, re, sys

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
guidance = (root / "skills/notaro/references/troubleshooting.md").read_text()
problems += [f"troubleshooting.md: {c} is not explained" for c in sorted(integration) if f"`{c}`" not in guidance]
documents = [root / "README.md", root / "CONTRIBUTING.md", root / "SECURITY.md", *root.glob("skills/**/*.md"), *root.glob("features/**/*.md"), *root.glob("src/*/README.md")]
for document in documents:
    text, name = document.read_text(), document.relative_to(root)
    for target in re.findall(r"\]\(([^)#]+)[^)]*\)", text):
        path = target.removeprefix("https://github.com/Kralizek/notaro/blob/master/").removeprefix("https://github.com/Kralizek/notaro/tree/master/")
        if path != target and not (root / path).exists() or path == target and "://" not in target and not (document.parent / target).exists():
            problems.append(f"{name}: broken link {target}")
    problems += [f"{name}: unknown diagnostic {c}" for c in re.findall(r"`([a-z]+(?:\.[a-z-]+)+)`", text) if c.split(".")[0] in prefixes and c not in codes]
    for command in re.findall(r"notaro (?:run|verify|refresh|publish)([^`\n]*)", text):
        problems += [f"{name}: unknown option {o}" for o in re.findall(r"--[a-z-]+", re.split(r" -- ", command)[0]) if o not in options]
    for block in re.findall(r"^ *```json\n(.*?)```", text, re.S | re.M):
        try:
            json.loads(block if block.lstrip().startswith("{") else "{" + block + "}")
        except ValueError as e:
            problems.append(f"{name}: invalid JSON: {e}")
print("\n".join(problems) or f"{len(documents)} documents are consistent")
sys.exit(1 if problems else 0)
