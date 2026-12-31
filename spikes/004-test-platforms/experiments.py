#!/usr/bin/env python3
"""Runs the spike's experiment matrix for one platform/SDK/group and records observations.

    experiments.py vstest|mtp SDK_VERSION reuse|edges|topology|standalone|failures|local|terminal|exitcodes

A check passes when the observation matches what the report claims, including claimed limitations.
Execution is judged by marker files the tests write, never by exit status alone.
"""
import json, os, re, shlex, shutil, signal, subprocess, sys, time
from pathlib import Path

PLATFORM, SDK, GROUP = sys.argv[1:4]
HERE = Path(__file__).resolve().parent
MTP = PLATFORM == "mtp"
WS = Path(subprocess.run(["bash", HERE / "prepare.sh", PLATFORM, SDK, GROUP], check=True, capture_output=True, text=True).stdout.strip())
TOOL = ["dotnet", str(HERE / "src/Coordinator/bin/Release/net10.0/notaro-spike.dll")]
MARKERS, STATE = WS / "markers", WS / "state"
MAJOR = int(SDK.split(".")[0])
OLD, NEW, TFM = f"net{MAJOR-1}.0", f"net{MAJOR}.0", "net10.0"
ALL = {f"Alpha@{TFM}", f"Beta@{TFM}", f"Gamma@{TFM}", f"OptOut@{TFM}", f"Multi@{OLD}", f"Multi@{NEW}"} | ({f"Delta@{TFM}"} if MTP else set())
OPT = {f"OptOut@{TFM}"}
# SDK 11 needs the complete module list before it can reuse anything on MTP; the hook cannot provide it everywhere.
REUSE_BLIND = not (MTP and MAJOR >= 11)
SALT = os.environ["MSBUILDNODEHANDSHAKESALT"] = f"{PLATFORM}-{SDK}-{GROUP}"
results, log = [], []


def sln(name): return ["--solution", name] if MTP else [name]
def proj(name, p=None): return (["--project"] if MTP else []) + [f"{name}/{p or name}.csproj" if p is None else p]


def clean(text): return text.replace(str(WS), "$WS").replace(str(HERE), "$SPIKE").replace(str(Path.home()), "~")


def in_terminal(command, env, cwd):
    """Runs in a real terminal (tmux) and returns what is on screen and in the scrollback at the end, not the raw bytes."""
    script, status, name = WS / "terminal.sh", WS / "terminal.exit", f"notaro-spike-{os.getpid()}-{time.monotonic_ns()}"
    status.unlink(missing_ok=True)
    exports = "".join(f"export {k}={shlex.quote(v)}\n" for k, v in env.items() if k not in ("TERM", "TMUX") and re.fullmatch(r"\w+", k))
    script.write_text(f"{exports}cd {shlex.quote(str(cwd))}\n{shlex.join(command)}\necho $? > {status}.tmp; mv {status}.tmp {status}; sleep 60\n")
    tmux = lambda *a: subprocess.run(["tmux", "-L", name, "-f", "/dev/null", *a], capture_output=True, text=True)
    started = tmux("set-option", "-g", "default-terminal", "xterm-256color", ";", "new-session", "-d", "-x", "200", "-y", "60", f"bash {script}")
    if started.returncode or tmux("has-session").returncode: raise RuntimeError(f"terminal did not start: {started.stderr}")
    deadline = time.time() + 100
    while not status.exists() and time.time() < deadline: time.sleep(.2)
    time.sleep(.3)
    screen = "\n".join(l.rstrip() for l in tmux("capture-pane", "-p", "-J", "-S", "-").stdout.splitlines()).rstrip()
    if not status.exists(): screen += "\n[runner: timed out]\n" + subprocess.run(["ps", "-eo", "pid,ppid,etimes,args"], capture_output=True, text=True).stdout
    tmux("kill-server")
    script.unlink()  # holds a copy of the environment
    return (int(status.read_text()) if status.exists() else -1), screen


class Run:
    def __init__(self, cmd, state=None, force=False, env=None, standalone=False, cancel_on=None, on_marker=lambda p: os.killpg(p.pid, signal.SIGINT), cwd=None, tty=False):
        shutil.rmtree(MARKERS, ignore_errors=True); MARKERS.mkdir()
        for d in ("journal", "observed"): shutil.rmtree(STATE / d, ignore_errors=True)
        summary = WS / "summary.json"; summary.unlink(missing_ok=True)
        e = {**{k: v for k, v in os.environ.items() if k != "NOTARO_SPIKE_ENDPOINT"}, "FIXTURE_MARKERS": str(MARKERS), **(env or {})}
        # Real SDK defaults: nodes are reused, and SDK 11 builds in the MSBuild server. The salt gives each group its own nodes.
        e["MSBUILDNODEHANDSHAKESALT"] = SALT
        full = cmd if standalone else TOOL + ["run", "--state", str(state or STATE), "--summary", str(summary)] + (["--force"] if force else []) + ["--"] + cmd
        self.cmd = ("[interactive terminal] " if tty else "") + (f"cd {cwd} && " if cwd else "") + clean(" ".join([*(f"{k}={v}" for k, v in (env or {}).items()), *(["notaro-spike run" + (" --force" if force else "") + " --"] if not standalone else []), *cmd]))
        if tty: self.exit, self.out = in_terminal(full, e, WS / (cwd or ""))
        else: self.execute(full, e, WS / (cwd or ""), cancel_on, on_marker)
        self.collect(summary, standalone)

    def execute(self, full, e, cwd, cancel_on, on_marker):
        p = subprocess.Popen(full, cwd=cwd, env=e, stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True, start_new_session=True)
        if cancel_on:
            deadline = time.time() + 90
            while not (MARKERS / cancel_on).exists() and time.time() < deadline and p.poll() is None: time.sleep(.2)
            on_marker(p)
        try: self.out, _ = p.communicate(timeout=100)
        except subprocess.TimeoutExpired:
            os.killpg(p.pid, signal.SIGKILL); self.out, _ = p.communicate(); self.out += "\n[runner: timed out]"
        self.exit = p.returncode

    def collect(self, summary, standalone):
        self.markers = {m.name: len(list(m.iterdir())) for m in MARKERS.iterdir()}
        s = json.loads(summary.read_text()) if summary.exists() else {"parts": [], "composition": {"registered": False, "reason": "no summary"}, "events": []}
        self.summary = s
        # Standalone runs have no parent to summarise them; the stub engine leaves one journal entry per part.
        self.journal = [json.loads(f.read_text()) for f in (STATE / "journal").glob("*.json")]
        self.observed = [json.loads(f.read_text()) for f in (STATE / "observed").glob("*.json")]
        self.hosts = {j["host"] for j in self.journal}
        if standalone: s["parts"] = self.journal
        self.parts = {f"{Path(p['project']).stem}@{p['tfm']}": p for p in s["parts"]}
        self.comp = s["composition"]
        self.declared = {f"{Path(p['project']).stem}@{p['tfm']}": p for p in self.comp.get("parts", [])}

    ran = property(lambda self: set(self.markers))
    def of(self, field): return {k: v.get(field) for k, v in self.parts.items()}


def record(name, run, *checks):
    ok = all(c[1] for c in checks)
    out = re.sub(r"\n{3,}", "\n\n", clean(run.out))
    results.append({"experiment": name, "command": run.cmd, "exit": run.exit, "asExpected": ok, "markers": run.markers,
                    "parts": {k: " ".join(str(v.get(f)) for f in ("reason", "outcome", "evidence")) + f" total={v.get('total')} failed={v.get('failed')} exit={v.get('processExitCode')}" for k, v in run.parts.items()},
                    "composition": run.comp if not run.comp["registered"] else {"registered": True, "scope": run.comp["scope"], "excluded": run.comp["excluded"], "parts": {k: ("started" if v["started"] else "NEVER STARTED") + ("" if v["attest"] else ", opted out") + ("" if v["instrumented"] else ", uninstrumented") for k, v in run.declared.items()}},
                    "checks": {c[0]: c[1] for c in checks}})
    log.append(f"### {name}\n$ {run.cmd}\n{out.strip()}\n[exit {run.exit}] markers={run.markers}\n")
    print(("ok   " if ok else "FAIL ") + name, *("" if ok else [f"\n       failed: {[c[0] for c in checks if not c[1]]} exit={run.exit} markers={run.markers} parts={run.of('outcome')} comp={run.comp.get('reason')}"]), flush=True)
    return run


def verify(state=None):
    p = subprocess.run(TOOL + ["verify", "--state", str(state or STATE)], cwd=WS, capture_output=True, text=True)
    log.append(f"$ notaro-spike verify\n{p.stdout}[exit {p.returncode}]\n")
    return p.returncode, p.stdout


def drop(*names):
    for f in (STATE / "evidence").glob("*.json"):
        if Path(json.loads(f.read_text())["project"]).stem in names: f.unlink()


def stored():
    """Content of the shared stub evidence: {part: file content}."""
    found = [json.loads(f.read_text()) for f in (STATE / "evidence").glob("*.json")]
    return {f"{Path(e['project']).stem}@{e['tfm']}": e for e in found}


def reuse():
    T = ["dotnet", "test"]
    trace = WS / "trace.log"
    cold = record("cold", r := Run(T + sln("All.slnx"), env={"DOTNET_CLI_TEST_TRACEFILE": str(trace)}),
        ("exit 0", r.exit == 0), ("every part executed, two tests each", r.markers == dict.fromkeys(ALL, 2)),
        ("each begun part succeeded with 2 tests", all(p["outcome"] == "succeeded" and p["total"] == 2 for p in r.parts.values()) and set(r.parts) == ALL),
        ("evidence for all but the opted-out part", {k for k, v in r.of("evidence").items() if v == "recorded"} == ALL - OPT),
        ("composition equals the executed set", set(r.declared) == ALL), ("non-test project reported as excluded", r.comp.get("excluded") == ["Lib.csproj [net10.0]"]))
    if MTP:
        text = trace.read_text() if trace.exists() else ""
        sdk = {f"{Path(a).stem}@{b}" for a, b in re.findall(r"ProjectFullPath: (\S+)\s+IsTestingPlatformApplication: True\s+TargetFramework: (\S+)", text)}
        record("SDK module list equals manifest", cold, ("trace list == declared parts", sdk == set(cold.declared)))
    ids = {k: p["id"] for k, p in cold.parts.items()}
    record("warm", r := Run(T + sln("All.slnx")), ("exit 0", r.exit == 0), ("only the opted-out project executed", r.ran == OPT),
        ("others reused", {k for k, v in r.of("outcome").items() if v == "reused"} == ALL - OPT), ("evidence untouched by reuse", all(v == "none" for v in r.of("evidence").values())),
        ("composition still complete", set(r.declared) == ALL))
    rc, out = verify()
    record("verify (opted-out part present)", r, ("verify misses because of the disabled part only", rc == 1 and out.count("disabled") == 1 and "missing" not in out))
    drop("Beta")
    record("mixed", r := Run(T + sln("All.slnx")), ("exit 0", r.exit == 0), ("only miss + opted-out executed", r.ran == OPT | {f"Beta@{TFM}"}))
    record("force", r := Run(T + sln("All.slnx"), force=True), ("exit 0", r.exit == 0), ("everything executed", r.ran == ALL), ("identities unchanged", {k: p["id"] for k, p in r.parts.items()} == ids))
    drop("Gamma")
    record("fresh failure", r := Run(T + sln("All.slnx"), env={"FIXTURE_GAMMA": "fail"}), ("outer command failed", r.exit != 0),
        ("Gamma definitively failed, no evidence", (r.of("outcome").get(f"Gamma@{TFM}"), r.of("evidence").get(f"Gamma@{TFM}")) == ("failed", "none")),
        ("others still reused", r.ran == OPT | {f"Gamma@{TFM}"}), ("composition registered despite failure", set(r.declared) == ALL))
    record("forced failure invalidates only its own evidence", r := Run(T + sln("All.slnx"), force=True, env={"FIXTURE_BETA": "fail"}), ("outer command failed", r.exit != 0),
        ("only Beta invalidated", {k for k, v in r.of("evidence").items() if v == "invalidated"} == {f"Beta@{TFM}"}))
    repeat_and_modes(T, ids)


def edges():
    T = ["dotnet", "test"]
    first = Run(T + sln("Pair.slnx"))
    ids = {k: p["id"] for k, p in first.parts.items()}
    record("every part reused", r := Run(T + sln("Pair.slnx")), ("nothing executed", not r.ran), ("exit 0", r.exit == 0), ("both reused", set(r.of("outcome").values()) == {"reused"} and len(r.parts) == 2),
        *([(("SDK 11 summary: Passed!, total 0", "Passed!" in r.out) if MAJOR >= 11 else ("SDK 10 summary: Zero tests ran", "Zero tests ran" in r.out))] if MTP else []))
    before = stored()
    for mode in ("crash", "exit0"):
        record(f"{mode} during a test", r := Run(T + proj("Alpha"), force=True, env={"FIXTURE_ALPHA": mode}), ("outer command failed", r.exit != 0),
            ("not a definitive outcome", r.of("outcome").get(f"Alpha@{TFM}") in ("aborted", "incomplete", "operational-error")), ("existing evidence untouched", stored() == before))
    record("cancellation (SIGINT to the process group)", r := Run(T + proj("Alpha"), force=True, env={"FIXTURE_ALPHA": "hang"}, cancel_on=f"Alpha@{TFM}"),
        ("test had started", f"Alpha@{TFM}" in r.ran), ("outer command failed", r.exit != 0), ("not a definitive outcome", r.of("outcome").get(f"Alpha@{TFM}") in ("aborted", "incomplete", "operational-error")),
        ("existing evidence untouched", stored() == before))
    record("zero tests", r := Run(T + proj("Empty")), ("no evidence", r.of("evidence") == {f"Empty@{TFM}": "none"}), ("exit " + ("8" if MTP else "0"), r.exit == (8 if MTP else 0)))
    flt = ["--filter-method", "*One"] if MTP else ["--filter", "FullyQualifiedName~One"]
    record("filter bypasses existing evidence", r := Run(T + proj("Alpha") + flt), ("exit 0", r.exit == 0), ("one test executed", r.markers == {f"Alpha@{TFM}": 1}),
        ("treated as partial, no evidence", r.of("evidence") == {f"Alpha@{TFM}": "none"} and r.parts[f"Alpha@{TFM}"]["partial"]), ("no composition", not r.comp["registered"]))
    none = ["--filter-method", "*None"] if MTP else ["--filter", "FullyQualifiedName~None"]
    control = Run(T + proj("Alpha") + none, standalone=True)
    record("filter matching nothing, evidence present", r := Run(T + proj("Alpha") + none), ("same exit code as without Notaro", r.exit == control.exit), ("no evidence", r.of("evidence") == {f"Alpha@{TFM}": "none"}))
    control = Run(T + sln("WithEmpty.slnx"), standalone=True)
    record("reused part next to a genuinely empty project", r := Run(T + sln("WithEmpty.slnx")), (f"same exit code as without Notaro ({control.exit})", r.exit == control.exit), ("Alpha reused", f"Alpha@{TFM}" not in r.ran), ("no evidence for the empty project", r.of("evidence").get(f"Empty@{TFM}") == "none"))
    if not MTP:
        (WS / "plain.runsettings").write_text("<RunSettings><RunConfiguration><MaxCpuCount>1</MaxCpuCount></RunConfiguration></RunSettings>")
        (WS / "filter.runsettings").write_text("<RunSettings><RunConfiguration><TestCaseFilter>FullyQualifiedName~One</TestCaseFilter></RunConfiguration></RunSettings>")
        record("test assembly passed directly", r := Run(T + [f"Alpha/bin/Debug/{TFM}/Alpha.dll"]), ("executed despite evidence", r.markers == {f"Alpha@{TFM}": 2}), ("no participation", not r.summary["events"]))
        record("runsettings changes identity", r := Run(T + proj("Alpha") + ["--settings", "plain.runsettings"]), ("miss, executed", r.markers == {f"Alpha@{TFM}": 2}), ("different identity", r.parts[f"Alpha@{TFM}"]["id"] != ids[f"Alpha@{TFM}"]))
        record("runsettings filter is partial", r := Run(T + proj("Alpha") + ["--settings", "filter.runsettings"]), ("one test executed", r.markers == {f"Alpha@{TFM}": 1}), ("no evidence", r.of("evidence") == {f"Alpha@{TFM}": "none"}))
        trx = lambda: list(WS.glob("Alpha/TestResults/*.trx"))
        record("trx on execution", r := Run(T + proj("Alpha") + ["--logger", "trx"], force=True), ("trx written, user logger preserved", len(trx()) == 1), ("Notaro logger still reported", r.of("total") == {f"Alpha@{TFM}": 2}))
        shutil.rmtree(WS / "Alpha/TestResults")
        record("trx on reuse (limitation)", r := Run(T + proj("Alpha") + ["--logger", "trx"]), ("reused", not r.ran), ("exit 0", r.exit == 0), ("no trx produced", not trx()))
        tl = ["--tl:on", "-p:VsTestUseMSBuildOutput=true"]
        drop("Alpha")
        record("VSTestTask2 path (terminal logger): execute", r := Run(T + proj("Alpha") + tl), ("executed", r.markers == {f"Alpha@{TFM}": 2}), ("terminal logger test summary shown", "Test summary: total: 2" in r.out), ("outcome observed", r.of("outcome") == {f"Alpha@{TFM}": "succeeded"}))
        record("VSTestTask2 path (terminal logger): reuse", r := Run(T + proj("Alpha") + tl), ("not executed", not r.ran), ("exit 0", r.exit == 0))
        for name, prop, dll, needle in (("candidate B: VSTestConsolePath", "VSTestConsolePath", "ConsoleStub/bin/Release/net10.0/ConsoleStub.dll", "PROBE-CONSOLE"), ("candidate C: VSTestTaskAssemblyFile", "VSTestTaskAssemblyFile", "TaskStub/bin/Release/net10.0/TaskStub.dll", "PROBE-TASK VSTestTask ")):
            record(name, r := Run(T + proj("Alpha") + [f"-p:{prop}={HERE}/src/Probes/{dll}"], standalone=True), ("replacement ran", needle in r.out), ("tests did not run", not r.ran), ("exit 0", r.exit == 0))
        record("candidate C under the terminal logger", r := Run(T + proj("Alpha") + tl + [f"-p:VSTestTaskAssemblyFile={HERE}/src/Probes/TaskStub/bin/Release/net10.0/TaskStub.dll"], standalone=True), ("test phase reported as succeeded", "Alpha test" in r.out), ("tests did not run", not r.ran))
    else:
        report = lambda: list(WS.glob("TestResults/Delta*")) + list(WS.glob("Delta/TestResults/Delta*"))
        for f in report(): f.unlink()
        record("artifact on execution", Run(T + proj("Delta")), ("TUnit report written", bool(report())))
        for f in report(): f.unlink()
        record("artifact on reuse (limitation)", r := Run(T + proj("Delta")), ("reused", not r.ran), ("exit 0", r.exit == 0), ("no report produced", not report()))
        record("--minimum-expected-tests disables reuse", r := Run(T + proj("Alpha") + ["--minimum-expected-tests", "1"]), ("executed", r.markers == {f"Alpha@{TFM}": 2}), ("exit 0", r.exit == 0))
        record("candidate: exit 0 inside the module", r := Run(T + proj("Alpha"), force=True, env={"NOTARO_SPIKE_PROBE": "exit0"}), ("SDK rejects it", r.exit != 0), ("tests did not run", not r.ran))
        (WS / "one.rsp").write_text("--filter-method\n*One\n")
        record("response file bypasses reuse", r := Run(T + proj("Alpha") + ["@one.rsp"]), ("one test executed", r.markers == {f"Alpha@{TFM}": 1}), ("no evidence", r.of("evidence") == {f"Alpha@{TFM}": "none"}))
        record("direct executable, xUnit v3", r := Run([f"Alpha/bin/Debug/{TFM}/Alpha"]), ("executed despite evidence", r.markers == {f"Alpha@{TFM}": 2}), ("xUnit's own runner, not MTP: nothing observed", not r.summary["events"]))
        record("direct executable, MSTest", r := Run([f"Beta/bin/Debug/{TFM}/Beta"]), ("executed despite evidence", r.markers == {f"Beta@{TFM}": 2}), ("never asked for a decision", not r.parts), ("in-process observer reported", any(e["type"] == "complete" and e["total"] == 2 for e in r.summary["events"])), ("no composition", not r.comp["registered"]))
        record("--test-modules", r := Run(T + ["--test-modules", f"**/bin/Debug/{TFM}/Alpha.dll"]), ("exit 0", r.exit == 0), ("executed despite evidence", r.ran == {f"Alpha@{TFM}"}), ("never asked for a decision", not r.parts), ("no composition", not r.comp["registered"]))
        record("dotnet run on a test project", r := Run(["dotnet", "run", "--project", "Alpha/Alpha.csproj"]), ("also intercepted: reused", not r.ran and r.exit == 0))
    record("configuration is part of identity", r := Run(T + proj("Alpha") + ["-c", "Release"]), ("miss, executed", r.markers == {f"Alpha@{TFM}": 2}))


def repeat_and_modes(T, ids):
    record("--no-build, reuse", r := Run(T + sln("All.slnx") + ["--no-build"]), ("composition " + ("unavailable" if MTP else "complete"), (not r.comp["registered"]) if MTP else set(r.declared) == ALL), ("Alpha reused" if REUSE_BLIND else "SDK 11: Alpha not reused, modules unknown in advance", (r.of("outcome").get(f"Alpha@{TFM}") == "reused") == REUSE_BLIND))
    record("--no-restore, reuse", r := Run(T + sln("All.slnx") + ["--no-restore"]), ("composition complete", set(r.declared) == ALL), ("Alpha reused", r.of("outcome").get(f"Alpha@{TFM}") == "reused"))
    record("persistent MSBuild nodes", r := Run(T + sln("All.slnx")), ("asked again through the new endpoint", set(r.parts) == ALL))
    record("persistent MSBuild nodes, second invocation", r := Run(T + sln("All.slnx")), ("asked again through the new endpoint", set(r.parts) == ALL), ("only opted-out executed", r.ran == OPT))
    record("standalone (no parent)", r := Run(T + sln("All.slnx"), standalone=True), ("exit 0", r.exit == 0), ("everything executed", r.markers == dict.fromkeys(ALL, 2)), ("no Notaro output", "Notaro:" not in r.out))
    anomalies = []
    for i in range(5):
        r = Run(T + sln("All.slnx") + ["--no-restore"], force=True)
        if not (r.markers == dict.fromkeys(ALL, 2) and set(r.parts) == ALL and set(r.declared) == ALL and all(p["total"] == 2 and "duplicate" not in p for p in r.parts.values())):
            anomalies.append({"repetition": i, "exit": r.exit, "markers": r.markers, "parts": r.of("total"), "composition": r.comp.get("reason")})
    if anomalies: log.append("anomalies: " + json.dumps(anomalies))
    record("parallel projects, 5 repetitions", r, ("no lost or duplicated part or result", not anomalies))


def traversal(r, *names):
    if MTP and MAJOR < 11: return [("unsupported by this SDK's native MTP mode", r.exit != 0 and not r.ran), ("no composition", not r.comp["registered"])]
    expected = {f"{n}@{TFM}" for n in names}
    return [("both executed", r.ran == expected), ("composition lists both", set(r.declared) == expected)]


def topology():
    T = ["dotnet", "test"]
    fresh = lambda n: WS / f"state-{n}"
    record("solution filter", r := Run(T + sln("Filter.slnf"), state=fresh("f")), ("exactly the filtered test project", set(r.declared) == r.ran == {f"Alpha@{TFM}"}), ("Lib excluded", r.comp.get("excluded") == ["Lib.csproj [net10.0]"]))
    record("project excluded from solution build", r := Run(T + sln("Excluded.slnx"), state=fresh("x")), ("composition matches what ran", set(r.declared) == r.ran), ("only Alpha", r.ran == {f"Alpha@{TFM}"}))
    record("explicit project", r := Run(T + proj("Alpha"), state=fresh("p")), ("project scope", r.comp.get("scope") == "project" and set(r.declared) == r.ran == {f"Alpha@{TFM}"}))
    record("verify, fully attested", r, ("verify succeeds without executing", verify(fresh("p"))[0] == 0))
    record("explicit multi-targeted project", r := Run(T + proj("Multi"), state=fresh("m")), ("both TFMs", set(r.declared) == r.ran == {f"Multi@{OLD}", f"Multi@{NEW}"}))
    record("one TFM of a multi-targeted project", r := Run(T + proj("Multi") + ["-f", NEW], state=fresh("m")), ("project evidence reused, exit 0", not r.ran and r.exit == 0), ("scope is that TFM", set(r.declared) == {f"Multi@{NEW}"}))
    record("evidence shared between project and solution runs", r := Run(T + sln("All.slnx"), state=fresh("m")), ("Multi reused in solution", not any(m.startswith("Multi") for m in r.ran)), ("exit 0", r.exit == 0))
    record("all parts opted out, first", r := Run(T + sln("OnlyOptOut.slnx"), state=fresh("o")), ("executed", r.ran == OPT), ("integration participated", set(r.parts) == OPT))
    record("all parts opted out, second", r := Run(T + sln("OnlyOptOut.slnx"), state=fresh("o")), ("executed again", r.ran == OPT), ("verify misses", verify(fresh("o"))[0] == 1), ("composition records the disabled part", [p["attest"] for p in r.declared.values()] == [False]))
    record("uninstrumented test project", r := Run(T + sln("Mixed.slnx"), state=fresh("u")), ("it runs", f"Plain@{TFM}" in r.ran), ("it is visible in the composition", r.declared.get(f"Plain@{TFM}", {}).get("instrumented") is False), ("verify misses", verify(fresh("u"))[0] == 1))
    record("no root hook", r := Run(T + sln("Small.slnx") + ["-p:NoRootHook=true"], state=fresh("n")), ("parts still recorded individually", r.of("evidence").get(f"Alpha@{TFM}") == "recorded"), ("no composition", not r.comp["registered"]))
    record("traversal project", r := Run(T + proj("", "dirs.proj"), state=fresh("t")), *traversal(r, "Alpha", "Beta"))
    record("traversal with an uninstrumented project", r := Run(T + proj("", "mixed/dirs.proj"), state=fresh("t2")), *traversal(r, "Alpha", "Plain"))
    # The Traversal SDK sets IsTraversal only for files named dirs.proj, so the hook does not apply to this one.
    record("HAZARD: unhooked traversal with an uninstrumented project", r := Run(T + proj("", "custom-name.proj"), state=fresh("h")),
        *([("native MTP rejects it", r.exit != 0 and not r.ran and not r.comp["registered"])] if MTP else
          [("Plain executed", f"Plain@{TFM}" in r.ran), ("composition is falsely registered without Plain", r.comp["registered"] and f"Plain@{TFM}" not in r.declared)]))
    broken = WS / "Beta/Broken.cs"; broken.write_text("syntax error")
    record("compile failure in one project", r := Run(T + sln("All.slnx"), state=fresh("b")), ("outer command failed", r.exit != 0), ("Beta never ran", f"Beta@{TFM}" not in r.ran), ("no evidence for Beta", r.of("evidence").get(f"Beta@{TFM}", "none") == "none"),
        *([("no module launched, composition refused", not r.ran and not r.comp["registered"])] if MTP else [("other projects ran", r.ran == ALL - {f"Beta@{TFM}"}), ("composition still lists Beta", set(r.declared) == ALL)]))
    broken.unlink()
    csproj = WS / "Beta/Beta.csproj"; original = csproj.read_text()
    csproj.write_text(original.replace("<ItemGroup>", '<ItemGroup><PackageReference Include="Notaro.Spike.DoesNotExist" Version="1.0.0" />', 1))
    record("restore failure in one project", r := Run(T + sln("All.slnx"), state=fresh("r")), ("outer command failed", r.exit != 0), ("nothing ran", not r.ran), ("no composition", not r.comp["registered"]))
    csproj.write_text(original.replace("<PropertyGroup>", '<Import Project="missing.props" />\n<PropertyGroup>', 1))
    record("one project cannot be evaluated", r := Run(T + sln("All.slnx") + ["--no-restore"], state=fresh("e")), ("outer command failed", r.exit != 0), ("no composition", not r.comp["registered"]))
    csproj.write_text(original)


from standalone import standalone, failures, local  # noqa: E402  (these use the helpers above)
from reporting import terminal, exitcodes  # noqa: E402

print(f"== {PLATFORM} {SDK} {GROUP}", flush=True)
{"reuse": reuse, "edges": edges, "topology": topology, "standalone": standalone, "failures": failures, "local": local, "terminal": terminal, "exitcodes": exitcodes}[GROUP]()
subprocess.run(["dotnet", "build-server", "shutdown", "--msbuild"], cwd=WS, capture_output=True)
out = HERE / "evidence"; out.mkdir(exist_ok=True)
(out / f"{PLATFORM}-{SDK}-{GROUP}.json").write_text(json.dumps(results, indent=1) + "\n")
(out / f"{PLATFORM}-{SDK}-{GROUP}.log").write_text("\n".join(log))
sys.exit(0 if all(r["asExpected"] for r in results) else 1)
