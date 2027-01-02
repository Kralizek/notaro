"""Runs real commands in throwaway workspaces and reads what they left behind. Used by every regression scenario."""
import json, os, pathlib, re, shutil, subprocess, sys, tempfile, threading
import xml.etree.ElementTree as ET

import artifacts as release_files
import system
from system import BASH, EXECUTABLE, RUNTIME, remove

REPOSITORY = pathlib.Path(__file__).resolve().parent.parent
SDKS = ("10.0.405", "11.0.101")
WITHOUT_SERVER = {"DOTNET_CLI_USE_MSBUILD_SERVER": "0"}  # For builds that variables influence: workers of the MSBuild server can keep old ones.
PLATFORMS = ("vstest", "mtp")
VERSION = "0.0.0-regression"  # Replaced by the version of given artifacts.

FRAMEWORKS = {
    ("xunit", "vstest"): '<PackageReference Include="Microsoft.NET.Test.Sdk" Version="18.13.0" /><PackageReference Include="xunit" Version="2.9.3" /><PackageReference Include="xunit.runner.visualstudio" Version="4.0.2" />',
    ("mstest", "vstest"): '<PackageReference Include="Microsoft.NET.Test.Sdk" Version="18.13.0" /><PackageReference Include="MSTest.TestFramework" Version="4.5.3" /><PackageReference Include="MSTest.TestAdapter" Version="4.5.3" />',
    ("nunit", "vstest"): '<PackageReference Include="Microsoft.NET.Test.Sdk" Version="18.13.0" /><PackageReference Include="NUnit" Version="5.1.0" /><PackageReference Include="NUnit3TestAdapter" Version="6.4.0" />',
    ("xunit", "mtp"): '<PackageReference Include="xunit.v3.mtp-v2" Version="4.0.4" />',
    ("mstest", "mtp"): '<PackageReference Include="MSTest.TestFramework" Version="4.5.3" /><PackageReference Include="MSTest.TestAdapter" Version="4.5.3" />',
    ("nunit", "mtp"): '<PackageReference Include="NUnit" Version="5.1.0" /><PackageReference Include="NUnit3TestAdapter" Version="6.4.0" />',
}
RUNNERS = {"mstest": "<EnableMSTestRunner>true</EnableMSTestRunner>", "nunit": "<EnableNUnitRunner>true</EnableNUnitRunner>", "xunit": ""}
TESTS = {
    "xunit": "public class {n}Tests {{ [Xunit.Fact] public void One() => Probe.Run(\"One\"); [Xunit.Fact] public void Two() => Probe.Run(\"Two\"); {extra} }}",
    "mstest": "using Microsoft.VisualStudio.TestTools.UnitTesting; [assembly: DoNotParallelize] [TestClass] public class {n}Tests {{ [TestMethod] public void One() => Probe.Run(\"One\"); [TestMethod] public void Two() => Probe.Run(\"Two\"); {extra} }}",
    "nunit": "public class {n}Tests {{ [NUnit.Framework.Test] public void One() => Probe.Run(\"One\"); [NUnit.Framework.Test] public void Two() => Probe.Run(\"Two\"); {extra} }}",
}
SKIPPED = {"xunit": '[Xunit.Fact(Skip = "deliberate")] public void Skipped() { }', "mstest": '[TestMethod, Ignore("deliberate")] public void Skipped() { }', "nunit": '[NUnit.Framework.Test, NUnit.Framework.Ignore("deliberate")] public void Skipped() { }'}

# Every executed test leaves a file of its own: the objective proof that it ran. No test report is trusted for that.
PROBE = """using System; using System.IO; using System.Reflection;
internal static class Probe {
  public static void Run(string test) {
    var assembly = Assembly.GetExecutingAssembly(); string name = assembly.GetName().Name!;
    string framework = assembly.GetCustomAttribute<System.Runtime.Versioning.TargetFrameworkAttribute>()!.FrameworkName;
    string folder = Path.Combine(Environment.GetEnvironmentVariable("PROBE")!, name + "@net" + framework[(framework.LastIndexOf('v') + 1)..]);
    Directory.CreateDirectory(folder); File.WriteAllText(Path.Combine(folder, test + "-" + Guid.NewGuid().ToString("N")), Shared.Value);
    switch (Environment.GetEnvironmentVariable("PROBE_" + name.ToUpperInvariant())) {
      case "fail": throw new Exception("deliberate failure");
      case "crash": Environment.FailFast("deliberate crash"); break;
      case "exit0": Environment.Exit(0); break;
      case "kill": System.Diagnostics.Process.GetCurrentProcess().Kill(); System.Threading.Thread.Sleep(30000); break;
      case "nested": Nested(Environment.ProcessPath!); break;
      case "nested-only": Nested(Environment.ProcessPath!); Environment.Exit(0); break;
      case "hang": System.Threading.Thread.Sleep(30000); break;
      case "edit": File.AppendAllText(Path.Combine(Environment.GetEnvironmentVariable("PROBE_ROOT")!, "Lib", "Shared.cs"), "// edited\\n"); break; } }
  // Another run of this very module, which succeeds, in the way that a test of a test tool would start one.
  static void Nested(string module) {
    if (Environment.GetEnvironmentVariable("NOTARO_MTP_RESULT") is not null) throw new Exception("the tests can see where the result belongs");
    foreach (string option in new[] { "--no-banner", "--report-trx" }) {
      var start = new System.Diagnostics.ProcessStartInfo(module) { RedirectStandardOutput = true }; start.ArgumentList.Add(option);
      foreach (string variable in new System.Collections.Generic.List<string>(start.Environment.Keys)) if (variable.StartsWith("PROBE_") || variable.StartsWith("TESTINGPLATFORM_")) start.Environment.Remove(variable);
      using var process = System.Diagnostics.Process.Start(start)!; process.StandardOutput.ReadToEnd(); process.WaitForExit();
      if (process.ExitCode != 0) throw new Exception("the nested run failed: " + process.ExitCode); } } }
"""


def run(command, cwd, env=None, timeout=240, check=False):
    result = subprocess.run([str(c) for c in command], cwd=cwd, env=env, capture_output=True, text=True, timeout=timeout, stdin=subprocess.DEVNULL)
    if check and result.returncode:
        raise RuntimeError(f"{command} exited {result.returncode}\n{result.stdout}{result.stderr}")
    return result


class Tools:
    """The artifacts of a release, installed the way a user gets them."""

    def __init__(self, folder, artifacts=None):
        global VERSION
        self.provenance, self.strict = None, bool(artifacts)
        self.folder = pathlib.Path(folder)
        self.feed, self.cache, self.notaro = pathlib.Path(artifacts or self.folder / "artifacts").resolve(), self.folder / "packages", self.folder / "bin" / EXECUTABLE
        if artifacts:
            (archive,) = self.feed.glob(f"notaro-*-{RUNTIME}.tar.gz")
            VERSION = archive.name[len("notaro-"):-len(f"-{RUNTIME}.tar.gz")]
            self.provenance = self.check()

    @property
    def shared_cache(self):
        return os.environ.get("NUGET_PACKAGES") or str(pathlib.Path.home() / ".nuget/packages")

    @property
    def archive(self):
        return self.feed / f"notaro-{VERSION}-{RUNTIME}.tar.gz"

    def prepare(self):
        if not self.archive.exists():
            run([BASH, ".github/workflows/scripts/package.sh", VERSION, self.feed], REPOSITORY, check=True, timeout=600)
        self.provenance = self.check()
        self.notaro.parent.mkdir(parents=True, exist_ok=True)
        system.extract(self.archive, EXECUTABLE, self.notaro.parent)
        return self

    def prepare_services(self):
        """What the TypeScript service needs, so that its start is quick and needs no network."""
        run(["deno", "cache", "--no-lock", PROVIDERS / "service.ts"], REPOSITORY, os.environ | {"DENO_DIR": str(self.folder / "deno")}, check=True)

    def check(self):
        """Files of another source must not be tested as if they were of this one."""
        return release_files.verify(self.feed, release_files.source()["commit"] if self.strict else None)


class Result:
    def __init__(self, exit_code, output, executed, report=None):
        self.exit_code, self.output, self.executed, self.report = exit_code, output, executed, report

    def __repr__(self):
        return f"exit {self.exit_code}, executed {self.executed}\n{self.output[-3000:]}" + (f"\n{json.dumps(self.report, indent=1)[:4000]}" if self.report else "")


class Workspace:
    """A Git repository with test projects, and private folders for evidence, markers and packages."""

    def __init__(self, tools, sdk, platform, hook=True, origin=None):
        self.tools, self.sdk, self.platform = tools, sdk, platform
        self.base = pathlib.Path(tempfile.mkdtemp(prefix="notaro-regression-"))
        self.root, self.markers = self.base / "repository", self.base / "markers"
        self.markers.mkdir()
        self.framework = f"net{sdk.split('.')[0]}.0"
        self.env = system.environment({k: v for k, v in os.environ.items() if not k.startswith(("NOTARO_", "PROBE", "MSBUILD", "GIT_"))})
        self.env |= {"PROBE": str(self.markers), "PROBE_ROOT": str(self.root), "XDG_DATA_HOME": str(self.base / "data"), "NUGET_PACKAGES": str(tools.cache),
                     "DOTNET_CLI_TELEMETRY_OPTOUT": "1", "DOTNET_NOLOGO": "1", "GIT_CONFIG_GLOBAL": str(self.base / "gitconfig"), "GIT_CONFIG_NOSYSTEM": "1"}
        (self.base / "data").mkdir()
        (self.base / "gitconfig").write_text("[user]\n name = Regression\n email = regression@example.invalid\n[init]\n defaultBranch = main\n[core]\n autocrlf = false\n")
        # It only saves downloads. NuGet refuses a folder that does not exist, as on a machine that has never built anything.
        shared = f'<fallbackPackageFolders><add key="shared" value="{tools.shared_cache}" /></fallbackPackageFolders>' if os.path.isdir(tools.shared_cache) else ""
        # Outside the repository, because it differs between machines.
        (self.base / "nuget.config").write_text(f'<configuration><packageSources><clear /><add key="local" value="{tools.feed}" /><add key="nuget.org" value="https://api.nuget.org/v3/index.json" /></packageSources>'
                   f"{shared}</configuration>")
        if origin:
            run(["git", "clone", "-q", origin, self.root], self.base, self.env, check=True)
        else:
            self.create(hook)

    def create(self, hook):
        self.root.mkdir()
        self.write("global.json", json.dumps({"sdk": {"version": self.sdk}} | ({"test": {"runner": "Microsoft.Testing.Platform"}} if self.platform == "mtp" else {})))
        self.write(".gitignore", "bin/\nobj/\nTestResults/\n")
        self.write("Lib/Lib.csproj", '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>netstandard2.0</TargetFramework></PropertyGroup></Project>')
        self.write("Lib/Shared.cs", 'public static class Shared { public const string Text = "old"; public static string Value => Text; }\n')
        if hook:
            self.hook()
        run(["git", "init", "-q"], self.root, self.env, check=True)

    def write(self, path, text):
        target = self.root / path
        target.parent.mkdir(parents=True, exist_ok=True)
        target.write_text(text, newline="\n")

    def hook(self):
        self.write("Directory.Solution.targets", f'<Project>\n  <Import Project="Sdk.targets" Sdk="Notaro.Build" Version="{VERSION}" />\n</Project>\n')

    def project(self, name, framework="xunit", properties="", frameworks=None, notaro=True, skipped=False, empty=False):
        target = f"<TargetFrameworks>{';'.join(frameworks)}</TargetFrameworks><RollForward>Major</RollForward>" if frameworks else f"<TargetFramework>{self.framework}</TargetFramework>"
        mtp = "<OutputType>Exe</OutputType>" + RUNNERS[framework] if self.platform == "mtp" else ""
        package = f'<PackageReference Include="Notaro.{"MTP" if self.platform == "mtp" else "VSTest"}" Version="{VERSION}" />' if notaro else ""
        self.write(f"{name}/{name}.csproj", f'<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup>{target}{mtp}<Nullable>enable</Nullable>{properties}</PropertyGroup><ItemGroup>{FRAMEWORKS[framework, self.platform]}{package}<ProjectReference Include="../Lib/Lib.csproj" /></ItemGroup></Project>')
        self.write(f"{name}/Probe.cs", PROBE)
        self.write(f"{name}/Tests.cs", "public class Nothing { }" if empty else TESTS[framework].format(n=name, extra=SKIPPED[framework] if skipped else ""))
        return self

    def solution(self, name, *projects):
        self.write(f"{name}.slnx", "<Solution>" + "".join(f'<Project Path="{p}/{p}.csproj" />' for p in projects) + "</Solution>")
        return self

    def commit(self, message="change"):
        run(["git", "add", "-A"], self.root, self.env, check=True)
        run(["git", "commit", "-qm", message, "--allow-empty"], self.root, self.env, check=True)
        return self

    def test_command(self, target, *options):
        if target is None:
            return ["dotnet", "test", *options]
        return ["dotnet", "test", *(["--solution" if target.endswith((".slnx", ".slnf")) else "--project"] if self.platform == "mtp" else []), target, *options]

    def executed(self):
        """Tests per project and target framework since the last call."""
        found = {d.name: len(list(d.iterdir())) for d in sorted(self.markers.iterdir())}
        for d in self.markers.iterdir():
            remove(d)
        return found

    def test(self, target, *options, env=None, cwd=None, tty=False, timeout=240):
        command = self.test_command(target, *options)
        if tty:
            code, output = terminal(command, cwd or self.root, self.env | (env or {}), timeout)
        else:
            r = run(command, cwd or self.root, self.env | (env or {}), timeout)
            code, output = r.returncode, r.stdout + r.stderr
        return Result(code, output, self.executed())

    def notaro(self, *arguments, env=None, cwd=None, timeout=240):
        verb, *rest = [str(a) for a in arguments]
        r = run([self.tools.notaro, verb, "--format", "json", *rest], cwd or self.root, self.env | (env or {}), timeout)
        try:
            report = json.loads(r.stdout)
        except ValueError:
            report = None
        return Result(r.returncode, r.stdout + r.stderr if report is None else r.stderr, self.executed(), report)

    def wrapped(self, target, *options, notaro=(), **kwargs):
        return self.notaro("run", *notaro, "--", *self.test_command(target, *options), **kwargs)

    def text(self, target, *options, notaro=(), **kwargs):
        """Like wrapped, with the report that people read."""
        r = run([self.tools.notaro, "run", *notaro, "--", *self.test_command(target, *options)], self.root, self.env | kwargs.get("env", {}), 240)
        return Result(r.returncode, r.stdout + r.stderr, self.executed())

    def evidence(self):
        """The current records of the local store, by validation."""
        records = {}

        def visit(value):
            if isinstance(value, dict):
                if value.get("kind") in ("attestation", "composite") and "fingerprint" in value:
                    records.setdefault(value["validation"], []).append(value)
                else:
                    for child in value.values():
                        visit(child)

        for path in (self.root / ".git").rglob("*.json"):
            visit(json.loads(path.read_text()))
        return records

    def leaves(self):
        """Names of the projects that have evidence now, with one entry per record."""
        return sorted(f"{pathlib.PurePath(v.split(';')[0]).stem}[{re.search(r'framework=([^;]*)', v)[1]}]" for v, r in self.evidence().items() for _ in r if ";framework=" in v)

    def compositions(self):
        return sum(r["kind"] == "composite" for v in self.evidence().values() for r in v)

    def close(self):
        remove(self.base)


PROVIDERS = pathlib.Path(__file__).resolve().parent / "providers"
CHILD = [sys.executable, str(PROVIDERS / "child.py")]


class Shell:
    """A small repository without .NET projects. Its wrapped command is child.py."""

    def __init__(self, tools, base=None, origin=None):
        self.tools, self.owned = tools, base is None
        self.base = pathlib.Path(base or tempfile.mkdtemp(prefix="notaro-regression-")).resolve()
        self.root, self.markers = self.base / "repository", self.base / "markers"
        self.base.mkdir(exist_ok=True); self.markers.mkdir(); (self.base / "data").mkdir()
        self.env = system.environment({k: v for k, v in os.environ.items() if not k.startswith(("NOTARO_", "PROBE", "GIT_"))})
        self.env |= {"PROBE": str(self.markers), "DENO_DIR": str(tools.folder / "deno"), "XDG_DATA_HOME": str(self.base / "data"), "LOCALAPPDATA": str(self.base / "data"), "GIT_CONFIG_GLOBAL": str(self.base / "gitconfig"), "GIT_CONFIG_NOSYSTEM": "1"}
        (self.base / "gitconfig").write_text("[user]\n name = Regression\n email = regression@example.invalid\n[init]\n defaultBranch = main\n[core]\n autocrlf = false\n[protocol \"file\"]\n allow = always\n")
        if origin:
            run(["git", "clone", "-q", origin, self.root], self.base, self.env, check=True)
        else:
            self.root.mkdir()
            self.git("init", "-q")
            self.write("source.txt", "one\n")
            self.write(".gitignore", "ignored/\n")
            self.commit()

    def __enter__(self):
        return self

    def __exit__(self, *_):
        if self.owned:
            remove(self.base)

    def clone(self, name, origin=None):
        """Somebody else's machine: an own clone, home folder and local store."""
        return Shell(self.tools, self.base / name, origin or self.base / "origin.git")

    def share(self):
        """Creates the remote that clones use."""
        run(["git", "clone", "-q", "--bare", self.root, self.base / "origin.git"], self.base, self.env, check=True)
        self.git("remote", "add", "origin", self.base / "origin.git")
        return self

    def git(self, *arguments, cwd=None, check=True):
        return run(["git", *arguments], cwd or self.root, self.env, check=check).stdout.strip()

    def write(self, path, text):
        target = self.root / path
        target.parent.mkdir(parents=True, exist_ok=True)
        target.write_text(text, newline="\n")

    def commit(self, message="change"):
        self.git("add", "-A")
        self.git("commit", "-qm", message, "--allow-empty")

    def configure(self, path="notaro.yaml", **settings):
        """JSON is YAML."""
        self.write(path, json.dumps({"version": 1, "root": True, "inputs": {"source": {"kind": "git"}}, "store": {"kind": "git"}} | settings))

    def executed(self):
        folder = self.markers / "child"
        count = len(list(folder.iterdir())) if folder.exists() else 0
        shutil.rmtree(folder, ignore_errors=True)
        return count

    def start(self, verb, *options, child=("exit", "0"), command=None, cwd=None, env=None):
        after = [] if verb in ("refresh", "publish") else ["--", *(command or [*CHILD, *child])]
        return subprocess.Popen([str(a) for a in [self.tools.notaro, verb, "--format", "json", *options, *after]], cwd=cwd or self.root, env=self.env | (env or {}), stdin=subprocess.DEVNULL, stdout=subprocess.PIPE, stderr=subprocess.PIPE, text=True, **system.GROUP)

    def finish(self, process, timeout=120):
        out, error = process.communicate(timeout=timeout)
        try:
            return Result(process.returncode, error, self.executed(), json.loads(out))
        except ValueError:
            return Result(process.returncode, out + error, self.executed())

    def notaro(self, verb, *options, **kwargs):
        return self.finish(self.start(verb, *options, **kwargs))

    def envelopes(self):
        return sorted((self.root / ".git/notaro").glob("*/records/*/*.json"))


class Unit:
    """Repository tests that demonstrate a scenario by name. Each suite runs once per runtime."""

    lock, outcomes, messages = threading.Lock(), {}, {}

    @classmethod
    def of(cls, suite, framework):
        with cls.lock:
            if (suite, framework) not in cls.outcomes:
                with tempfile.TemporaryDirectory() as folder:
                    r = run(["dotnet", "test", f"tests/{suite}", "-c", "Release", "-f", framework, "--logger", "trx;LogFileName=r.trx", "--results-directory", folder], REPOSITORY, timeout=900)
                    try:
                        tests = ET.parse(pathlib.Path(folder) / "r.trx").getroot().iter("{http://microsoft.com/schemas/VisualStudio/TeamTest/2010}UnitTestResult")
                    except OSError:
                        raise RuntimeError(r.stdout + r.stderr)
                    outcomes = {}
                    for t in tests:
                        name = re.split(r"[(]", t.get("testName"))[0].split(".")[-1]
                        outcomes.setdefault(name, []).append(t.get("outcome"))
                        # Without it, a failure that does not repeat could not be explained.
                        if error := "\n".join(m.text or "" for m in t.iter("{http://microsoft.com/schemas/VisualStudio/TeamTest/2010}Message")).strip():
                            cls.messages[suite, framework, name] = f"{t.get('testName')} after {t.get('duration')}\n{error}"
                    cls.outcomes[suite, framework] = outcomes
            return cls.outcomes[suite, framework]


def terminal(command, cwd, env, timeout):
    """Runs a command in a real terminal and returns what appeared on it."""
    code, output = system.terminal(command, cwd, env, timeout)
    return code, re.sub(r"\x1b\[[0-9;?]*[A-Za-z]|\x1b\].*?(\x07|\x1b\\)", "", output)
