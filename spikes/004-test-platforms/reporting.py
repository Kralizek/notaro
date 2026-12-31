"""Second follow-up: is reuse visible in a terminal, and does an MTP run keep its exit code? Loaded by experiments.py."""
import threading
from __main__ import *
from standalone import enable, plain, drop, stored, reported, reused, names, warned, pending, A, B, T, SETTINGS, FORCE

E, P, O = f"Empty@{TFM}", f"Plain@{TFM}", f"OptOut@{TFM}"
NOTE = "were not used"


def once(r): return sum("Notaro: reused" in l for l in r.out.splitlines()) == 1


def terminal():
    pair, everything = T + sln("Pair.slnx"), T + sln("All.slnx")
    record("baseline: integration not enabled", r := plain(everything, tty=True), ("exit 0", r.exit == 0), ("everything executed", r.markers == dict.fromkeys(ALL, 2)), ("no Notaro output", "Notaro" not in r.out),
        ("SDK summary on screen", f"total: {2 * len(ALL)}" in r.out))
    enable("inproc")
    record("cold", r := plain(everything, tty=True), ("exit 0", r.exit == 0), ("everything executed", r.markers == dict.fromkeys(ALL, 2)), ("no reuse claimed", "Notaro" not in r.out), ("evidence recorded", set(stored()) == ALL - OPT))
    if not MTP:
        silent = ["-p:NotaroSpikeReporting=message"]
        record("reproduced: ordinary message, default terminal", r := plain(pair + silent, tty=True), ("nothing executed", not r.ran and r.exit == 0), ("screen says only that the build succeeded", "Build succeeded" in r.out and "Notaro" not in r.out))
        record("reproduced: ordinary message, --tl:off", r := plain(pair + silent + ["--tl:off"], tty=True), ("nothing executed", not r.ran and r.exit == 0), ("message shown", reported(r) == names({A, B})))
    shown = lambda r, parts: [("exit 0", r.exit == 0), ("screen names exactly the reused parts, once", reported(r) == names(parts) and once(r)), ("reused parts left no marker", not r.ran & parts)]
    record("warm", r := plain(everything, tty=True), *shown(r, ALL - OPT), ("only the opted-out project executed", r.ran == OPT), ("SDK summary counts only its tests", "total: 2" in r.out))
    record("warm, second time", r := plain(everything, tty=True), *shown(r, ALL - OPT))
    drop("Beta")
    record("mixed", r := plain(everything, tty=True), *shown(r, ALL - OPT - {B}), ("only miss and opted-out executed", r.ran == OPT | {B}))
    record("every part reused", r := plain(pair, tty=True), *shown(r, {A, B}), ("nothing executed", not r.ran))
    record("only opted-out", r := plain(T + proj("OptOut"), tty=True), ("exit 0", r.exit == 0), ("executed", r.ran == OPT), ("no reuse claimed", "Notaro" not in r.out))
    record("fresh failure beside reuse", (drop("Beta"), r := plain(pair, tty=True, env={"FIXTURE_BETA": "fail"}))[1], ("outer command failed", r.exit != 0), ("Alpha named as reused", reported(r) == names({A})), ("failure on screen", "deliberate failure" in r.out))
    plain(pair)
    if not MTP:
        for name, more, tty in (("--tl:on", ["--tl:on"], True), ("--tl:off", ["--tl:off"], True), ("redirected output", [], False), ("redirected output, --tl:on", ["--tl:on"], False), ("quiet verbosity", ["-v:q"], True)):
            record(f"every part reused, {name}", r := plain(pair + more, tty=tty), *shown(r, {A, B}))
    strict = [] if MTP else ["-warnaserror"]
    suffix = "" if MTP else ", -warnaserror"
    SETTINGS.unlink()
    record(f"baseline{suffix}", r := plain(T + proj("Alpha") + strict, tty=True), ("exit 0", r.exit == 0))
    enable("inproc"); before = stored()
    record(f"engine unavailable before the decision{suffix}", r := plain(T + proj("Alpha") + strict, tty=True, env={"NOTARO_SPIKE_FAULT": "begin"}), ("executed despite evidence", r.markers == {A: 2}), ("exit 0", r.exit == 0), warned(r), ("evidence untouched", stored() == before))
    drop("Alpha"); before = stored()
    record(f"engine fails after the tests{suffix}", r := plain(T + proj("Alpha") + strict, tty=True, env={"NOTARO_SPIKE_FAULT": "complete"}), ("executed", r.markers == {A: 2}), ("exit 0", r.exit == 0), warned(r), ("nothing recorded", stored() == before))
    record(f"engine unavailable and tests fail{suffix}", r := plain(T + proj("Alpha") + strict, tty=True, env={"NOTARO_SPIKE_FAULT": "begin", "FIXTURE_ALPHA": "fail"}), ("outer command failed", r.exit != 0), ("failure on screen", "deliberate failure" in r.out), warned(r))
    plain(pair)
    if MTP: return
    hookless = pair + ["-p:NoRootHook=true"]
    record("no root hook, so nobody can print: default terminal", r := plain(hookless, tty=True), ("executed instead of reused silently", r.markers == {A: 2, B: 2}), ("reason recorded", set(r.of("reason").values()) == {"reuse could not be shown"}), ("exit 0", r.exit == 0))
    record("no root hook: redirected output", r := plain(hookless), ("reused", not r.ran and r.exit == 0), ("message shown per project", reported(r) == names({A, B})))
    for name, value in (("on", "1"), ("off", "0")):
        record(f"MSBuild server {name}", r := plain(pair, tty=True, env={"DOTNET_CLI_USE_MSBUILD_SERVER": value}), *shown(r, {A, B}),
            ("original command line " + ("not visible" if value == "1" else "visible") + " to the build", all((o["commandLine"][:1] == ["test"]) == (value == "0") for o in r.observed) and bool(r.observed)))
    unseen = [i for i in range(15) if not all(ok for _, ok in shown(plain(everything, tty=True), ALL - OPT))]
    record("reuse line on screen, 15 repetitions", r, (f"never lost or overwritten {unseen or ''}".strip(), not unseen))
    record("candidate: TLTESTOUTPUT message", r := plain(pair + ["-p:NotaroSpikeReporting=extended"], tty=True), ("nothing executed", not r.ran and r.exit == 0), ("message shown", reported(r) == names({A, B})), ("but the logger also reports a test phase that never ran", bool(re.search(r"Alpha test .*succeeded", r.out))))
    rsp, dll = WS / "Directory.Build.rsp", HERE / "src/Probes/BuildLogger/bin/Release/net10.0/BuildLogger.dll"
    rsp.write_text(f'-logger:BuildLogger,"{dll}"\n')
    record("candidate: logger in Directory.Build.rsp", r := plain(pair + ["-p:NotaroSpikeReporting=message"], tty=True), ("nothing executed", not r.ran and r.exit == 0), ("shown after the terminal logger's summary", "[logger] Notaro: reused" in r.out.partition("Build succeeded")[2]))
    rsp.write_text('-logger:BuildLogger,"missing/BuildLogger.dll"\n')
    record("candidate: the same logger, file missing", r := plain(["dotnet", "build", "Lib/Lib.csproj"]), ("every build in the repository fails", r.exit != 0))
    rsp.unlink()


def exitcodes():
    """Each case runs without the integration first; the integrated run must end with the same exit code."""
    for name, projects in {"EmptyFirst": "Empty Alpha", "EmptyOnly": "Empty", "OptEmpty": "OptOut Empty", "Trio": "Alpha Beta Empty", "OptTrio": "Alpha OptOut Empty"}.items():
        (WS / f"{name}.slnx").write_text("<Solution>" + "".join(f'<Project Path="{p}/{p}.csproj" />' for p in projects.split()) + "</Solution>")
    enable("inproc"); plain(T + sln("Pair.slnx"))

    def case(name, command, *checks, env=None, reuses=None, missing=(), **k):
        SETTINGS.unlink(missing_ok=True)
        base = plain(command, env=env, **k)
        enable("inproc"); drop(*missing)
        r = plain(command, env=env, **k)
        record(name, r, (f"same exit code as without Notaro ({base.exit})", r.exit == base.exit), *([("reused: " + (", ".join(sorted(reuses)) or "nothing"), reused(r) == reuses and not r.ran & reuses)] if reuses is not None else []),
            ("no evidence for empty projects", E not in stored()), *[(n, f(r)) for n, f in checks])
        return r

    whole = MAJOR >= 11
    SETTINGS.unlink(); control = plain(T + sln("WithEmpty.slnx")); enable("inproc")
    case("every part reused", T + sln("Pair.slnx"), reuses={A, B})
    case("reused + empty", T + sln("WithEmpty.slnx"), reuses={A})
    case("empty listed first + reused", T + sln("EmptyFirst.slnx"), reuses={A})
    case("reused + fresh success + empty", T + sln("Trio.slnx"), ("Beta executed", lambda r: r.ran == {B}), reuses={A}, missing=["Beta"])
    case("reused + fresh failure", T + sln("Pair.slnx"), ("Beta definitively failed", lambda r: r.of("outcome")[B] == "failed" and B not in stored()), ("failure visible", lambda r: "deliberate failure" in r.out), env={"FIXTURE_BETA": "fail"}, reuses={A}, missing=["Beta"])
    case("reused + fresh failure + empty", T + sln("Trio.slnx"), ("Beta definitively failed", lambda r: r.of("outcome")[B] == "failed" and B not in stored()), env={"FIXTURE_BETA": "fail"}, reuses={A}, missing=["Beta"])
    case("empty project only", T + proj("Empty"), reuses=set())
    case("solution with only an empty project", T + sln("EmptyOnly.slnx"), reuses=set())
    case("opted-out + empty", T + sln("OptEmpty.slnx"), ("opted-out executed", lambda r: r.ran == OPT), reuses=set())
    case("reused + opted-out + empty", T + sln("OptTrio.slnx"), ("opted-out executed", lambda r: r.ran == OPT), reuses={A})
    case("reused + crash", T + sln("Pair.slnx"), ("nothing recorded", lambda r: B not in stored()), env={"FIXTURE_BETA": "crash"}, reuses={A}, missing=["Beta"])
    case("reused + empty + crash", T + sln("Trio.slnx"), ("nothing recorded", lambda r: B not in stored()), env={"FIXTURE_BETA": "crash"}, reuses={A}, missing=["Beta"])
    case("reused + empty + Ctrl+C", T + sln("Trio.slnx"), ("nothing recorded", lambda r: B not in stored()), env={"FIXTURE_BETA": "hang"}, missing=["Beta"], cancel_on=B)
    plain(T + sln("Pair.slnx"))
    case("reused + engine unavailable at launch", T + sln("WithEmpty.slnx"), ("executed after all", lambda r: r.markers == {A: 2}), env={"NOTARO_SPIKE_FAULT": "begin"}, reuses=set())

    # The run's modules cannot all be planned: SDK 11 must not reuse, SDK 10 has no such constraint.
    why = [("output says why", lambda r: NOTE in r.out)] if whole else []
    case("reused + project without the integration", T + sln("Mixed.slnx"), *why, reuses=set() if whole else {A})
    case("reused + empty, --no-build", T + sln("WithEmpty.slnx") + ["--no-build"], *why, reuses=set() if whole else {A})
    case("reused + empty, no root hook", T + sln("WithEmpty.slnx") + ["-p:NoRootHook=true"], *why, reuses=set() if whole else {A})

    # Exit-code options the user already has.
    case("user ignores 2 through the environment", T + sln("WithEmpty.slnx"), *why, env={"TESTINGPLATFORM_EXITCODE_IGNORE": "2"}, reuses=set() if whole else {A})
    case("user ignores 8 through the environment", T + sln("WithEmpty.slnx"), env={"TESTINGPLATFORM_EXITCODE_IGNORE": "8"}, reuses={A})
    case("user ignores 8, empty only", T + sln("EmptyOnly.slnx"), env={"TESTINGPLATFORM_EXITCODE_IGNORE": "8"}, reuses=set())
    option = ["-p:TestingPlatformCommandLineArguments=--ignore-exit-code 2"]
    enable("inproc"); plain(T + sln("Pair.slnx") + option)
    case("project ignores 2: reused + empty", T + sln("WithEmpty.slnx") + option, reuses={A})
    r = case("project ignores 2: reused + fresh failure", T + sln("Pair.slnx") + option, ("command succeeds as the user asked", lambda r: r.exit == 0), ("still a failure for Notaro", lambda r: r.of("outcome")[B] == "failed"), env={"FIXTURE_BETA": "fail"}, reuses={A}, missing=["Beta"])

    enable("inproc")
    for name, value in (("on", "1"), ("off", "0")):
        case(f"reused + empty, MSBuild server {name}", T + sln("WithEmpty.slnx"), env={"DOTNET_CLI_USE_MSBUILD_SERVER": value}, reuses={A})
    wrong = []
    for i in range(3):
        other = []
        t = threading.Timer(.1, lambda: other.append(subprocess.run(T + sln("WithEmpty.slnx"), cwd=WS, capture_output=True, env={**os.environ, "FIXTURE_MARKERS": str(MARKERS)}).returncode)); t.start()
        r = plain(T + sln("WithEmpty.slnx")); t.join()
        if [r.exit, *other] != [control.exit] * 2 or E in stored(): wrong.append((i, r.exit, other))
    record("two runs of the same command at once, 3 repetitions", r, (f"both keep the exit code {control.exit} {wrong or ''}".strip(), not wrong))
    broken = WS / "Beta/Broken.cs"; broken.write_text("syntax error")
    plain(T + sln("Pair.slnx")); broken.unlink()
    case("after a failed build left its plan behind", T + sln("WithEmpty.slnx"), reuses={A})
    shutil.rmtree(STATE); SETTINGS.unlink()
    Run(T + sln("Pair.slnx"))
    for name, command in {"reused + empty": sln("WithEmpty.slnx"), "reused + empty, --no-build": sln("WithEmpty.slnx") + ["--no-build"], "reused + empty, no root hook": sln("WithEmpty.slnx") + ["-p:NoRootHook=true"],
                          "reused + project without the integration": sln("Mixed.slnx")}.items():
        constrained = whole and name != "reused + empty"
        control = plain(T + command)
        record("wrapped: " + name, r := Run(T + command), (f"same exit code as without Notaro ({control.exit})", r.exit == control.exit), ("Alpha executed" if constrained else "Alpha reused", (A in r.ran) == constrained))
