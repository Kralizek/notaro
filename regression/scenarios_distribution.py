"""F02, F03: the files of a release on machines that have never seen .NET or Notaro."""
import json, pathlib, re, tarfile, tempfile, zipfile

import harness, system
from harness import EXECUTABLE, REPOSITORY, Shell, run
from run import expect, generic

GLIBC, OLDEST_GLIBC, MUSL = "debian:12-slim", "almalinux:9", "alpine:3.22"
WINDOWS = "mcr.microsoft.com/windows/nanoserver:ltsc2025"  # Its version must be that of the host.
LINUX_ONLY = {"windows": "there is no installer yet, see #40", "macos": "there is no installer yet, see #41"}


def container(image, script, *mounts, network="none", env=()):
    arguments = [a for source, target in mounts for a in ("--volume", f"{source}:{target}:ro")] + [a for e in env for a in ("--env", e)]
    return run(["docker", "run", "--rm", "--network", network, *arguments, image, "sh", "-c", script], REPOSITORY, timeout=240)


@generic("F02")
def executable_without_dotnet(tools):
    """No .NET, no Git and no ICU. The only requirement is the OpenSSL library on Linux, and nothing on Windows."""
    if system.WINDOWS:
        return executable_in_a_bare_windows(tools)
    executable = (tools.notaro, "/usr/local/bin/notaro")
    bare = container(GLIBC, "notaro --version; notaro run --format json -- touch /executed; code=$?; ls /executed 2>/dev/null; exit $code", executable)
    version, *report = bare.stdout.splitlines()
    report = json.loads("\n".join(report))
    expect((version, bare.returncode, report["diagnostics"][0]["code"]), (harness.VERSION, 2, "environment.unsupported"), "without OpenSSL, an ordinary error and no execution", bare.stdout + bare.stderr)

    r = container(GLIBC, """set -e
apt-get update -qq; apt-get install -qq -y --no-install-recommends libssl3 >/dev/null 2>&1
! command -v dotnet; ! command -v git
mkdir -p /work/source && cd /work/source && echo content > file.txt
notaro run --quiet -- sh -c 'echo executed >> /work/marker'
notaro run --format json -- sh -c 'echo executed >> /work/marker' > /work/second
wc -l < /work/marker; cat /work/second""", executable, network="bridge")
    expect(r.returncode, 0, "with OpenSSL", r.stdout + r.stderr)
    executions, *report = r.stdout.splitlines()
    expect((executions.strip(), json.loads("\n".join(report))["validation"]["execution"]), ("1", "reused"), "one execution, then reuse", r.stdout)


def executable_in_a_bare_windows(tools):
    with tempfile.TemporaryDirectory() as folder:
        script = pathlib.Path(folder) / "test.cmd"
        run_it = r'C:\tool\notaro.exe run {0} -- cmd /c "echo executed>> C:\work\marker"'
        script.write_text("\r\n".join(["@echo off", "where dotnet git 2>nul && exit /b 9", r"mkdir C:\work\source && cd /d C:\work\source || exit /b 8", "echo content> file.txt",
                                       r"C:\tool\notaro.exe --version || exit /b 7", run_it.format("--quiet") + " || exit /b 6", run_it.format("--format json") + r" > C:\work\second || exit /b 5",
                                       r"type C:\work\marker", "echo ---", r"type C:\work\second", ""]), newline="")
        mounts = [a for source, target in ((tools.notaro.parent, r"C:\tool"), (folder, r"C:\script")) for a in ("--volume", f"{source}:{target}:ro")]
        r = run(["docker", "run", "--rm", "--network", "none", "--user", "ContainerAdministrator", *mounts, WINDOWS, "cmd", "/c", r"C:\script\test.cmd"], REPOSITORY, timeout=900)
    expect(r.returncode, 0, "without .NET and Git", r.stdout + r.stderr)
    before, report = r.stdout.split("---", 1)
    expect((before.split()[0], before.count("executed"), json.loads(report)["validation"]["execution"]), (harness.VERSION, 1, "reused"), "one execution, then reuse", r.stdout)


@generic("F02")
def command_line_of_the_executable(tools):
    """The executable is compiled ahead of time, and its command framework uses reflection. Unit tests run other code."""
    if system.NAME == "linux":
        r = container(OLDEST_GLIBC, "notaro --version", (tools.notaro, "/usr/local/bin/notaro"))
        expect((r.returncode, r.stdout.strip()), (0, harness.VERSION), "with the oldest supported glibc, 2.34", r.stderr)
    contract = json.loads((REPOSITORY / "protocols/opencli/notaro.json").read_text())
    values = {"FILE": "file", "DIRECTORY": ".", "NAME": "name", "FORMAT": "json", "POLICY": "required"}
    with Shell(tools) as w:
        for command in (c for c in contract["commands"] if c["name"] != "help"):
            name, options = command["name"], command.get("options", [])
            help_text = run([tools.notaro, name, "--help"], w.root, w.env)
            expect((help_text.returncode, [o["name"] for o in options if o["name"] not in help_text.stdout]), (0, []), f"help of {name}", help_text.stdout + help_text.stderr)
            # Every option is accepted: with all of them, only the unknown one at the end is an error.
            given = [a for o in options for a in [o["name"], *(values[v["name"]] for v in o.get("arguments", []))]]
            r = run([tools.notaro, name, *given, "--unknown"], w.root, w.env)
            expect((r.returncode, "Unknown option '--unknown'" in (r.stdout + r.stderr).replace("\\u0027", "'")), (2, True), f"options of {name}", r.stdout + r.stderr)


@generic("F02")
def contents(tools):
    with tarfile.open(tools.archive) as archive:
        expect(set(archive.getnames()), {EXECUTABLE, "LICENSE"}, "archive")
    for package in ("Build", "VSTest", "MTP"):
        with zipfile.ZipFile(tools.feed / f"Notaro.{package}.{harness.VERSION}.nupkg") as file:
            entries, nuspec = file.namelist(), file.read(f"Notaro.{package}.nuspec").decode()
        expect(("README.md" in entries, "MIT" in nuspec, f"<version>{harness.VERSION}</version>" in nuspec), (True, True, True), package)
        expect([e for e in entries if "Microsoft.Build" in e or "Spectre" in e], [], f"{package} brings nothing that its host provides or that belongs to the executable")
        expect("<dependency id=" in nuspec and package != "MTP", False, f"{package} has no dependencies that reach the user's tests")


@generic("F03", not_on=LINUX_ONLY)
def installer(tools):
    """The installer of the Dev Container Feature and of the setup Action, in clean images."""
    feature = REPOSITORY / "features/notaro"
    mounts = ((feature, "/feature"), (tools.feed, "/assets"))
    sums = {l.split()[1]: l.split()[0] for l in (tools.feed / "SHA256SUMS").read_text().splitlines()}
    base = [f"VERSION={harness.VERSION}", "DOWNLOAD_URL=file:///assets"]

    def install(*env, image=GLIBC, before="", after="; code=$?; command -v notaro; exit $code"):
        r = container(image, f"{before}bash /feature/install.sh{after}", *mounts, network="bridge", env=[*base, *env])
        return r.returncode, "/usr/local/bin/notaro" in r.stdout, r.stdout + r.stderr

    code, installed, output = install(after="; notaro --version && command -v notaro && ls -A /root /etc/notaro 2>/dev/null; find / -xdev -newer /feature/install.sh -name '*notaro*' -not -path '/proc/*' 2>/dev/null")
    expect((code, installed, harness.VERSION in output, "notaro.yaml" in output), (0, True, True, False), "installed on PATH, without configuration", output)
    code, installed, output = install(f"SHA256={sums[tools.archive.name]}")
    expect((code, installed), (0, True), "pinned checksum", output)
    for name, env in {"a wrong checksum": "SHA256=" + "0" * 64, "an unknown version": "VERSION=9.9.9", "a range": "VERSION=latest"}.items():
        code, installed, output = install(env)
        expect((code, installed, "was not installed" in output), (1, False, True), name, output)
    # The published feature contains the checksums of its version, and does not ask the server for them.
    bundled = "mkdir /published; cp /feature/* /published; echo '{0}  {1}' > /published/SHA256SUMS; bash /published/install.sh && exit 0; exit 1; "
    for name, checksum, expected in (("right", sums[tools.archive.name], 0), ("wrong", "1" * 64, 1)):
        code, _, output = install(before=bundled.format(checksum, tools.archive.name))
        expect(code, expected, f"{name} bundled checksum", output)
    other = "printf '#!/bin/sh\\n[ \"$1\" = -m ] && echo riscv64 || echo Linux\\n' > /usr/local/sbin/uname; chmod +x /usr/local/sbin/uname; "
    code, installed, output = install(before=other)
    expect((code, installed, "riscv64 is not supported" in output), (1, False, True), "another architecture", output)
    r = container(MUSL, "apk add -q bash curl && bash /feature/install.sh; code=$?; command -v notaro; exit $code", *mounts, network="bridge", env=base)
    expect((r.returncode, "musl" in r.stderr), (1, True), "musl", r.stdout + r.stderr)


@generic("F03", not_on=LINUX_ONLY)
def action_uses_the_same_installer(tools):
    text = (REPOSITORY / "actions/setup/action.yml").read_text()
    expect("features/notaro/install.sh" in text, True, "one installer")
    with Shell(tools) as w:
        path = w.base / "path"
        script = re.search(r"run: \|\n((?: {8}.*\n?)+)", text)[1]
        env = w.env | {"VERSION": harness.VERSION, "SHA256": "", "DOWNLOAD_URL": f"file://{tools.feed}", "INSTALL_DIRECTORY": str(w.base / "bin"), "GITHUB_PATH": str(path), "GITHUB_ACTION_PATH": str(REPOSITORY / "actions/setup")}
        r = run(["bash", "-eo", "pipefail", "-c", script], w.root, env)
        expect((r.returncode, path.read_text().strip()), (0, str(w.base / "bin")), "on the path of later steps", r.stdout + r.stderr)
        expect(run([w.base / "bin/notaro", "--version"], w.root).stdout.strip(), harness.VERSION, "installed")
        expect(w.git("status", "--porcelain"), "", "the checkout is untouched")
