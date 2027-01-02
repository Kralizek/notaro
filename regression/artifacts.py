#!/usr/bin/env python3
"""Where the files of a release come from. Each build records its files, and sealing joins them only if they belong together.

artifacts.py record FOLDER NAME VERSION    after a build: writes FOLDER/NAME.part.json about every file in the folder
artifacts.py seal FOLDER VERSION           joins the parts, writes SHA256SUMS and provenance.json. Every supported platform is
                                           required, or only this one with --local
artifacts.py verify FOLDER [--commit SHA] [--checksums SHA256] [--complete]
"""
import argparse, hashlib, json, pathlib, platform, subprocess, sys

REPOSITORY = pathlib.Path(__file__).resolve().parent.parent
SOURCES = ("src", "tests", "protocols", "regression", ".github", *(f":(glob){p}" for p in ("*.props", "*.targets", "*.rsp", "*.slnx", "global.json", "[Nn]u[Gg]et.config", ".editorconfig", ".globalconfig")))
RUNTIMES = ("linux-x64", "linux-arm64", "win-x64", "osx-arm64")
SUMS, PROVENANCE, PART = "SHA256SUMS", "provenance.json", ".part.json"


class Rejected(Exception):
    """These files prove nothing about this source."""


def digest(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def source():
    git = lambda *a: subprocess.run(["git", *a], cwd=REPOSITORY, capture_output=True, text=True, check=True).stdout.strip()
    # A build picks up new files in these places. Elsewhere they are results, such as the files of this build.
    changes = git("status", "--porcelain", "--untracked-files=no") or git("status", "--porcelain", "--untracked-files=all", "--", *SOURCES)
    return {"commit": git("rev-parse", "HEAD"), "tree": git("rev-parse", "HEAD^{tree}"), "modified": bool(changes)}


def packages_of(version):
    return {f"Notaro.{name}.{version}.nupkg" for name in ("Build", "VSTest", "MTP", "Cli")}


def files_for(version, runtime):
    """The archive and the package of the .NET tool, which executable.sh makes from the same file."""
    return {f"notaro-{version}-{runtime}.tar.gz", f"Notaro.Cli.{runtime}.{version}.nupkg"}


def digests(folder, *own):
    """Everything in the folder except our own files, so that a file nobody expects is refused instead of overlooked."""
    entries = {p.name: p for p in sorted(folder.iterdir()) if p.name not in own}
    if folders := [n for n, p in entries.items() if not p.is_file()]:
        raise Rejected(f"not a file: {', '.join(folders)}")
    return {n: digest(p) for n, p in entries.items()}


def record(folder, name, version):
    part = {"version": version, "source": source(), "builtOn": platform.platform(), "files": digests(folder)}
    if not part["files"]:
        raise Rejected(f"{folder} has no files to record")
    (folder / f"{name}{PART}").write_text(json.dumps(part, indent=1))


def expected_files(version, runtimes):
    return packages_of(version).union(*(files_for(version, r) for r in runtimes))


def seal(folder, version, runtimes=RUNTIMES):
    parts = {p.name.removesuffix(PART): json.loads(p.read_text()) for p in sorted(folder.glob(f"*{PART}"))}
    here, files = source(), {}
    for name, part in parts.items():
        if part["source"] != here or part["version"] != version:
            raise Rejected(f"part '{name}' is version {part['version']} of {part['source']}, not {version} of {here}")
        for file, sha in part["files"].items():
            if file in files:
                raise Rejected(f"{file} belongs to two parts")
            files[file] = sha
    found = digests(folder, *(f"{name}{PART}" for name in parts))
    if files != found:
        raise Rejected(f"changed or without a recorded build: {', '.join(sorted(n for n in files.keys() | found.keys() if files.get(n) != found.get(n)))}")
    wrong = expected_files(version, runtimes) ^ files.keys()
    if wrong:
        raise Rejected(f"missing or unexpected: {', '.join(sorted(wrong))}")
    (folder / SUMS).write_text("".join(f"{sha}  {name}\n" for name, sha in sorted(files.items())), newline="\n")
    (folder / PROVENANCE).write_text(json.dumps({"format": 1, "version": version, "source": here, "checksums": digest(folder / SUMS), "builds": {n: {"on": p["builtOn"], "files": sorted(p["files"])} for n, p in parts.items()}}, indent=1))
    for name in parts:
        (folder / f"{name}{PART}").unlink()


def verify(folder, commit=None, checksums=None, complete=False, version=None):
    """What provenance.json says, after checking that it is true for exactly the files that are here."""
    try:
        provenance = json.loads((folder / PROVENANCE).read_text())
        listed = {name: sha for sha, name in (line.split("  ", 1) for line in (folder / SUMS).read_text().splitlines())}
        if provenance["format"] != 1:
            raise Rejected(f"unknown format {provenance['format']} of {PROVENANCE}")
        sealed, origin, runtimes = provenance["version"], provenance["source"], [r for r in RUNTIMES if f"notaro-{provenance['version']}-{r}.tar.gz" in listed]
        origin["commit"], origin["modified"], provenance["checksums"]
    except (OSError, ValueError, KeyError, TypeError) as e:
        raise Rejected(f"the files in {folder} have no usable provenance: {e!r}")
    if digest(folder / SUMS) != provenance["checksums"] or checksums is not None and checksums != provenance["checksums"]:
        raise Rejected(f"{SUMS} is not the one that was sealed")
    found = digests(folder, SUMS, PROVENANCE)
    if found != listed:
        raise Rejected(f"changed, missing or added since they were sealed: {', '.join(sorted(n for n in found.keys() | listed.keys() if found.get(n) != listed.get(n)))}")
    if version is not None and version != sealed:
        raise Rejected(f"these files are version {sealed}, not {version}")
    wrong = expected_files(sealed, RUNTIMES if complete else runtimes) ^ listed.keys()
    if wrong:
        raise Rejected(f"missing or unexpected: {', '.join(sorted(wrong))}")
    if commit is not None and (origin["commit"] != commit or origin["modified"]):
        raise Rejected(f"built from {origin['commit']}{' with changes' if origin['modified'] else ''}, not from {commit}")
    return provenance


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    actions = parser.add_subparsers(dest="action", required=True)
    for name, arguments in {"record": ("folder", "name", "version"), "seal": ("folder", "version"), "verify": ("folder",)}.items():
        action = actions.add_parser(name)
        for argument in arguments:
            action.add_argument(argument, **({"type": pathlib.Path} if argument == "folder" else {}))
    actions.choices["seal"].add_argument("--local", action="store_true")
    for option in ("--commit", "--checksums", "--version"):
        actions.choices["verify"].add_argument(option)
    actions.choices["verify"].add_argument("--complete", action="store_true")
    o = parser.parse_args()
    try:
        if o.action == "record":
            record(o.folder, o.name, o.version)
        elif o.action == "seal":
            import system
            seal(o.folder, o.version, [system.RUNTIME] if o.local else RUNTIMES)
            print((o.folder / SUMS).read_text(), end="")
        else:
            p = verify(o.folder, o.commit, o.checksums, o.complete, o.version)
            print(f"{p['version']} of {p['source']['commit']}, checksums {p['checksums']}")
    except Rejected as e:
        print(f"Rejected: {e}", file=sys.stderr)
        return 1
    return 0


if __name__ == "__main__":
    sys.exit(main())
