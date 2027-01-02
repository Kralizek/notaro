"""Domain execution: execution, composition, participation and reports."""
import hashlib, json, os, pathlib, re, sys, time

import system
from harness import CHILD, PROVIDERS, REPOSITORY, SDKS, WITHOUT_SERVER, Shell, Workspace
from run import expect, generic, scenario, unit
from scenarios_fingerprints import PLUGIN, codes
from system import SH


def node(r):
    v = r.report["validation"]
    return v["verification"], v["execution"], v["evidence"]


def until(condition, what, seconds=30):
    deadline = time.monotonic() + seconds
    while not condition():
        if time.monotonic() > deadline:
            raise AssertionError(f"timeout: {what}")
        time.sleep(0.02)


unit("operational-errors-without-evidence", "Notaro.Cli.Tests", "Operational_errors_outrank_the_result_of_the_child", "A_child_that_is_killed_has_no_result", "Cancellation_ends_the_child_and_still_reports", "Cancellation_ends_the_program_of_an_input", "A_provider_that_breaks_during_the_command_fails_only_the_invocation", frameworks=("net11.0",))
unit("build-failures-and-protocol-errors", "Notaro.Cli.Tests", "Protocol_violations_fail_the_invocation_but_not_the_child", "A_failing_command_keeps_the_evidence_of_its_successful_parts", "Skips_and_ineligible_failures_keep_earlier_evidence_but_real_failures_remove_it", frameworks=("net11.0",))
unit("whole-command-reuse", "Notaro.Cli.Tests", "A_fully_verified_structure_replaces_the_command_under_every_policy", "Parts_get_their_own_evidence_and_the_command_only_a_structure", frameworks=("net11.0",))
unit("composition-verification", "Notaro.Engine.Tests", "A_composition_is_verified_only_through_all_of_its_parts", "Disabled_parts_prevent_verification_without_being_looked_up", "A_composition_and_its_parts_are_judged_for_the_same_state", "Cycles_are_errors_and_can_be_replaced", "Malformed_structures_are_rejected", "Portable_paths_are_normalized_and_contained")
unit("outer-command-failure", "Notaro.Cli.Tests", "Obsolete_evidence_for_the_whole_command_is_removed", "Obsolete_evidence_is_removed_even_when_inputs_change_or_the_run_is_cancelled", "Unproven_parts_never_create_any_evidence", frameworks=("net11.0",))
unit("command-identity-and-aliases", "Notaro.Engine.Tests", "The_documented_command_vector_is_pinned", "Alias_identities_match_the_golden_vectors", "Commands_match_aliases_exactly_or_with_one_permitted_prefix", "Ambiguous_aliases_need_an_explicit_choice")
unit("nested-and-retried-invocations", "Notaro.Cli.Tests", "Retried_requests_are_idempotent", "A_retried_later_declaration_gets_its_first_answer", "Retries_repeat_no_diagnostic_and_may_differ_in_them", "Repeated_executions_are_separate_and_a_later_failure_counts", "A_nested_wrapper_is_rejected_and_prevents_evidence_for_the_outer_command", frameworks=("net11.0",))
unit("lifecycle-events", "Notaro.Cli.Tests", "Events_describe_the_invocation_in_order", "Concurrent_invocations_append_whole_events_to_one_file", frameworks=("net11.0",))
unit("machine-readable-reports", "Notaro.Cli.Tests", "Reports_match_their_schema", "Invalid_command_lines_still_produce_a_requested_json_report", "The_documented_command_line_is_the_implemented_one", "Every_reported_state_is_documented", "Json_is_the_only_standard_output_and_never_styled", frameworks=("net11.0",))
unit("machine-readable-reports", "Notaro.Cli.Tests", "Diagnostics_of_integrations_belong_to_the_invocation_or_to_one_occurrence", "Diagnostics_of_integrations_change_no_outcome", "A_rejected_request_tells_nothing", "Odd_diagnostics_are_bounded_and_cannot_disturb_a_terminal", "Text_names_the_parts_of_one_diagnostic_once", frameworks=("net11.0",), about="integrations")
unit("machine-readable-reports", "Notaro.Engine.Tests", "An_older_coordinator_reads_everything_except_the_diagnostics", "Requests_of_an_older_integration_have_no_diagnostics")


@generic("command-evidence-and-reuse")
def cold_then_warm(tools):
    with Shell(tools) as w:
        cold = w.notaro("verify")
        expect((cold.exit_code, cold.executed, node(cold)), (1, 0, ("missing", "notStarted", "notAttempted")), "cold verify", cold)
        first = w.notaro("run", env={"NOTARO_ATTESTER": "first"})
        expect((first.exit_code, first.executed, node(first)), (0, 1, ("missing", "succeeded", "created")), "cold run", first)
        warm, verified = w.notaro("run", env={"NOTARO_ATTESTER": "second"}), w.notaro("verify")
        expect((warm.exit_code, warm.executed, node(warm)), (0, 0, ("verified", "reused", "unchanged")), "warm run", warm)
        expect((verified.exit_code, verified.executed), (0, 0), "warm verify", verified)
        expect((warm.report["validation"]["attestation"], warm.report["validation"]["attestation"]["attester"]), (verified.report["validation"]["attestation"], "first"), "original provenance", warm)


@generic("forced-and-failed-execution")
def forced_failed_and_changed(tools):
    with Shell(tools) as w:
        w.write("../result", "0")
        child = ("outside", str(w.base / "result"))
        w.notaro("run", child=child)
        for options, env in ((["--force"], {}), ([], {"NOTARO_FORCE": "true"})):
            forced = w.notaro("run", *options, child=child, env=env)
            expect((forced.exit_code, forced.executed, node(forced)[1:]), (0, 1, ("succeeded", "created")), "forced", forced)
        w.write("../result", "3")
        failed = w.notaro("run", "--force", child=child)
        expect((failed.exit_code, failed.report["childExitCode"], node(failed)[1:]), (1, 3, ("failed", "invalidated")), "failure", failed)
        expect("attestation" in failed.report["validation"], False, "a failure is no evidence")
        w.write("../result", "0")
        expect(w.notaro("verify", child=child).exit_code, 1, "invalidated")
        expect((w.notaro("run", child=child).executed, w.notaro("verify", child=child).exit_code), (1, 0), "a fresh success restores")

        before = {p: p.read_bytes() for p in w.envelopes()}
        expect(len(before), 1, "one envelope for one validation")
        for code, expected in (("0", 3), ("4", 1)):
            changed = w.notaro("run", child=("append", "source.txt", code))
            expect((changed.exit_code, node(changed)[2]), (expected, "inputsChanged"), "inputs changed", changed)
        expect({p: p.read_bytes() for p in w.envelopes()}, before, "neither the old nor the new inputs get an event")


@generic("operational-errors-without-evidence")
def no_misleading_evidence(tools):
    with Shell(tools) as w:
        missing = w.notaro("run", command=["notaro-regression-no-such-command"])
        expect((missing.exit_code, node(missing)[1]), (2, "notStarted"), "start failure", missing)
        w.notaro("run", child=("kill",))
        killed = w.notaro("run", child=("kill",))
        expect((killed.exit_code, killed.executed, node(killed)[1:]), (2, 1, ("aborted", "notAttempted")), "killed", killed)

        process = w.start("run", child=("wait", str(w.base / "go")))
        until((w.base / "go.started").exists, "child started")
        system.cancel(process)
        cancelled = w.finish(process)
        expect((cancelled.exit_code, node(cancelled)[1], codes(cancelled)[0]), (2, "aborted", "invocation.cancelled"), "cancelled", cancelled)

        # The store can be read but does not take the result.
        w.configure(store={"kind": "plugin", "settings": {"command": [sys.executable, "-c", "import json,sys; r=json.load(sys.stdin); print(json.dumps({'version':1,'lookups':{f:{'revision':'1','record':None} for f in r['fingerprints']}})) if r['operation']=='find' else sys.exit(1)"]}})
        for code, evidence in (("0", 0), ("5", 5)):
            r = w.notaro("run", "--preserve-exit-code", child=("exit", code))
            expect((r.exit_code, r.executed, r.report["childExitCode"], r.report["validation"]["evidence"]), (2, 1, evidence, "error"), "persistence failure", r)


@generic("command-identity-and-aliases")
def identities(tools):
    with Shell(tools) as w:
        expected = "command:sha256:e999a349e95516483fff7cbb4a20a4fd5df77cda936314a408f95b1db89cf618"
        r = w.notaro("verify", command=["dotnet", "test"])
        expect(r.report["validation"]["identity"], expected, "documented vector", r)
        secret = w.notaro("run", "--events-output", w.base / "events", child=("print", "secret-argument"))
        stored = "".join(p.read_text() for p in w.envelopes()) + (w.base / "events").read_text() + json.dumps(secret.report)
        expect("secret-argument" in stored, False, "arguments are not recorded")

        def alias(name="t", **changes):
            w.configure(aliases={name: {"command": ["a", "b"], "optionalPrefixes": [["bash"]]} | changes})
            return w.notaro("verify", command=["a", "b"]).report["validation"]["identity"]

        original = alias()
        expect(w.notaro("verify", command=["bash", "a", "b"]).report["validation"]["identity"], original, "optional prefix")
        for command in (["bash", "bash", "a", "b"], ["a", "b", "c"], ["a"]):
            expect(w.notaro("verify", command=command).report["validation"]["identity"].startswith("command:"), True, f"{command} is not the alias")
            expect(w.notaro("run", "--alias", "t", command=command).exit_code, 2, f"{command} with the explicit alias")
        expect(alias(), original, "unchanged definition")
        others = [alias("u"), alias(optionalPrefixes=[["sh"]])]
        w.configure(aliases={"t": {"command": ["a", "c"]}})
        others.append(w.notaro("verify", command=["a", "c"]).report["validation"]["identity"])
        expect(len({original, *others}), 4, "every change of the definition is another identity")


@generic("machine-readable-reports")
def reports_and_streams(tools):
    with Shell(tools) as w:
        arguments = ["", "a b", "--force", "--", "--format", "$HOME", "é", "line\nbreak"]
        r = w.notaro("run", child=("print", *arguments))
        expect((r.exit_code, json.dumps(arguments) in r.output, "child error output" in r.output), (0, True, True), "exact arguments, output on standard error", r)
        expect(re.fullmatch(r"\d{4}-\d\d-\d\dT[\d:.]+(Z|\+00:00)", r.report["validation"]["attestation"]["executedAt"] if "attestation" in r.report["validation"] else w.notaro("verify", child=("print", *arguments)).report["validation"]["attestation"]["executedAt"]) is not None, True, "UTC", r)
        invalid = w.notaro("run", "--no-such-option")
        expect((invalid.exit_code, invalid.executed, invalid.report["outcome"]), (2, 0, "error"), "invalid arguments", invalid)
        text = json.dumps(r.report)
        for hidden in ("revision", str(w.base), "line\\nbreak", "NOTARO_"):
            expect(hidden in text, False, f"{hidden} is not reported", r)


@generic("lifecycle-events")
def event_stream(tools):
    with Shell(tools) as w:
        events, result = w.base / "events", w.base / "result"
        child = ("outside", str(result))

        def types(verb, *options, code="0"):
            result.write_text(code)
            events.unlink(missing_ok=True)
            r = w.notaro(verb, *options, "--events-output", events, child=child)
            documents = [json.loads(l) for l in events.read_text().splitlines()]
            expect([d["metadata"]["sequence"] for d in documents], list(range(1, len(documents) + 1)), "sequence")
            expect({d["source"]["id"] for d in documents}, {r.report["invocationId"]}, "one invocation")
            return [d["type"].split(".", 1)[1] if d["type"].startswith("validation") else d["type"] for d in documents]

        end = "invocation.completed"
        expect(types("run"), ["verified", "executed", "attestation.created", end], "fresh")
        expect(types("run"), ["verified", "reused", end], "reuse")
        expect(types("run", "--force", code="1"), ["executed", "attestation.invalidated", end], "failure")
        expect(types("verify"), ["verified", end], "miss")
        w.share()
        expect((types("publish"), types("refresh")), (["store.published", end], ["store.refreshed", end]), "synchronization")

        # A failure that this run did not see arrives in between.
        go = w.base / "go"
        process = w.start("run", "--events-output", events, child=("wait", str(go)))
        until((w.base / "go.started").exists, "child started")
        go.write_text("1")
        w.finish(process)
        (w.base / "go.started").unlink(); go.unlink(); events.unlink()
        process = w.start("run", "--events-output", events, child=("wait", str(go)))
        until((w.base / "go.started").exists, "child started")
        other = w.base / "go"
        second = w.start("run", child=("wait", str(go)))
        until(lambda: len(list((w.markers / "child").iterdir())) == 2, "second child started")
        system.cancel(second); second.communicate(timeout=30)
        other.write_text("0")
        expect(w.finish(process).exit_code, 0, "undisturbed by a cancelled one")

        pipe = system.Pipe(w.base)
        r = w.notaro("verify", "--events-output", pipe.path)
        expect(len(pipe.finish()), 2, "named pipe", r)
        r = w.notaro("run", "--events-output", w.base / "missing/events")
        expect((r.exit_code, r.executed), (2, 0), "an unusable destination", r)
        r = w.notaro("run", "--events-output", "/dev/full" if system.NAME == "linux" else system.Pipe(w.base, breaks=True).path)
        expect((r.exit_code, codes(r)), (0, ["events.delivery"]), "a broken destination", r)


class Native:
    """Two test projects behind a script, which is the wrapped command."""

    def __init__(self, tools, sdk, platform, script="", **configuration):
        self.w = w = Workspace(tools, sdk, platform)
        w.project("A").project("B", "mstest").solution("All", "A", "B")
        w.write("test.sh", f"{' '.join(w.test_command('All.slnx'))}\n{script}")
        w.write("notaro.yaml", json.dumps({"version": 1, "root": True, "inputs": {"source": {"kind": "git"}, "platform": {"kind": "platform"}}, "store": {"kind": "git"}} | configuration))
        w.commit()

    def __enter__(self):
        return self.w

    def __exit__(self, *_):
        self.w.close()


def scripted(w, *options, verb="run", **kwargs):
    return w.notaro(verb, *options, "--", SH, "test.sh", **kwargs)


@scenario("build-failures-and-protocol-errors")
def build_failure(tools, sdk, platform):
    with Native(tools, sdk, platform) as w:
        w.wrapped("All.slnx")
        w.write("B/Broken.cs", "not C#")
        r = w.wrapped("All.slnx")
        expect((r.exit_code, r.report["childExitCode"] != 0, "B@" in str(r.executed)), (1, True, False), "build failure", r)
        expect([p["evidence"] for p in r.report["validation"]["parts"] if "/B." in p["identity"] or p["identity"].split(";")[0].endswith("B.csproj") if p["evidence"] in ("invalidated", "created")], [], "nothing is invented for tests that never ran", r)


@scenario("whole-command-reuse")
def a_verified_composition_replaces_its_command(tools, sdk, platform):
    with Native(tools, sdk, platform) as w:
        command, assembly = w.test_command("All.slnx"), w.root / "A/bin/Debug" / w.framework / "A.dll"
        started = lambda r: "childExitCode" in r.report
        w.test("A/A.csproj")
        expect(w.notaro("verify", "--", *command).exit_code, 1, "evidence of one project is no evidence for the command")
        mixed = w.notaro("run", "--", *command)
        expect((started(mixed), list(mixed.executed), mixed.report["validation"]["composition"]), (True, [f"B@{w.framework}"], "registered"), "the command starts, one project is reused", mixed)
        verified = w.notaro("verify", "--", *command)
        expect((verified.exit_code, verified.executed, [p["verification"] for p in verified.report["validation"]["parts"]]), (0, {}, ["verified"] * 2), "verify checks every part", verified)
        assembly.unlink()
        whole = w.notaro("run", "--", *command)
        expect((started(whole), whole.exit_code, whole.executed, node(whole)[1], assembly.exists()), (False, 0, {}, "reused", False), "nothing starts, and nothing is built or restored", whole)
        native = w.test("All.slnx")
        expect((native.executed, assembly.exists()), ({}, True), "a plain 'dotnet test' builds and reuses each project", native)
        forced = w.notaro("run", "--force", "--", *command)
        expect((started(forced), len(forced.executed)), (True, 2), "forced", forced)
        w.test("A/A.csproj", env={"NOTARO_FORCE": "true", "PROBE_A": "fail"})
        expect(w.notaro("verify", "--", *command).exit_code, 1, "a structure without all of its evidence")
        again = w.notaro("run", "--", *command)
        expect((again.exit_code, started(again), list(again.executed)), (0, True, [f"A@{w.framework}"]), "only the missing part runs", again)
        w.write("notaro.yaml", (w.root / "notaro.yaml").read_text().replace('"root"', '"compositionReuse": true, "root"', 1))
        removed = w.notaro("run", "--", *command)
        expect((removed.exit_code, removed.executed, codes(removed)), (2, {}, ["configuration.invalid"]), "the former setting is rejected", removed)


@scenario("whole-command-reuse")
def variables_that_a_skipped_command_cannot_notice(tools, sdk, platform):
    """Nobody evaluates the project when the whole command is skipped. Only a declared variable counts then."""
    # With MTP, the SDK itself tests the Debug build although this variable says Release: SDK 10 always, SDK 11 for another spelling.
    name, broken, good = ("Configuration", "Release", "Debug") if platform == "vstest" else ("DefineConstants", "BROKEN", "OTHER")
    with Native(tools, sdk, platform) as w:
        # A solution builds projects that it does not list in their default configuration.
        w.solution("All", "A", "B", "Lib")
        w.write("Lib/Shared.cs", "public static class Shared {\n#if BROKEN || !DEBUG\n  public static string Value => throw new System.Exception(Text);\n#else\n  public static string Value => Text;\n#endif\n  public const string Text = \"old\"; }\n")

        def seen(value=None, *options, runner=w.wrapped, upper=None):
            r = runner("All.slnx", *options, env=WITHOUT_SERVER | {k: v for k, v in ((name, value), (name.upper(), upper)) if v is not None})
            return ("passed" if r.exit_code == 0 else "failed" if r.exit_code == 1 or r.report is None else codes(r)[0]) + (", executed" if r.executed else "")

        def declare(**settings):
            w.write("notaro.yaml", json.dumps({"version": 1, "root": True, "store": {"kind": "git"}, "inputs": {"source": {"kind": "git"}} | ({"build": {"kind": "environment", "settings": settings}} if settings else {})}))

        ran, reused, failed = "passed, executed", "passed", "failed, executed"
        declare()
        expect([seen(), seen()], [ran, reused], "undeclared")
        expect(seen(broken), reused, "the documented trade-off: this success is wrong")
        expect(seen(None, "-c", "Release"), failed, "options are part of the command")
        if platform == "vstest":
            expect(seen(broken, runner=w.test), failed, "without the wrapper, the package notices the configuration")

        declare(variables=[name])
        expect([seen(), seen(broken), seen()], [ran, failed, reused], "declared")
        expect([seen(""), seen("")], [ran, reused], "empty is not unset")
        expect(seen(upper=broken), failed if system.WINDOWS else reused, "another spelling is another variable, except on Windows")

        declare(variables=[name], ignoreCase=True)
        expect([seen(), seen(broken), seen(upper=broken), seen()], [ran, failed, failed, reused], "declared, in any spelling")
        expect([seen(good), seen(upper=good)], [ran, reused], "the same value in another spelling")
        if not system.WINDOWS:
            expect(seen(good, upper=broken), "input.failed", "different values")


@scenario("whole-command-reuse", sdks=SDKS[:1])
def an_sdk_that_a_skipped_command_cannot_notice(tools, sdk, platform):
    """The selection of the SDK lies outside the repository here, so it is no input unless it is declared."""
    with Native(tools, sdk, platform) as w:
        selection = json.loads((w.root / "global.json").read_text())
        (w.root / "global.json").unlink()
        own = {"source": {"kind": "git"}, "sdk": {"kind": "executable", "settings": {"command": ["dotnet", "--version"], "workingDirectory": "root"}}}
        for inputs, expected in (({"source": {"kind": "git"}}, 0), (own, 2)):
            w.write("notaro.yaml", json.dumps({"version": 1, "root": True, "store": {"kind": "git"}, "inputs": inputs}))
            for version, executed in zip(SDKS, (2, expected)):
                (w.base / "global.json").write_text(json.dumps(selection | {"sdk": {"version": version}}))
                r = w.wrapped("All.slnx")
                expect((r.exit_code, len(r.executed)), (0, executed), f"SDK {version}, inputs {list(inputs)}", r)
        (w.base / "global.json").write_text(json.dumps(selection | {"sdk": {"version": SDKS[0]}}))


@scenario("outer-command-failure")
def outer_failure_after_successful_tests(tools, sdk, platform):
    with Native(tools, sdk, platform, script='[ -z "$OUTER" ]\n') as w:
        first = scripted(w, env={"OUTER": "fail"})
        expect((first.exit_code, first.report["childExitCode"], len(w.leaves()), w.compositions()), (1, 1, 2, 0), "the parts keep their evidence", first)
        second = scripted(w)
        expect((second.exit_code, second.executed, second.report["integration"]["participation"]), (0, {}, "observed"), "parts are reused", second)
        expect(scripted(w, verb="verify").exit_code, 1, "no evidence for the script itself")


@scenario("native-participation-policy")
def integration_policies(tools, sdk, platform):
    with Native(tools, sdk, platform) as w:
        command = w.test_command("All.slnx")
        w.write("silent.sh", "true\n")
        for policy, expected in (("optional", (0, "created", [])), ("expected", (0, "notAttempted", ["integration.silent"])), ("required", (2, "notAttempted", ["integration.silent"]))):
            r = w.notaro("run", "--force", "--integration", policy, "--", SH, "silent.sh")
            expect((r.exit_code, r.report["validation"]["evidence"], codes(r)), expected, f"silence, {policy}", r)
        for policy, expected in (("optional", 0), ("expected", 1), ("required", 1)):
            expect(w.notaro("verify", "--integration", policy, "--", SH, "silent.sh").exit_code, expected, f"generic evidence, {policy}")
        for policy in ("optional", "expected", "required"):
            r = w.notaro("run", "--force", "--integration", policy, "--", *command)
            expect((r.exit_code, r.report["integration"]), (0, {"policy": policy, "participation": "observed"}), f"participation, {policy}", r)
        settings = json.loads((w.root / "notaro.yaml").read_text())
        for policy in ("optional", "expected", "required"):
            expect("childExitCode" in w.notaro("run", "--integration", policy, "--", *command).report, False, f"a verified structure, {policy}")
        w.write("notaro.yaml", json.dumps(settings | {"integration": "expected", "aliases": {"s": {"command": [SH, "silent.sh"], "integration": "required"}}}))
        seen = [w.notaro("run", *o, "--", SH, s).report["integration"]["policy"] for o, s in (([], "test.sh"), ([], "silent.sh"), (["--integration", "optional"], "silent.sh"))]
        expect(seen, ["expected", "required", "optional"], "explicit, alias, workspace")


@scenario("nested-and-retried-invocations")
def nested_and_repeated(tools, sdk, platform):
    with Native(tools, sdk, platform) as w:
        inner = " ".join(w.test_command("All.slnx"))
        w.write("nested.sh", f"'{tools.notaro}' run -- {inner} || true\n")
        nested = w.notaro("run", "--", SH, "nested.sh")
        expect((nested.report["validation"]["evidence"] in ("created", "unchanged"), w.compositions()), (False, 0), "no evidence for a command around another wrapper", nested)
        w.write("twice.sh", f"PROBE_A= {inner}\nPROBE_A=fail {inner} || true\n")
        r = w.notaro("run", "--force", "--", SH, "twice.sh")
        expect((r.exit_code, len({p['partId'] for p in r.report['validation']['parts']}), w.compositions()), (0, 4, 0), "separate executions", r)
        expect("A" in str(w.leaves()), False, "the later failure removes the success")


@scenario("reuse-restores-no-outputs")
def outputs_need_an_execution(tools, sdk, platform):
    with Native(tools, sdk, platform) as w:
        results = lambda: len(list(w.root.rglob("*.trx")))
        options = ["--logger", "trx"] if platform == "vstest" else []
        w.test("All.slnx", *options)
        fresh = results()
        warm = w.test("All.slnx", *options)
        expect((warm.executed, results()), ({}, fresh), "reuse creates no file", warm)
        forced = w.test("All.slnx", *options, env={"NOTARO_FORCE": "true"})
        expect((len(forced.executed), results()), (2, 2 * fresh), "force does", forced)
        if platform == "vstest":
            expect(fresh, 2, "reports of the first run")
        # Nobody could report a reuse in this terminal, so the evidence may only be renewed.
        if platform == "vstest":
            (w.root / "Directory.Solution.targets").unlink()
            w.test("A/A.csproj")
            expect(len(w.test("A/A.csproj", tty=True).executed) in (0, 1), True, "terminal")
