"""Follow-up experiments: the integration used by plain `dotnet test`, without a parent. Loaded by experiments.py."""
import threading
from __main__ import *

T = ["dotnet", "test"]
A, B = f"Alpha@{TFM}", f"Beta@{TFM}"
FORCE = ["-p:NotaroSpikeForce=true"]
SETTINGS = WS / "notaro-spike.props"


def enable(mode, state="$(MSBuildThisFileDirectory)state", **more):
    """The repository's own opt-in. The commands below stay ordinary `dotnet test` commands."""
    p = {"NotaroSpikeStandalone": mode, "NotaroSpikeRoot": "$(MSBuildThisFileDirectory)", "NotaroSpikeState": state, **more}
    SETTINGS.write_text("<Project><PropertyGroup>" + "".join(f"<{k}>{v}</{k}>" for k, v in p.items()) + "</PropertyGroup></Project>")


def plain(cmd, **k): return Run(cmd, standalone=True, **k)
def pending(): return len(list((STATE / "pending").glob("*.json")))
def no_composition(): return ("no composition recorded", not (STATE / "composition.json").exists())
def reported(r): return set(re.findall(r"(\w+) [\[(](net[\d.]+)[\])]", " ".join(l for l in r.out.splitlines() if "Notaro: reused" in l)))
def names(parts): return {tuple(p.split("@")) for p in parts}
def ids(r): return {k: p["id"] for k, p in r.parts.items()}
def reused(r): return {k for k, v in r.of("outcome").items() if v == "reused"}
def warned(r): return ("warning shown", "without Notaro" in r.out or "could not be recorded" in r.out)


def standalone():
    record("control: standalone not enabled", r := plain(T + sln("All.slnx")), ("exit 0", r.exit == 0), ("everything executed", r.markers == dict.fromkeys(ALL, 2)),
        ("nothing written, nothing said", not r.journal and not r.observed and not (STATE / "evidence").exists() and "Notaro:" not in r.out))
    enable("inproc")
    cold = record("cold", r := plain(T + sln("All.slnx")), ("exit 0", r.exit == 0), ("every part executed, two tests each", r.markers == dict.fromkeys(ALL, 2)),
        ("each part observed as succeeded with 2 tests", set(r.parts) == ALL and all((p["outcome"], p["total"]) == ("succeeded", 2) for p in r.parts.values())),
        ("evidence for all but the opted-out part", set(stored()) == ALL - OPT), ("one engine entry per part", len(r.journal) == len(ALL)), ("nothing left unfinished", pending() == 0), no_composition())
    before = stored()
    record("warm", r := plain(T + sln("All.slnx")), ("exit 0", r.exit == 0), ("only the opted-out project executed", r.ran == OPT), ("others reused", reused(r) == ALL - OPT),
        ("output names exactly the reused parts", reported(r) == names(ALL - OPT)), ("evidence untouched", stored() == before), no_composition())
    planted = STATE / "evidence" / f"{ids(cold)[f'OptOut@{TFM}']}.json"
    planted.write_text(json.dumps({"id": planted.stem, "project": "OptOut/OptOut.csproj", "tfm": TFM, "by": "planted"}))
    record("opted-out part with planted evidence", r := plain(T + proj("OptOut")), ("executed anyway", r.markers == {f"OptOut@{TFM}": 2}), ("outcome still reported", r.of("outcome") == {f"OptOut@{TFM}": "succeeded"}),
        ("planted evidence neither used nor rewritten", stored()[f"OptOut@{TFM}"]["by"] == "planted" and r.of("reason") == {f"OptOut@{TFM}": "opted-out"}))
    planted.unlink()
    drop("Beta")
    record("mixed", r := plain(T + sln("All.slnx")), ("exit 0", r.exit == 0), ("only miss and opted-out executed", r.ran == OPT | {B}), ("evidence complete again", set(stored()) == ALL - OPT), ("Beta not reported as reused", reported(r) == names(ALL - OPT - {B})))
    record("every part reused", r := plain(T + sln("Pair.slnx")), ("nothing executed", not r.ran), ("exit 0", r.exit == 0), ("output names both", reported(r) == names({A, B})))
    if not MTP:
        record("reuse message under the terminal logger", r := plain(T + proj("Alpha") + ["--tl:on"]), ("reused", not r.ran and r.exit == 0), ("output names the reused part", reported(r) == {("Alpha", TFM)}))
    record("started from a subdirectory", r := plain(T, cwd="Alpha"), ("same identity, reused", not r.ran and ids(r) == {A: ids(cold)[A]}), ("exit 0", r.exit == 0))
    record("one TFM of a multi-targeted project", r := plain(T + proj("Multi") + ["-f", NEW]), ("only that part consulted, reused", not r.ran and set(r.parts) == {f"Multi@{NEW}"}), ("exit 0", r.exit == 0))

    # Both routes, one identity, one engine at a time. The standalone setting stays enabled throughout.
    record("standalone evidence used by a wrapped run", r := Run(T + sln("All.slnx")), ("exit 0", r.exit == 0), ("only the opted-out project executed", r.ran == OPT), ("same identities", ids(r) == ids(cold)),
        ("standalone engine never ran", not r.journal and not r.observed), ("evidence written by the standalone engine", {e["by"] for e in stored().values()} == {"in-process"}), ("parent recorded the composition", set(r.declared) == ALL))
    shutil.rmtree(STATE)
    record("wrapped cold run delegates", r := Run(T + sln("All.slnx")), ("everything executed", r.ran == ALL), ("standalone engine never ran", not r.journal and not r.observed and pending() == 0),
        ("evidence written only by the parent", set(stored()) == ALL - OPT and {e["by"] for e in stored().values()} == {"parent coordinator"}))
    (STATE / "composition.json").unlink()
    record("wrapped evidence used by a standalone run", r := plain(T + sln("All.slnx")), ("exit 0", r.exit == 0), ("only the opted-out project executed", r.ran == OPT), ("same identities", ids(r) == ids(cold)), no_composition())
    before = stored()
    record("parent endpoint set but unreachable", r := plain(T + proj("Alpha"), env={"NOTARO_SPIKE_ENDPOINT": "/nonexistent.sock"}), ("executed", r.markers == {A: 2}), ("exit 0", r.exit == 0),
        ("no fallback to a second engine", not r.journal and stored() == before), warned(r))

    lost = []
    for i in range(4):  # the same MSBuild nodes serve standalone and wrapped runs in turn
        if i == 2: drop("Beta", "Multi")
        expected = OPT | ({B, f"Multi@{OLD}", f"Multi@{NEW}"} if i == 2 else set())
        r = Run(T + sln("All.slnx"), standalone=i % 2 == 0)
        if r.exit or r.ran != expected or set(r.parts) != ALL or bool(r.journal) != (i % 2 == 0) or set(stored()) != ALL - OPT: lost.append((i, r.exit, sorted(r.ran), sorted(r.parts)))
    (STATE / "composition.json").unlink(missing_ok=True)
    record("persistent nodes, standalone and wrapped alternating", r, (f"each run used its own route and current evidence {lost or ''}".strip(), not lost))

    lost = []
    for i in range(3):
        shutil.rmtree(STATE / "evidence")
        other = []
        second = lambda: other.append(subprocess.run(T + sln("All.slnx") + ["--no-build"], cwd=WS, capture_output=True, text=True, env={**os.environ, "FIXTURE_MARKERS": str(MARKERS)}))
        t = threading.Timer(.3, second); t.start()
        r = plain(T + sln("All.slnx") + ["--no-build"]); t.join()
        entries = [json.loads(f.read_text()) for f in (STATE / "journal").glob("*.json")]
        # Every part was begun twice; each beginning ended as a recorded success, a reuse, or an opted-out success.
        if r.exit or other[0].returncode or len(entries) != 2 * len(ALL) or set(stored()) != ALL - OPT or pending() or {e["outcome"] for e in entries} - {"succeeded", "reused"}:
            lost.append((i, r.exit, other[0].returncode, len(entries), sorted(stored()), [e["outcome"] for e in entries]))
    record("two standalone runs at the same time, 3 repetitions", r, (f"no lost part, no damaged evidence {lost or ''}".strip(), not lost))
    record("--no-build", r := plain(T + sln("All.slnx") + ["--no-build"]), ("exit 0", r.exit == 0), ("only the opted-out project executed" if REUSE_BLIND else "SDK 11: everything executed, and the output says why", r.ran == OPT if REUSE_BLIND else r.ran == ALL and "were not used" in r.out),
        ("solution scope " + ("not observable" if MTP else "observed"), bool(r.observed) != MTP))
    scopes()


# In the MSBuild server the build hook sees the server's command line. VSTest uses the server only with the terminal logger.
COMMAND_VISIBLE = not (MTP and MAJOR >= 11)


def scopes():
    """What a standalone run can know about the original command. Observed only: nothing here is recorded as a composition."""
    def seen(r, expected, command):
        o = max(r.observed, key=lambda o: len(o["parts"]), default=None)
        if o is None: return [("a scope was observed", False)]
        parts = {f"{Path(p['project']).stem}@{p['tfm']}" for p in o["parts"]}
        return [("observed scope equals what the command covers", parts == expected and o["complete"]), ("command line observed exactly" if COMMAND_VISIBLE else "SDK 11: command line not visible in the MSBuild server", (o["commandLine"] == command[1:]) == COMMAND_VISIBLE), no_composition()]
    record("scope: solution", r := plain(c := T + sln("All.slnx")), *seen(r, ALL, c), ("start directory observed", {o["startupDirectory"].rstrip("/") for o in r.observed} == {str(WS)}))
    record("scope: solution filter", r := plain(c := T + sln("Filter.slnf")), *seen(r, {A}, c))
    record("scope: project", r := plain(c := T + proj("Multi")), *seen(r, {f"Multi@{OLD}", f"Multi@{NEW}"}, c))
    record("scope: no argument, subdirectory", r := plain(T, cwd="Alpha"), *seen(r, {A}, T), ("start directory needed to interpret it", r.observed[0]["startupDirectory"].rstrip("/") == str(WS / "Alpha")))
    record("scope: solution without root hook", r := plain(T + sln("Pair.slnx") + ["-p:NoRootHook=true"]), ("parts still reused" if REUSE_BLIND else "SDK 11: both executed", (reused(r) if REUSE_BLIND else r.ran) == {A, B}), ("no scope observed", not r.observed))
    (WS / "test.sh").write_text(f"echo before; {' '.join(T + sln('Pair.slnx'))}; echo after\n")
    record("scope: inside a script", r := plain(["bash", "test.sh"]), ("only the inner command is visible" if COMMAND_VISIBLE else "SDK 11: command line not visible in the MSBuild server", ([o["commandLine"] for o in r.observed] == [T[1:] + sln("Pair.slnx")]) == COMMAND_VISIBLE), no_composition())
    if MTP: return
    record("scope: MSBuild target instead of dotnet test", r := plain(["dotnet", "msbuild", "Alpha/Alpha.csproj", "-t:VSTest", "-nologo"]), ("reuse also applies", not r.ran and r.exit == 0), ("command is not dotnet test", all("test" not in o["commandLine"] for o in r.observed) and bool(r.observed)))
    record("HAZARD: scope of an unhooked traversal", r := plain(T + ["custom-name.proj"]), ("Plain executed", f"Plain@{TFM}" in r.ran), ("a complete scope without Plain was observed", bool(r.observed) and all(o["complete"] and "Plain" not in json.dumps(o["parts"]) for o in r.observed)), no_composition())


def failures():
    enable("inproc")
    record("fresh failure", r := plain(T + sln("Pair.slnx"), env={"FIXTURE_ALPHA": "fail"}), ("outer command failed", r.exit != 0), ("Alpha definitively failed", r.of("outcome").get(A) == "failed"), ("evidence only for Beta", set(stored()) == {B}))
    record("run after a failure", r := plain(T + sln("Pair.slnx")), ("exit 0", r.exit == 0), ("only Alpha executed", r.ran == {A}), ("evidence for both", set(stored()) == {A, B}))
    record("forced failure invalidates only its own evidence", r := plain(T + sln("Pair.slnx") + FORCE, env={"FIXTURE_ALPHA": "fail"}), ("outer command failed", r.exit != 0), ("both executed", r.ran == {A, B}), ("only Alpha invalidated", set(stored()) == {B} and r.of("evidence").get(A) == "invalidated"))
    plain(T + sln("Pair.slnx")); before = stored()
    same = lambda: ("evidence untouched", stored() == before)
    one = ["--filter-method", "*One"] if MTP else ["--filter", "FullyQualifiedName~One"]
    record("filter", r := plain(T + proj("Alpha") + one), ("one test executed", r.markers == {A: 1}), ("exit 0", r.exit == 0), ("no evidence", r.of("evidence") == {A: "none"}), same())
    record("filter without earlier evidence", (drop("Alpha"), r := plain(T + proj("Alpha") + one))[1], ("one test executed", r.markers == {A: 1}), ("partial success records nothing", set(stored()) == {B}))
    plain(T + proj("Alpha")); before = stored()
    unknown = ["--minimum-expected-tests", "1"] if MTP else ["--blame"]
    record("option not on the allow-list", r := plain(T + proj("Alpha") + unknown), ("executed in full", r.markers == {A: 2}), ("exit 0", r.exit == 0), ("treated as partial", bool(r.parts) and all(p["partial"] for p in r.parts.values())), same())
    record("zero tests", r := plain(T + proj("Empty")), ("no evidence", r.of("evidence") == {f"Empty@{TFM}": "none"}), ("exit " + ("8" if MTP else "0"), r.exit == (8 if MTP else 0)), same())
    broken = WS / "Beta/Broken.cs"; broken.write_text("syntax error")
    drop("Beta"); before = stored()
    record("compile failure", r := plain(T + sln("Pair.slnx")), ("outer command failed", r.exit != 0), ("Beta never ran", B not in r.ran), same(), ("nothing left unfinished", pending() == 0))
    broken.unlink(); plain(T + sln("Pair.slnx")); before = stored()
    for mode in ("crash", "exit0"):
        record(f"{mode} during a test", r := plain(T + proj("Alpha") + FORCE, env={"FIXTURE_ALPHA": mode}), ("executed", A in r.ran), ("outer command failed", r.exit != 0), ("no definitive outcome", r.of("outcome").get(A) not in ("succeeded", "failed", "reused")), same(), ("nothing left unfinished", pending() == 0))
    record("Ctrl+C", r := plain(T + proj("Alpha") + FORCE, env={"FIXTURE_ALPHA": "hang"}, cancel_on=A), ("test had started", A in r.ran), ("outer command failed", r.exit != 0), ("no definitive outcome", r.of("outcome").get(A) not in ("succeeded", "failed", "reused")), same())
    record("all processes killed", r := plain(T + proj("Alpha") + FORCE, env={"FIXTURE_ALPHA": "hang"}, cancel_on=A, on_marker=lambda p: os.killpg(p.pid, signal.SIGKILL)), ("test had started", A in r.ran), same(), ("the unfinished part is left behind", pending() > 0))
    time.sleep(8)  # until init has reaped the killed processes, their ids still look alive
    record("run after a kill", r := plain(T + proj("Beta") + FORCE), ("exit 0", r.exit == 0), ("leftovers dropped, not concluded", pending() == 0), ("evidence for both, unchanged identities", ids_of(stored()) == ids_of(before)))
    before = stored()
    fault = lambda where: {"NOTARO_SPIKE_FAULT": where}
    record("engine fails when asked for a decision", r := plain(T + proj("Alpha"), env=fault("begin")), ("executed despite evidence", r.markers == {A: 2}), ("exit 0", r.exit == 0), warned(r), same())
    if not MTP:
        record("the same with warnings as errors", r := plain(T + proj("Alpha") + ["-warnaserror"], env=fault("begin")), ("tests executed", r.markers == {A: 2}), ("exit 0", r.exit == 0), warned(r), same())
    drop("Alpha"); before = stored()
    record("engine fails when the outcome is reported", r := plain(T + proj("Alpha"), env=fault("complete")), ("executed", r.markers == {A: 2}), ("exit 0", r.exit == 0), warned(r), ("nothing recorded", stored() == before))
    plain(T + proj("Alpha")); before = stored()
    enable("inproc", state="$(MSBuildThisFileDirectory)global.json")
    record("evidence location unusable", r := plain(T + sln("Pair.slnx")), ("both executed", r.markers == {A: 2, B: 2}), ("exit 0", r.exit == 0), warned(r))
    enable("inproc")
    for f in (STATE / "evidence").glob("*.json"):
        if "Alpha" in f.read_text(): f.write_text("{")
    record("damaged evidence", r := plain(T + proj("Alpha")), ("treated as a miss", r.markers == {A: 2} and r.exit == 0), ("replaced", ids_of(stored()) == ids_of(before)))
    if not MTP: return
    record("evidence appears between planning and launch", r := plain(T + proj("Alpha"), env=fault("peek")), ("executed rather than reported empty", r.markers == {A: 2}), ("exit 0", r.exit == 0), ("reason recorded", r.of("reason") == {A: "evidence appeared after planning" if REUSE_BLIND else "the plan could not be made (injected fault in 'peek')"}))
    record("dotnet run on a test project", r := plain(["dotnet", "run", "--project", "Alpha/Alpha.csproj"]), ("not intercepted", r.markers == {A: 2}), ("nothing recorded", not r.journal))
    record("direct executable", r := plain([f"Beta/bin/Debug/{TFM}/Beta"]), ("executed", r.markers == {B: 2}), ("nothing recorded", not r.journal))


def ids_of(evidence): return {k: e["id"] for k, e in evidence.items()}


def coordinators():
    found = []
    for p in Path("/proc").glob("[0-9]*"):
        try: c = (p / "cmdline").read_bytes().decode().split("\0")
        except OSError: continue
        if "serve" in c and str(STATE) in c: found.append(int(p.name))
    return found


def gone(seconds):
    deadline = time.time() + seconds
    while coordinators() and time.time() < deadline: time.sleep(.2)
    return not coordinators()


def local():
    """The alternative host: a coordinator per workspace, started by whichever participant comes first."""
    enable("local")
    record("cold", r := plain(T + sln("All.slnx")), ("exit 0", r.exit == 0), ("everything executed", r.markers == dict.fromkeys(ALL, 2)), ("every part concluded by the coordinator", set(r.parts) == ALL and r.hosts == {"local coordinator"} and set(r.of("outcome").values()) == {"succeeded"}),
        ("evidence for all but the opted-out part", set(stored()) == ALL - OPT), ("exactly one coordinator, outliving the command", len(coordinators()) == 1), no_composition())
    record("warm", r := plain(T + sln("All.slnx")), ("exit 0", r.exit == 0), ("only the opted-out project executed", r.ran == OPT), ("output names exactly the reused parts", reported(r) == names(ALL - OPT)))
    record("coordinator lifetime", r, ("gone once idle", gone(15)))
    drop("Beta")
    record("mixed, coordinator restarted", r := plain(T + sln("All.slnx")), ("exit 0", r.exit == 0), ("only miss and opted-out executed", r.ran == OPT | {B}), ("evidence complete again", set(stored()) == ALL - OPT))
    gone(15)
    record("wrapped run", r := Run(T + sln("All.slnx")), ("only the opted-out project executed", r.ran == OPT), ("no local coordinator started", not coordinators() and not r.journal))
    (STATE / "composition.json").unlink()
    plain(T + proj("Alpha")); before = stored()
    [os.kill(p, signal.SIGKILL) for p in coordinators()]
    record("coordinator killed between runs", r := plain(T + proj("Alpha")), ("restarted over the stale socket, reused", not r.ran and r.exit == 0))
    stuck = coordinators()
    [os.kill(p, signal.SIGSTOP) for p in stuck]
    record("coordinator does not answer", r := plain(T + proj("Alpha")), ("a coordinator was frozen", bool(stuck)), ("executed despite evidence", r.markers == {A: 2}), ("exit 0", r.exit == 0), warned(r), ("evidence untouched", stored() == before))
    [os.kill(p, signal.SIGKILL) for p in stuck]
    drop("Alpha"); before = stored()
    record("coordinator killed during the tests", r := plain(T + proj("Alpha"), env={"FIXTURE_ALPHA": "hang"}, cancel_on=A, on_marker=lambda p: [os.kill(c, signal.SIGKILL) for c in coordinators()]), ("tests finished", r.markers == {A: 2}), ("exit 0", r.exit == 0), warned(r), ("nothing recorded", stored() == before))
    record("Ctrl+C", r := plain(T + proj("Alpha"), env={"FIXTURE_ALPHA": "hang"}, cancel_on=A), ("outer command failed", r.exit != 0), ("nothing recorded", stored() == before), ("coordinator gone once idle", gone(30)))
    enable("local", NotaroSpikeCoordinator="/nonexistent.dll")
    record("coordinator cannot be started", r := plain(T + proj("Beta")), ("executed despite evidence", r.markers == {B: 2}), ("exit 0", r.exit == 0), warned(r), ("evidence untouched", stored() == before))
