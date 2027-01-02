#!/usr/bin/env python3
"""cross-platform-portability between machines: one system publishes evidence, and the real executables of the others decide about it.

handoff.py record FOLDER --artifacts FILES      on each system
handoff.py accept FOLDER... --artifacts FILES   with the recorded folders of all systems

FILES are sealed files of this commit. Use --tools FOLDER instead for a folder that run.py has prepared.
"""
import argparse, concurrent.futures, json, pathlib, sys, tempfile

import harness, system
from harness import SDKS, Shell, Tools, Workspace, run

SYSTEM = f"{system.NAME}-{system.ARCHITECTURE}"
# The same command everywhere. It proves its execution with a folder beside the repository.
COMMAND = ["git", "init", "-q", "../executed"]
SOURCE, PLATFORM, REGION = {"kind": "git"}, {"kind": "platform"}, {"kind": "environment", "settings": {"variables": ["Region"], "ignoreCase": True}}
NATIVE = [(SDKS[0], "vstest"), (SDKS[1], "mtp")]


def expect(actual, expected, context, detail=""):
    if actual != expected:
        raise AssertionError(f"{context}: expected {expected!r}, got {actual!r}\n{detail}")


def generic(w, verb, *, env=None, **inputs):
    """Exit code, and whether the command was executed. The configuration is outside, so the repository is always the same."""
    options = ()
    if inputs:
        # In a folder of its own: from above the repository, it would also be found without the option.
        path = w.base / "configuration/notaro.yaml"
        path.parent.mkdir(exist_ok=True)
        path.write_text(json.dumps({"version": 1, "root": True, "inputs": {"source": SOURCE} | inputs, "store": {"kind": "git"}}))
        options = ("--config", path, "--root", w.root)
    r = w.notaro(verb, *options, env=env, command=COMMAND)
    executed = (w.base / "executed").exists()
    system.remove(w.base / "executed")
    return r.exit_code, executed


def bundle(w, target):
    origin = w.base / "origin.git"
    run(["git", "clone", "-q", "--bare", w.root, origin], w.base, w.env, check=True)
    run(["git", "remote", "add", "origin", origin], w.root, w.env, check=True)
    r = w.notaro("publish")
    expect(r.exit_code, 0, "publish", r)
    run(["git", "bundle", "create", "-q", target, "--all"], origin, w.env, check=True)


def unbundle(source, folder):
    origin = folder / "origin.git"
    run(["git", "clone", "-q", "--mirror", source, origin], folder, check=True)
    return origin


def record(tools, folder):
    folder.mkdir(parents=True)
    with Shell(tools) as w:
        expect(generic(w, "run"), (0, True), "defaults")
        expect(generic(w, "run", platform=PLATFORM), (0, True), "with the platform")
        expect(generic(w, "run", region=REGION, env={"Region": "eu"}), (0, True), "with a variable")
        bundle(w, folder / "generic.bundle")
    for sdk, platform in NATIVE:
        w = Workspace(tools, sdk, platform)
        try:
            w.project("A").project("B", "mstest").solution("All", "A", "B").commit()
            r = w.wrapped("All.slnx")
            expect((r.exit_code, len(r.executed), r.report["validation"]["composition"]), (0, 2, "registered"), "tests", r)
            bundle(w, folder / f"{platform}.bundle")
        finally:
            w.close()
    (folder / "system").write_text(SYSTEM)


def accept_generic(tools, folder, recorded):
    base = pathlib.Path(tempfile.mkdtemp(prefix="notaro-handoff-")).resolve()
    try:
        w = Shell(tools, base / "clone", unbundle(folder / "generic.bundle", base))
        expect(generic(w, "verify"), (1, False), "nothing before the refresh")
        expect(w.notaro("refresh").exit_code, 0, "refresh")
        expect([generic(w, "verify"), generic(w, "run")], [(0, False), (0, False)], "defaults are reused")
        same = recorded == SYSTEM
        expect([generic(w, "verify", platform=PLATFORM), generic(w, "run", platform=PLATFORM)], [(0 if same else 1, False), (0, not same)], "the platform input separates systems")
        for spelling in ("Region", "REGION"):
            expect(generic(w, "run", region=REGION, env={spelling: "eu"}), (0, False), "the same variable is reused")
        for env in ({"Region": "us"}, {"Region": ""}, {}):
            expect(generic(w, "verify", region=REGION, env=env), (1, False), f"another value: {env}")
    finally:
        system.remove(base)


def accept_native(tools, folder, recorded, sdk, platform):
    base = pathlib.Path(tempfile.mkdtemp(prefix="notaro-handoff-")).resolve()
    w = Workspace(tools, sdk, platform, origin=unbundle(folder / f"{platform}.bundle", base))
    try:
        expect(w.notaro("refresh").exit_code, 0, "refresh")
        whole = w.wrapped("All.slnx")
        expect((whole.exit_code, "childExitCode" in whole.report, whole.executed), (0, False, {}), "the whole command is reused", whole)
        native = w.test("All.slnx")
        expect((native.exit_code, native.executed), (0, {}), "a plain 'dotnet test' builds and reuses each project", native)
        w.test("B/B.csproj", env={"NOTARO_FORCE": "true", "PROBE_B": "fail"})
        partial = w.wrapped("All.slnx")
        expect((partial.exit_code, list(partial.executed)), (0, [f"B@{w.framework}"]), "one project is reused, the other runs", partial)
    finally:
        w.close()
        system.remove(base)


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("action", choices=("record", "accept"))
    parser.add_argument("folders", nargs="+", type=lambda p: pathlib.Path(p).resolve())
    parser.add_argument("--tools")
    parser.add_argument("--artifacts")
    options = parser.parse_args()
    if not options.tools and not options.artifacts:
        parser.error("--tools or --artifacts is required")
    tools = Tools(pathlib.Path(options.tools or tempfile.mkdtemp(prefix="notaro-tools-")).resolve(), options.artifacts)
    if not tools.notaro.exists():
        tools.prepare()
    if options.action == "record":
        record(tools, options.folders[0])
        print(f"recorded on {SYSTEM}")
        return 0
    cases = []
    for folder in options.folders:
        recorded = (folder / "system").read_text()
        cases.append((f"{recorded} -> {SYSTEM}, any command", accept_generic, (tools, folder, recorded)))
        cases += [(f"{recorded} -> {SYSTEM}, {platform} with SDK {sdk}", accept_native, (tools, folder, recorded, sdk, platform)) for sdk, platform in NATIVE]
    failed = False
    with concurrent.futures.ThreadPoolExecutor(3) as pool:
        for name, future in [(name, pool.submit(function, *arguments)) for name, function, arguments in cases]:
            error = future.exception()
            failed |= error is not None
            print(f"{'FAIL' if error else 'PASS'} cross-platform-portability {name}" + (f"\n    {error}" if error else ""), flush=True)
    return int(failed)


if __name__ == "__main__":
    sys.exit(main())
