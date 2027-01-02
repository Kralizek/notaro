"""Domain distribution: the files of a release on machines that have never seen .NET or Notaro."""
import json, os, pathlib, re, shutil, sys, tarfile, tempfile, zipfile

import harness, system
from harness import EXECUTABLE, REPOSITORY, RUNTIME, Shell, Workspace, run
from run import expect, generic, scenario

GLIBC, OLDEST_GLIBC, MUSL = "debian:12-slim", "almalinux:9", "alpine:3.22"
WINDOWS = "mcr.microsoft.com/windows/nanoserver:ltsc2025"  # Its version must be that of the host.


def container(image, script, *mounts, network="none", env=()):
    arguments = [a for source, target in mounts for a in ("--volume", f"{source}:{target}:ro")] + [a for e in env for a in ("--env", e)]
    return run(["docker", "run", "--rm", "--network", network, *arguments, image, "sh", "-c", script], REPOSITORY, timeout=240)


@generic("executable-distribution")
def executable_without_dotnet(tools):
    """No .NET, no Git and no ICU. The only requirement is the OpenSSL library on Linux, and nothing elsewhere."""
    if system.NAME == "macos":
        return executable_in_a_bare_macos(tools)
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


def executable_in_a_bare_macos(tools):
    """There are no containers of macOS. Instead, the sandbox hides .NET and everything else that does not belong to the system."""
    hidden = ["/usr/local", "/opt", "/Library/Developer", "/Applications", str(pathlib.Path.home() / ".dotnet"), str(pathlib.Path.home() / ".nuget"), os.environ.get("DOTNET_ROOT", "/usr/local/share/dotnet")]
    profile = "(version 1)(allow default)(deny file-read* " + " ".join(f'(subpath "{pathlib.Path(p).resolve()}")' for p in hidden) + ")"
    with tempfile.TemporaryDirectory() as folder:
        folder = pathlib.Path(folder).resolve()
        (folder / "source").mkdir()
        (folder / "source/file.txt").write_text("content")
        shutil.copy(tools.notaro, folder / "notaro")
        command = ["/usr/bin/sandbox-exec", "-p", profile, "/bin/sh", "-c", """set -e
if command -v dotnet || command -v git || ls "$HIDDEN" 2>/dev/null; then exit 9; fi
../notaro --version
../notaro run --quiet -- sh -c 'echo executed >> ../marker'
../notaro run --format json -- sh -c 'echo executed >> ../marker' > ../second"""]
        r = run(command, folder / "source", {"PATH": "/bin", "HOME": str(folder), "TMPDIR": str(folder), "HIDDEN": hidden[-1]})
        expect((r.returncode, r.stdout.strip()), (0, harness.VERSION), "without .NET and Git", r.stdout + r.stderr)
        expect(((folder / "marker").read_text().count("executed"), json.loads((folder / "second").read_text())["validation"]["execution"]), (1, "reused"), "one execution, then reuse")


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


@generic("executable-distribution")
def command_line_of_the_executable(tools):
    """The executable is compiled ahead of time, and its command framework uses reflection. Unit tests run other code."""
    if system.NAME == "linux":
        r = container(OLDEST_GLIBC, "notaro --version", (tools.notaro, "/usr/local/bin/notaro"))
        expect((r.returncode, r.stdout.strip()), (0, harness.VERSION), "with the oldest supported glibc, 2.34", r.stderr)
    if system.NAME == "macos":
        oldest = re.search(r"minos (\S+)", run(["otool", "-l", tools.notaro], REPOSITORY, check=True).stdout)[1]
        expect(oldest, "14.0", "the oldest supported macOS")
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


@generic("executable-distribution")
def contents(tools):
    with tarfile.open(tools.archive) as archive:
        expect(set(archive.getnames()), {EXECUTABLE, "LICENSE"}, "archive")
        released = archive.extractfile(EXECUTABLE).read()
    with zipfile.ZipFile(tools.feed / f"Notaro.Cli.{RUNTIME}.{harness.VERSION}.nupkg") as file:
        folder = f"tools/any/{RUNTIME}/"
        expect({e for e in file.namelist() if e.startswith("tools/")}, {folder + EXECUTABLE, folder + "DotnetToolSettings.xml"}, "the package of the tool for this platform")
        expect(file.read(folder + EXECUTABLE) == released, True, "the tool is the same file as in the archive")
    with zipfile.ZipFile(tools.feed / f"Notaro.Cli.{harness.VERSION}.nupkg") as file:
        expect([e for e in file.namelist() if e.startswith("tools/")], ["tools/any/any/DotnetToolSettings.xml"], "the main package of the tool contains no executable")
        named = set(re.findall(r'RuntimeIdentifier="([^"]+)" Id="Notaro\.Cli\.\1"', file.read("tools/any/any/DotnetToolSettings.xml").decode()))
    expect(named, {"linux-x64", "linux-arm64", "win-x64", "osx-arm64"}, "platforms of the tool")
    platforms = {a.name.removeprefix(f"notaro-{harness.VERSION}-").removesuffix(".tar.gz") for a in tools.feed.glob("notaro-*.tar.gz")}
    expect({r for r in named if (tools.feed / f"Notaro.Cli.{r}.{harness.VERSION}.nupkg").exists()}, platforms, "one package of the tool for each executable")
    for package in ("Build", "VSTest", "MTP"):
        with zipfile.ZipFile(tools.feed / f"Notaro.{package}.{harness.VERSION}.nupkg") as file:
            entries, nuspec = file.namelist(), file.read(f"Notaro.{package}.nuspec").decode()
        expect(("README.md" in entries, "MIT" in nuspec, f"<version>{harness.VERSION}</version>" in nuspec), (True, True, True), package)
        expect([e for e in entries if "Microsoft.Build" in e or "Spectre" in e], [], f"{package} brings nothing that its host provides or that belongs to the executable")
        expect("<dependency id=" in nuspec and package != "MTP", False, f"{package} has no dependencies that reach the user's tests")


@generic("installation-and-tooling")
def installer(tools):
    """The installer of the Dev Container Feature and of the setup Action, in clean images. Windows has its own."""
    if system.WINDOWS:
        return installer_of_windows(tools)
    if system.NAME == "macos":
        return installer_of_macos(tools)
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
    for name, env in {"a wrong checksum": "SHA256=" + "0" * 64, "an unknown version": "VERSION=9.9.9", "a range": "VERSION=latest", "no version": "VERSION="}.items():
        code, installed, output = install(env)
        expect((code, installed, "was not installed" in output), (1, False, True), name, output)
    other = "printf '#!/bin/sh\\n[ \"$1\" = -m ] && echo riscv64 || echo Linux\\n' > /usr/local/sbin/uname; chmod +x /usr/local/sbin/uname; "
    code, installed, output = install(before=other)
    expect((code, installed, "riscv64 is not supported" in output), (1, False, True), "another architecture", output)
    r = container(MUSL, "apk add -q bash curl && bash /feature/install.sh; code=$?; command -v notaro; exit $code", *mounts, network="bridge", env=base)
    expect((r.returncode, "musl" in r.stderr), (1, True), "musl", r.stdout + r.stderr)


def installer_of_macos(tools):
    script = REPOSITORY / "features/notaro/install.sh"
    checksum = next(l.split()[0] for l in (tools.feed / "SHA256SUMS").read_text().splitlines() if l.endswith(tools.archive.name))
    with Shell(tools) as w:
        shims, home = w.base / "shims", w.base / "home"
        shims.mkdir()
        home.mkdir()

        def install(**env):
            """Like a user who pipes the downloaded text into the bash 3.2 of the system, with the tools of the system."""
            base = {"PATH": "/usr/bin:/bin:/usr/sbin:/sbin", "HOME": str(home), "TMPDIR": str(w.base), "VERSION": harness.VERSION, "DOWNLOAD_URL": tools.feed.resolve().as_uri()}
            r = run(["/bin/bash", "-c", f"cat '{script}' | /bin/bash"], w.root, base | env)
            return r.returncode, r.stdout + r.stderr

        (shims / "uname").write_text('#!/bin/sh\n[ "$1" = -m ] && echo x86_64 || echo Darwin\n')
        (shims / "sysctl").write_text("#!/bin/sh\necho ${ROSETTA:-0}\n")
        for shim in shims.iterdir():
            shim.chmod(0o755)
        other, default = {"PATH": f"{shims}:/usr/bin:/bin"}, home / ".local/bin/notaro"
        for name, env in {"a wrong checksum": {"SHA256": "0" * 64}, "an unknown version": {"VERSION": "9.9.9"}, "a range": {"VERSION": "latest"}, "an Intel Mac": other}.items():
            code, output = install(**env)
            expect((code, default.exists(), "was not installed" in output), (1, False, True), name, output)
        for name, env in {"the checksums of the release": {}, "a pinned checksum, replacing a file": {"SHA256": checksum.upper()}, "a terminal under Rosetta": other | {"ROSETTA": "1"}}.items():
            code, output = install(**env)
            expect((code, "Add that folder to your PATH" in output, run([default, "--version"], w.root).stdout.strip()), (0, True, harness.VERSION), name, output)
        expect(sorted(p.name for p in home.iterdir()), [".local"], "no configuration, and no change of a shell profile")
        code, output = install(INSTALL_DIRECTORY=str(w.base / "chosen"))
        expect((code, (w.base / "chosen/notaro").exists(), "Add that folder" in output), (0, True, False), "a chosen folder", output)


def installer_of_windows(tools):
    script = REPOSITORY / "actions/setup/install.ps1"
    checksum = next(l.split()[0] for l in (tools.feed / "SHA256SUMS").read_text().splitlines() if l.endswith(tools.archive.name))
    user_path = r"(Get-Item HKCU:\Environment).GetValue('Path', '', 'DoNotExpandEnvironmentNames')"
    set_path = r"Set-ItemProperty HKCU:\Environment Path $env:NEW_PATH -Type ExpandString"

    def execute(w, shell, command=f"Get-Content -Raw -LiteralPath '{script}' | Invoke-Expression", **env):
        """By default like a user who pipes the downloaded text into the shell."""
        base = {"VERSION": harness.VERSION, "DOWNLOAD_URL": tools.feed.resolve().as_uri(), "INSTALL_DIRECTORY": str(w.base / "bin dir")}
        r = run([shell, "-NoProfile", "-NonInteractive", "-Command", command], w.root, w.env | base | env)
        return r.returncode, r.stdout + r.stderr

    for shell in ("powershell", "pwsh"):  # Windows PowerShell 5.1, which every machine has, and the current one.
        with Shell(tools) as w:
            executable = w.base / "bin dir/notaro.exe"
            for name, env in {"a wrong checksum": {"SHA256": "0" * 64}, "an unknown version": {"VERSION": "9.9.9"}, "a range": {"VERSION": "latest"}, "another architecture": {"PROCESSOR_ARCHITEW6432": "ARM64"}}.items():
                code, output = execute(w, shell, **env)
                expect((code, executable.exists(), "was not installed" in output), (1, False, True), f"{shell}: {name}", output)
            before = execute(w, shell, user_path)[1].strip()
            for name, env in {"the checksums of the release": {}, "a pinned checksum": {"SHA256": checksum}}.items():
                code, output = execute(w, shell, **env)
                expect((code, executable.exists()), (0, True), f"{shell}: {name}", output)
                expect(run([executable, "--version"], w.root).stdout.strip(), harness.VERSION, f"{shell}: {name}")
                executable.unlink()
            expect(execute(w, shell, user_path)[1].strip(), before, f"{shell}: a chosen folder does not change the PATH")
            expect(list(w.base.rglob("notaro.yaml")), [], "no configuration")

            # The default folder is on the PATH of the user, once, and the other entries stay as they were.
            local = w.base / "local"
            try:
                execute(w, shell, set_path, NEW_PATH=r"%USERPROFILE%\tools;C:\other")
                for _ in range(2):
                    code, output = execute(w, shell, INSTALL_DIRECTORY="", LOCALAPPDATA=str(local))
                    expect((code, (local / "Programs/notaro/notaro.exe").exists()), (0, True), f"{shell}: default folder", output)
                expect(execute(w, shell, user_path)[1].strip(), rf"%USERPROFILE%\tools;C:\other;{local}\Programs\notaro", f"{shell}: PATH")
            finally:
                execute(w, shell, set_path, NEW_PATH=before)


@scenario("installation-and-tooling")
def dotnet_tool(tools, sdk, platform):
    """The .NET tool of a repository. Its evidence and arguments are those of the executable, also for 'dotnet test'."""
    w = Workspace(tools, sdk, platform)
    try:
        # The home remembers where tools are, and .NET would add it to the PATH of the Windows user. Two installations at once in the shared folder of packages disturb each other.
        w.env |= {"DOTNET_CLI_HOME": str(w.base / "home"), "DOTNET_ADD_GLOBAL_TOOLS_TO_PATH": "false"}
        installing = {"NUGET_PACKAGES": str(w.base / "tool packages")}

        def dotnet(*arguments, env=None):
            return run(["dotnet", *arguments], w.root, w.env | (env or {}), timeout=240)

        w.project("A").solution("All", "A")
        for command in (["new", "tool-manifest"], ["tool", "install", "Notaro.Cli", "--version", harness.VERSION], ["tool", "restore"]):
            r = dotnet(*command, env=installing)
            expect(r.returncode, 0, " ".join(command), r.stdout + r.stderr)
        w.commit()
        r = dotnet("notaro", "--version")
        expect((r.returncode, r.stdout.strip()), (0, harness.VERSION), "version", r.stdout + r.stderr)

        odd = ["two words", "a&b", "a|b", "x^y", "%PATH%", 'q"q', "é", ""]
        r = dotnet("notaro", "run", "--quiet", "--", sys.executable, "-c", "import sys; print(ascii(sys.argv[1:]))", *odd)
        expect((r.returncode, ascii(odd) in r.stdout), (0, True), "arguments arrive unchanged", r.stdout + r.stderr)

        command = w.test_command("All.slnx")
        r = dotnet("notaro", "run", "--", *command)
        expect((r.returncode, w.executed()), (0, {f"A@{w.framework}": 2}), "the tool runs the tests", r.stdout + r.stderr)
        r = w.notaro("run", "--", *command)
        expect((r.exit_code, r.executed, r.report["validation"]["execution"]), (0, {}, "reused"), "the executable reuses the evidence of the tool", r)
        r = dotnet("notaro", "verify", "--", *command)
        expect((r.returncode, w.executed()), (0, {}), "the tool verifies it", r.stdout + r.stderr)

        # Documented: .NET gives a global tool a batch file on Windows, which changes some arguments, and a link elsewhere.
        folder = w.base / "global"
        r = dotnet("tool", "install", "Notaro.Cli", "--version", harness.VERSION, "--tool-path", folder, env=installing)
        command = folder / ("notaro.cmd" if system.WINDOWS else "notaro")
        expect((r.returncode, command.exists()), (0, True), "installed outside a repository", r.stdout + r.stderr)
        expect(run([command, "--version"], w.root, w.env).stdout.strip(), harness.VERSION, "started outside a repository")
    finally:
        w.close()


@generic("installation-and-tooling")
def action_uses_the_same_installer(tools):
    text = (REPOSITORY / "actions/setup/action.yml").read_text()
    shell, script, command = ("pwsh", "install.ps1", ["pwsh", "-NoProfile", "-Command"]) if system.WINDOWS else ("bash", "features/notaro/install.sh", ["bash", "-eo", "pipefail", "-c"])
    step = re.search(rf"      shell: {shell}\n(?:.*\n)*?      run: \|\n((?: {{8}}.*\n?)+)", text)[1]
    expect(script in step, True, "the same installer")
    with Shell(tools) as w:
        path = w.base / "path"
        env = w.env | {"VERSION": harness.VERSION, "SHA256": "", "DOWNLOAD_URL": tools.feed.resolve().as_uri(), "INSTALL_DIRECTORY": str(w.base / "bin"), "GITHUB_PATH": str(path), "GITHUB_ACTION_PATH": str(REPOSITORY / "actions/setup")}
        r = run([*command, step], w.root, env)
        expect((r.returncode, path.read_text().strip()), (0, str(w.base / "bin")), "on the path of later steps", r.stdout + r.stderr)
        expect(run([w.base / "bin" / EXECUTABLE, "--version"], w.root).stdout.strip(), harness.VERSION, "installed")
        expect(w.git("status", "--porcelain"), "", "the checkout is untouched")
