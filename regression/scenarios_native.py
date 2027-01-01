"""E01-E10: native integrations in real test projects."""
import json, re, subprocess, sys, time

import system
from harness import PROVIDERS, SDKS, Workspace
from run import expect, scenario


def parts(result):
    """Execution, evidence and verification per project name."""
    return {re.search(r"([^/]+)\.csproj", p["identity"])[1]: (p["execution"], p["evidence"], p["verification"]) for p in result.report["validation"]["parts"]}


def codes(result):
    return [d["code"] for d in result.report["diagnostics"]]


def names(executed):
    return sorted(e.split("@")[0] for e in executed)


class Case:
    def __init__(self, *arguments, **options):
        self.workspace = Workspace(*arguments, **options)

    def __enter__(self):
        return self.workspace

    def __exit__(self, *_):
        self.workspace.close()


@scenario("E01")
def cold_warm_mixed_and_forced(tools, sdk, platform):
    with Case(tools, sdk, platform) as w:
        w.project("A").project("B", "mstest").project("C", "nunit").solution("All", "A", "B", "C", "Lib").commit()
        cold = w.test("All.slnx")
        expect((cold.exit_code, names(cold.executed)), (0, ["A", "B", "C"]), "cold", cold)
        expect(len(w.leaves()), 3, "evidence after the cold run")
        warm = w.test("All.slnx")
        expect((warm.exit_code, warm.executed), (0, {}), "warm", warm)
        expect(all(f"{n} [" in warm.output for n in "ABC") and "not executed" in warm.output, True, "visible reuse", warm)

        w.write("unrelated.txt", "changes every fingerprint of a Git workspace")
        failed = w.test("All.slnx", env={"PROBE_B": "fail"})
        expect((failed.exit_code != 0, names(failed.executed)), (True, ["A", "B", "C"]), "one project fails", failed)
        mixed = w.test("All.slnx")
        expect((mixed.exit_code, names(mixed.executed)), (0, ["B"]), "mixed", mixed)

        forced = w.test("All.slnx", env={"NOTARO_FORCE": "true"})
        expect(names(forced.executed), ["A", "B", "C"], "forced", forced)
        wrapped = w.wrapped("All.slnx")
        expect((wrapped.exit_code, wrapped.executed, wrapped.report["validation"]["composition"]), (0, {}, "registered"), "wrapped after standalone", wrapped)
        counts = [p["attestation"]["data"] for p in wrapped.report["validation"]["parts"]]
        expect(counts, [{"passed": 2, "failed": 0, "skipped": 0}] * 3, "original counts on reuse", wrapped)
        w.write("unrelated.txt", "again")
        expect(names(w.wrapped("All.slnx").executed), ["A", "B", "C"], "wrapped, cold")
        expect(w.test("All.slnx").executed, {}, "standalone after wrapped")


PAUSE = """<Target Name="_Pause{0}" AfterTargets="{0}" Condition="'$(PAUSE_AFTER)' == '{0}' and '$(MSBuildProjectName)' != 'Lib'"><Exec Command="&quot;PYTHON&quot; &quot;SCRIPT&quot; &quot;$(PAUSE_FILE)&quot;" /></Target>""".replace("PYTHON", sys.executable).replace("SCRIPT", str(PROVIDERS / "pause.py"))


@scenario("E01", platforms=["mtp"])
def a_concurrent_run_of_the_same_command_is_another_one(tools, sdk, platform):
    """The first run observed nothing before its build. While it builds, the sources change and a second one observes them."""
    with Case(tools, sdk, platform) as w:
        w.project("A").solution("All", "A")
        w.write("Directory.Solution.targets", (w.root / "Directory.Solution.targets").read_text().replace("<Import ", """<Import Condition="'$(UNHOOKED)' == ''" """).replace("</Project>", PAUSE.format("_NotaroDeclareSolution") + "</Project>"))
        w.write("Directory.Build.targets", "<Project>" + PAUSE.format("Build") + "</Project>")
        w.commit()
        command = w.test_command("All.slnx")

        def start(name, **env):
            process = subprocess.Popen(command, cwd=w.root, env=w.env | {"PAUSE_FILE": str(w.base / name)} | env, stdin=subprocess.DEVNULL, stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True)
            deadline = time.monotonic() + 100
            while not (w.base / f"{name}.reached").exists():
                expect(process.poll() is None and time.monotonic() < deadline, True, f"the {name} run pauses", process.stdout.read() if process.poll() is not None else "")
                time.sleep(0.05)
            return process

        first = start("first", UNHOOKED="true", PAUSE_AFTER="Build")
        w.write("Lib/Shared.cs", 'public static class Shared { public const string Text = "new"; public static string Value => Text; }\n')
        second = start("second", PAUSE_AFTER="_NotaroDeclareSolution")
        (w.base / "first.go").touch()
        output = first.communicate(timeout=100)[0]
        ran = [f.read_text() for f in w.markers.rglob("*") if f.is_file()]
        expect((first.returncode, set(ran), w.leaves()), (0, {"old"}, []), "the first run tested the old sources", output)
        w.executed()
        (w.base / "second.go").touch()
        output = second.communicate(timeout=100)[0]
        expect((second.returncode, names(w.executed()), w.leaves()), (0, ["A"], [f"A[{w.framework}]"]), "the second run has its own evidence", output)


@scenario("E01")
def opted_out_projects_always_run(tools, sdk, platform):
    with Case(tools, sdk, platform) as w:
        opted_out = "<NotaroAttestationEnabled>false</NotaroAttestationEnabled>"
        w.project("A").project("O", properties=opted_out).project("P", "mstest", properties=opted_out).solution("Some", "A", "O").solution("None", "O", "P").commit()
        for _ in range(2):
            result = w.wrapped("Some.slnx")
        expect((result.exit_code, names(result.executed), result.report["validation"]["composition"]), (0, ["O"], "unchanged"), "one opted out", result)
        expect(parts(result)["O"][2], "disabled", "opt-out is reported", result)
        expect(w.notaro("verify", "--", *w.test_command("Some.slnx")).exit_code, 1, "a disabled part prevents full verification")
        for _ in range(2):
            result = w.wrapped("None.slnx")
        expect((result.exit_code, names(result.executed)), (0, ["O", "P"]), "all opted out", result)
        expect(w.notaro("verify", "--", *w.test_command("None.slnx")).exit_code, 1, "nothing to verify")
        expect(names(w.test("Some.slnx").executed), ["O"], "standalone")
        expect(w.leaves(), [f"A[{w.framework}]"], "evidence only for the other project")


EDIT = """<Project>
  <Target Name="_EditAfterCompile" AfterTargets="CoreCompile" Condition="'$(MSBuildProjectName)' == 'Lib' and '$(EDIT_LIB)' == 'true'">
    <WriteLinesToFile File="$(MSBuildThisFileDirectory)Lib/Shared.cs" Lines="public static class Shared { public const string Text = &quot;new&quot;%3B public static string Value => Text%3B }" Overwrite="true" />
  </Target>
</Project>"""


def source_edited(tools, sdk, platform, target):
    with Case(tools, sdk, platform) as w:
        w.project("A", "mstest").project("B").project("M", "mstest", frameworks=[w.framework]).solution("All", "Lib", "A", "B")
        w.write("Directory.Build.targets", EDIT)
        w.commit()
        for runner in (w.test, w.wrapped):
            w.write("Lib/Shared.cs", 'public static class Shared { public const string Text = "old"; public static string Value => Text; }\n')
            result = runner(target, env={"EDIT_LIB": "true"})
            expect("new" in (w.root / "Lib/Shared.cs").read_text(), True, "the edit happened")
            expect((len(result.executed) > 0, w.leaves(), w.compositions()), (True, [], 0), f"{target}, tests ran old code and the tree has new code", result)
            expect(result.exit_code, 0 if runner == w.test else 3, f"{target}, outcome of the tests is preserved", result)
        result = w.test(target)
        expect((result.exit_code, len(result.executed) > 0), (0, True), f"{target}, the new code is tested", result)


@scenario("E02")
def solution_source_edited_right_after_it_was_compiled(tools, sdk, platform):
    source_edited(tools, sdk, platform, "All.slnx")


@scenario("E02")
def project_source_edited_right_after_it_was_compiled(tools, sdk, platform):
    source_edited(tools, sdk, platform, "A/A.csproj")


@scenario("E02")
def multi_target_source_edited_right_after_it_was_compiled(tools, sdk, platform):
    source_edited(tools, sdk, platform, "M/M.csproj")


@scenario("E03")
def inputs_of_a_single_validation(tools, sdk, platform):
    with Case(tools, sdk, platform) as w:
        values = w.base / "values"
        values.mkdir()
        w.project("A").project("B", "mstest").solution("All", "A", "B")
        w.write("notaro.yaml", json.dumps({"version": 1, "root": True, "store": {"kind": "git"}, "inputs": {
            "source": {"kind": "git"}, "own": {"kind": "plugin", "settings": {"command": [sys.executable, str(PROVIDERS / "plugin.py"), "per-validation", str(values)]}}}}))
        w.write("change.sh", " ".join(w.test_command("All.slnx")) + "\n")
        w.commit()
        for name in ("A.csproj", "B.csproj", "command"):
            (values / name).write_text("1")
        for runner in (w.test, w.wrapped):
            expect(names(runner("All.slnx", env={"NOTARO_FORCE": "true"}).executed), ["A", "B"], "cold")
            expect(runner("All.slnx").executed, {}, "warm")
        (values / "A.csproj").write_text("2")
        expect(names(w.test("All.slnx").executed), ["A"], "only the validation whose own input changed")
        # Available for one of them only: the other must not get evidence from what is known about the rest.
        (values / "B.csproj").unlink()
        standalone = w.test("All.slnx")
        expect((standalone.exit_code, "B" in names(standalone.executed)), (0, True), "an unknown input disables evidence, not tests", standalone)
        early = w.wrapped("All.slnx")
        expect((early.exit_code, early.executed), (2, {}), "the recorded structure needs the input before anything starts", early)
        w.write("unrelated.txt", "no structure is recorded for this content")
        wrapped = w.wrapped("All.slnx")
        expect((wrapped.exit_code, "B" in names(wrapped.executed), wrapped.report["validation"]["composition"] in ("registered", "unchanged")), (2, True, False), "an explicit run reports the provider", wrapped)
        # The recheck asks again instead of trusting the first answer.
        (values / "B.csproj").write_text("1")
        before = w.evidence()
        w.write("Directory.Build.targets", f"""<Project><Target Name="_Edit" AfterTargets="CoreCompile" Condition="'$(EDIT)' == 'true'"><WriteLinesToFile File="{values}/$(MSBuildProjectFile)" Lines="3" Overwrite="true" /></Target></Project>""")
        changed = w.test("All.slnx", env={"EDIT": "true"})
        expect((changed.exit_code, names(changed.executed), w.evidence()), (0, ["A", "B"], before), "a value that changes during the build", changed)


LIBRARY_THAT_A_CONSTANT_BREAKS = "public static class Shared {\n#if BROKEN\n  public static string Value => throw new System.Exception(Text);\n#else\n  public static string Value => Text;\n#endif\n  public const string Text = \"old\"; }\n"
DECLARED_CONSTANTS = json.dumps({"version": 1, "root": True, "store": {"kind": "git"}, "inputs": {
    "source": {"kind": "git"}, "build": {"kind": "environment", "settings": {"variables": ["DefineConstants"], "ignoreCase": True}}}})
WITHOUT_SERVER = {"DOTNET_CLI_USE_MSBUILD_SERVER": "0"}


@scenario("E03")
def variables_that_the_build_reads(tools, sdk, platform):
    """MSBuild uses variables as properties and ignores their case."""
    with Case(tools, sdk, platform) as w:
        # Several projects, because MSBuild builds them in several processes.
        w.project("A").project("B", "mstest").solution("All", "A", "B")
        w.write("Lib/Shared.cs", LIBRARY_THAT_A_CONSTANT_BREAKS)
        w.write("notaro.yaml", DECLARED_CONSTANTS)
        w.commit()

        def seen(runner=w.test, **env):
            r = runner("All.slnx", env=WITHOUT_SERVER | env)
            return r.exit_code == 0, names(r.executed)

        ran, reused, failed = (True, ["A", "B"]), (True, []), (False, ["A", "B"])
        expect([seen(), seen()], [ran, reused], "unset")
        expect([seen(DefineConstants="OTHER"), seen(DefineConstants="OTHER")], [ran, reused], "a value has evidence of its own")
        expect([seen(DefineConstants="BROKEN"), seen(DEFINECONSTANTS="BROKEN")], [failed, failed], "a value that breaks the tests, in two spellings")
        expect([seen(), seen(DEFINECONSTANTS="OTHER")], [reused, reused], "earlier evidence is still valid")
        expect([seen(w.wrapped), seen(w.wrapped, DefineConstants="OTHER"), seen(w.wrapped, DefineConstants="BROKEN")], [reused, reused, failed], "the same evidence with the wrapper")


@scenario("E03", sdks=SDKS[1:], platforms=["mtp"])
def variables_in_the_msbuild_server(tools, sdk, platform):
    """The workers of the server can keep the variables of an earlier command, so its builds prove nothing about them."""
    with Case(tools, sdk, platform) as w:
        w.project("A").project("B", "mstest").solution("All", "A", "B")
        w.write("Lib/Shared.cs", LIBRARY_THAT_A_CONSTANT_BREAKS)
        w.write("notaro.yaml", DECLARED_CONSTANTS)
        w.commit()
        for runner in w.test, w.wrapped:
            for value in "OTHER", "BROKEN", "OTHER":
                r = runner("All.slnx", env={"DefineConstants": value})
                expect((names(r.executed), w.leaves(), w.compositions()), (["A", "B"], [], 0), f"{runner.__name__} {value}: executed and not recorded", r)
                if runner == w.test:
                    expect("DOTNET_CLI_USE_MSBUILD_SERVER=0" in r.output, True, "the reason and the remedy are shown", r)
                else:
                    expect({p["evidence"] for p in r.report["validation"]["parts"]}, {"notEligible"}, "the report of the wrapper", r)
        (w.root / "Directory.Solution.targets").rename(w.base / "hook")
        r = w.wrapped("All.slnx", env={"DefineConstants": "OTHER"})
        expect((r.exit_code, names(r.executed), w.leaves()), (0, ["A", "B"], []), "without the hook, nobody can tell who built", r)
        (w.base / "hook").rename(w.root / "Directory.Solution.targets")
        r = w.test("All.slnx", env=WITHOUT_SERVER | {"DefineConstants": "OTHER"})
        expect((r.exit_code, len(w.leaves())), (0, 2), "the remedy", r)


@scenario("E04")
def without_root_hook(tools, sdk, platform):
    with Case(tools, sdk, platform, hook=False) as w:
        w.project("A").project("B", "mstest").solution("All", "A", "B").commit()
        for _ in range(2):
            result = w.test("All.slnx")
            expect((result.exit_code, names(result.executed), w.leaves()), (0, ["A", "B"], []), "standalone solution", result)
        expect("not observed before the build" in result.output, True, "the reason is shown", result)
        first, second = w.test("A/A.csproj"), w.test("A/A.csproj")
        expect((names(first.executed), second.executed, w.leaves()), (["A"], {}, [f"A[{w.framework}]"]), "explicit project", second)
        wrapped = w.wrapped("All.slnx")
        expect((wrapped.exit_code, wrapped.report["validation"]["composition"], wrapped.report["integration"]["participation"]), (0, "incomplete", "observed"), "wrapped solution", wrapped)
        expect((len(w.leaves()), w.compositions()), (2, 0), "independent leaves only")


@scenario("E04")
def project_below_an_unhooked_traversal(tools, sdk, platform):
    with Case(tools, sdk, platform) as w:
        w.project("A").project("P", "mstest", notaro=False)
        w.write("custom.proj", '<Project Sdk="Microsoft.Build.Traversal/4.1.82"><ItemGroup><ProjectReference Include="A/A.csproj;P/P.csproj" /></ItemGroup></Project>')
        w.commit()
        result = w.test("custom.proj")
        expect(w.leaves(), [], "standalone", result)
        result = w.wrapped("custom.proj")
        expect(w.compositions(), 0, "a project below something else never certifies the command", result)


@scenario("E05")
def no_build(tools, sdk, platform):
    with Case(tools, sdk, platform) as w:
        w.project("A").project("M", "mstest", frameworks=[w.framework]).solution("All", "A", "M").commit()
        expect(w.test("All.slnx").exit_code, 0, "build")
        before = w.evidence()
        for target in ("All.slnx", "A/A.csproj", "M/M.csproj"):
            for mode in ("", "fail"):
                environment = {"PROBE_A": mode, "PROBE_M": mode}
                result = w.test(target, "--no-build", env=environment)
                expect((result.exit_code != 0, len(result.executed) > 0), (mode == "fail", True), f"standalone {target} {mode}", result)
                result = w.wrapped(target, "--no-build", env=environment)
                expect((result.exit_code, len(result.executed) > 0, result.report["integration"]["participation"]), (int(mode == "fail"), True, "observed"), f"wrapped {target} {mode}", result)
                expect({p[1:] for p in parts(result).values()}, {("notEligible", "notEvaluated")}, f"{target} {mode}", result)
        expect(w.evidence(), before, "evidence is neither used, created nor removed")


@scenario("E06")
def skipped_and_missing_tests(tools, sdk, platform):
    with Case(tools, sdk, platform) as w:
        w.project("S", skipped=True).project("T", "nunit", skipped=True, properties="<NotaroAllowSkippedTests>true</NotaroAllowSkippedTests>").project("E", "mstest", empty=True).solution("All", "S", "T").commit()
        for _ in range(2):
            result = w.wrapped("All.slnx")
        expect((result.exit_code, names(result.executed), result.report["validation"]["composition"]), (0, ["S"], "incomplete"), "skipped tests", result)
        expect((parts(result)["S"][:2], parts(result)["T"][0]), (("succeeded", "notEligible"), "reused"), "with and without opt-in", result)
        expect([p["attestation"]["data"] for p in result.report["validation"]["parts"] if p["execution"] == "reused"], [{"passed": 2, "failed": 0, "skipped": 1}], "actual counts")
        expect(names(w.test("All.slnx").executed), ["S"], "standalone")

        project = (w.root / "T/T.csproj").read_text()
        w.write("T/T.csproj", project.replace("<NotaroAllowSkippedTests>true</NotaroAllowSkippedTests>", ""))
        result = w.test("T/T.csproj")
        expect((names(result.executed), names(w.test("T/T.csproj").executed)), (["T"], ["T"]), "opt-in removed", result)
        w.write("T/T.csproj", project)
        expect(w.test("T/T.csproj").executed, {}, "opt-in restored")
        failed = w.test("T/T.csproj", env={"PROBE_T": "fail", "NOTARO_FORCE": "true"})
        expect((failed.exit_code != 0, names(w.test("T/T.csproj").executed)), (True, ["T"]), "a failure beside a skipped test invalidates", failed)

        before = w.leaves()
        plain = w.test("E/E.csproj", env={"NOTARO_FORCE": "true"})
        expect(plain.exit_code, 8 if platform == "mtp" else 0, "zero tests keep the exit code of the platform", plain)
        empty = w.wrapped("E/E.csproj")
        expect((parts(empty)["E"][0], w.leaves(), w.compositions()), ("noTests", before, 0), "zero tests are no evidence", empty)


@scenario("E07", platforms=["vstest"])
def reuse_is_visible_and_no_warning(tools, sdk, platform):
    with Case(tools, sdk, platform) as w:
        w.project("A").project("B", "mstest").solution("All", "A", "B").commit()
        w.test("All.slnx")
        for tty in (False, True):
            for options in (["-warnaserror"], ["-v:q"]) if tty else (["-warnaserror"],):
                result = w.test("All.slnx", *options, tty=tty)
                text = " ".join(result.output.split())
                expect((result.exit_code, result.executed, "A [" in text and "were not executed" in text), (0, {}, True), f"terminal {tty}, {options}", result)
                expect("warning" in text.lower().replace("0 warning(s)", ""), False, f"terminal {tty}, {options}, no warnings", result)
        # Without the hook, nobody can print in a terminal, so the tests run.
        (w.root / "Directory.Solution.targets").unlink()
        expect(names(w.test("All.slnx", tty=True).executed), ["A", "B"], "no hook in a terminal")


@scenario("E07", platforms=["mtp"])
def zero_test_exit_code_only_with_a_safe_plan(tools, sdk, platform):
    whole = sdk.startswith("11")
    with Case(tools, sdk, platform) as w:
        w.project("A").project("B", "mstest").project("E", "mstest", empty=True).project("P", "mstest", notaro=False)
        w.solution("All", "A", "B").solution("Empty", "A", "E").solution("Foreign", "A", "P").solution("OnlyEmpty", "E").commit()
        for solution in ("All", "Empty", "Foreign", "OnlyEmpty"):
            baseline = w.test(f"{solution}.slnx", env={"NOTARO_FORCE": "true"})
            expected = {"All": 0, "Empty": 0 if whole else 8, "Foreign": 0, "OnlyEmpty": 8}[solution]
            expect(baseline.exit_code, expected, f"{solution}, forced", baseline)
            warm = w.test(f"{solution}.slnx")
            expect(warm.exit_code, expected, f"{solution}, warm", warm)
            expect(names(warm.executed), {"All": [], "Empty": [], "Foreign": ["A", "P"] if whole else ["P"], "OnlyEmpty": []}[solution], f"{solution}, warm", warm)
        failed = w.test("All.slnx", env={"PROBE_A": "fail", "NOTARO_FORCE": "true"})
        expect(failed.exit_code, 2, "failure", failed)
        mixed = w.test("All.slnx", env={"PROBE_A": "fail"})
        expect((mixed.exit_code, names(mixed.executed)), (2, ["A"]), "a failing project beside a reused one", mixed)
        w.test("All.slnx")
        custom = w.test("All.slnx", env={"TESTINGPLATFORM_EXITCODE_IGNORE": "2"})
        expect((custom.exit_code, names(custom.executed)), (0, ["A", "B"] if whole else []), "the user's own policy", custom)
        no_plan = w.wrapped("All.slnx", "--no-build")
        expect((no_plan.exit_code, names(no_plan.executed)), (0, ["A", "B"]), "no plan", no_plan)


@scenario("E08")
def failures_that_say_nothing_about_the_tests(tools, sdk, platform):
    with Case(tools, sdk, platform) as w:
        w.project("A").project("B", "mstest").solution("All", "A", "B").commit()
        w.test("All.slnx")
        before = w.evidence()
        for mode in ("crash", "exit0"):
            for runner in (w.test, w.wrapped):
                result = runner("All.slnx", env={"PROBE_A": mode, "NOTARO_FORCE": "true"})
                expect(mode == "exit0" or result.exit_code != 0, True, f"{mode} is not a success", result)
                expect({v: r for v, r in w.evidence().items() if "/A.csproj" in v}, {v: r for v, r in before.items() if "/A.csproj" in v}, f"{mode} leaves evidence alone", result)
        w.write("B/Broken.cs", "not C#")
        for runner in (w.test, w.wrapped):
            broken = runner("All.slnx")
            expect((broken.exit_code != 0, "B" in names(broken.executed)), (True, False), "compile error", broken)
            expect([v for v, r in w.evidence().items() if "/B.csproj" in v and len(r) > 1], [], "no new evidence for the broken project", broken)
        (w.root / "B/Broken.cs").unlink()
        w.write("notaro.yaml", "this is not valid")
        invalid = w.test("All.slnx", "-warnaserror" if platform == "vstest" else "--no-progress")
        expect((invalid.exit_code, names(invalid.executed), "Notaro:" in invalid.output), (0, ["A", "B"], True), "a broken configuration does not stop standalone tests", invalid)
        expect(w.wrapped("All.slnx").exit_code, 2, "but it stops an explicit run")


@scenario("E08")
def interrupted(tools, sdk, platform):
    with Case(tools, sdk, platform) as w:
        w.project("A").project("B", "mstest").solution("All", "A", "B").commit()
        w.test("All.slnx")
        before = w.evidence()
        for prefix in ([], [tools.notaro, "run", "--force", "--"]):
            environment = w.env | {"PROBE_A": "hang", "NOTARO_FORCE": "true"}
            process = subprocess.Popen([str(c) for c in [*prefix, *w.test_command("All.slnx")]], cwd=w.root, env=environment, stdout=subprocess.PIPE, stderr=subprocess.STDOUT, **system.SESSION)
            deadline = time.monotonic() + 90
            while not any(d.name.startswith("A@") for d in w.markers.iterdir()) and time.monotonic() < deadline:
                time.sleep(0.1)
            system.interrupt(process)
            process.communicate(timeout=60)
            expect(process.returncode != 0, True, "interrupted")
            time.sleep(1)
            expect(system.processes_about(w.root), [], "no process is left")
            expect({v: r for v, r in w.evidence().items() if "/A.csproj" in v}, {v: r for v, r in before.items() if "/A.csproj" in v}, "evidence is untouched")
            w.executed()


@scenario("E08")
def incompatible_or_missing_coordinator(tools, sdk, platform):
    with Case(tools, sdk, platform) as w:
        w.project("A").commit()
        descriptor = {"version": 1, "endpoint": f"unix:{w.base}/nobody", "root": str(w.root), "config": None, "workingDirectory": str(w.root), "arguments": w.test_command("A/A.csproj"), "force": False, "attester": "x"}
        for version in (1, 2):
            result = w.test("A/A.csproj", env={"NOTARO_INVOCATION": json.dumps(descriptor | {"version": version})})
            expect((result.exit_code, names(result.executed), w.leaves()), (0, ["A"], []), f"version {version}: tests run and no second engine starts", result)


@scenario("E09")
def identity_and_options(tools, sdk, platform):
    with Case(tools, sdk, platform) as w:
        older = "net9.0" if sdk.startswith("10") else "net10.0"
        w.project("M", "mstest", frameworks=[older, w.framework]).project("A").solution("All", "M", "A").commit()
        cold = w.test("All.slnx")
        expect((cold.exit_code, len(cold.executed), len(w.leaves())), (0, 3, 3), "one part per target framework", cold)
        expect(w.test("All.slnx").executed, {}, "warm")
        one = w.test("M/M.csproj", "-f", w.framework)
        expect((one.exit_code, one.executed), (0, {}), "one framework of a project uses the same evidence", one)
        expect(w.test(None if platform == "vstest" else "A/A.csproj", cwd=w.root / "A" if platform == "vstest" else None).executed, {}, "project from its own folder")
        release = w.test("A/A.csproj", "-c", "Release")
        expect(names(release.executed), ["A"], "another configuration", release)
        expect(names(w.test("A/A.csproj", "-p:Extra=1").executed), ["A"], "another build property")
        before = w.evidence()
        selection = {"vstest": ["--filter", "One"], "mtp": ["--filter-method", "*One"]}[platform]
        for runner in (w.test, w.wrapped):
            filtered = runner("A/A.csproj", *selection)
            expect((filtered.exit_code, list(filtered.executed.values())), (0, [1]), "a filter runs its selection", filtered)
            failed = runner("A/A.csproj", *selection, env={"PROBE_A": "fail"})
            expect(failed.exit_code != 0, True, "a filter that fails", failed)
        expect(w.evidence(), before, "a filter does not touch evidence")
        if platform == "vstest":
            w.write("filter.runsettings", "<RunSettings><RunConfiguration><TestCaseFilter>One</TestCaseFilter></RunConfiguration></RunSettings>")
            w.commit()
            count = len(w.leaves())
            w.test("A/A.csproj", "--settings", "filter.runsettings")
            expect(len(w.leaves()), count, "a filter in the run settings")


LATE = {"vstest": "<VSTestSetting>$(MSBuildProjectDirectory)/late.runsettings</VSTestSetting>", "mtp": "<TestingPlatformCommandLineArguments>$(TestingPlatformCommandLineArguments) --no-progress</TestingPlatformCommandLineArguments>"}


@scenario("E09")
def settings_changed_by_a_target_after_the_description(tools, sdk, platform):
    with Case(tools, sdk, platform) as w:
        hook = {"vstest": 'AfterTargets="Build"', "mtp": 'BeforeTargets="ComputeRunArguments"'}[platform]
        w.project("A", "mstest").solution("All", "A")
        w.write("A/late.runsettings", "<RunSettings><RunConfiguration><MaxCpuCount>1</MaxCpuCount></RunConfiguration></RunSettings>")
        w.write("A/A.csproj", (w.root / "A/A.csproj").read_text().replace("</Project>", f"""<Target Name="_Late" {hook} Condition="'$(LATE)' == 'true'"><PropertyGroup>{LATE[platform]}</PropertyGroup></Target></Project>"""))
        w.commit()
        for target in ("All.slnx", "A/A.csproj"):
            for runner in (w.test, w.wrapped):
                before = w.evidence()
                late = runner(target, env={"LATE": "true"})
                expect((late.exit_code, names(late.executed), w.leaves()), (0, ["A"], [f"A[{w.framework}]"] if before else []), f"{target}: tests run, without evidence for the declared settings", late)
                expect({k: v for k, v in w.evidence().items() if "framework=" in k}, {k: v for k, v in before.items() if "framework=" in k}, f"{target}: evidence is untouched", late)
            expect("settings of its test run changed" in w.test(target, env={"LATE": "true"}).output, True, "the reason is shown")
            w.test(target)
            expect(w.test(target).executed, {}, f"{target}: the declared settings are reused")


@scenario("E10")
def manifest(tools, sdk, platform):
    with Case(tools, sdk, platform) as w:
        w.project("A").project("P", "mstest", notaro=False).project("B", "mstest").solution("All", "A", "B").solution("Foreign", "A", "P")
        w.write("Filter.slnf", json.dumps({"solution": {"path": "All.slnx", "projects": ["A/A.csproj"]}}))
        w.write("twice.sh", "set -e\n" + (" ".join(w.test_command("All.slnx")) + "\n") * 2)
        w.write("once.sh", " ".join(w.test_command("All.slnx")) + "\n")
        w.commit()
        foreign = w.wrapped("Foreign.slnx")
        expect((foreign.exit_code, foreign.report["validation"]["composition"], sorted(parts(foreign))), (0, "incomplete", ["A"]), "an uninstrumented project", foreign)
        selected = w.wrapped("Filter.slnf")
        expect((selected.exit_code, selected.report["validation"]["composition"], sorted(parts(selected))), (0, "registered", ["A"]), "solution filter", selected)
        count = w.compositions()
        for script, runs in (("once.sh", 1), ("twice.sh", 2)):
            result = w.notaro("run", "--", system.BASH, script)
            occurrences = [p["partId"] for p in result.report["validation"]["parts"]]
            expect((result.exit_code, result.report["validation"]["composition"], len(set(occurrences))), (0, "incomplete", 2 * runs), f"{script} is more than its tests", result)
        expect((w.compositions(), len(w.leaves())), (count, 2), "no structure for a script, but independent evidence")
