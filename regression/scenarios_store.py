"""Domain store: store state, concurrency and durability."""
import json, os, pathlib, time

from harness import Shell
from run import expect, generic, unit
from scenarios_execution import node, until
from scenarios_fingerprints import codes

unit("failures-block-delayed-success", "Notaro.Engine.Tests", "A_delayed_success_does_not_revive_an_unseen_failure", "A_stale_removal_always_adds_its_event")
unit("concurrent-outcome-reconciliation", "Notaro.Engine.Tests", "Retrying_one_operation_keeps_its_result_and_adds_nothing", "A_delayed_success_does_not_revive_an_unseen_failure")
unit("composition-precedence", "Notaro.Engine.Tests", "A_direct_record_never_replaces_a_composition_nor_survives_its_retired_claim", "Equivalent_concurrent_claims_keep_the_composition")
unit("conflicting-structures-across-clones", "Notaro.Engine.Tests", "Three_clones_with_incompatible_structures_leave_no_record_in_any_order")
unit("idempotent-composition-registration", "Notaro.Engine.Tests", "Registering_the_current_structure_again_changes_nothing_but_after_a_change_it_is_a_new_claim")
unit("revision-token-validation", "Notaro.Engine.Tests", "Observing_an_unknown_event_is_an_error", "One_event_ID_with_two_payloads_is_corruption", "Revisions_are_bound_to_their_store_and_fingerprint")
unit("revision-token-validation", "Notaro.Engine.IntegrationTests", "Observations_work_across_store_instances", "Foreign_and_malformed_revisions_are_errors")
unit("store-state-model", "Notaro.Engine.Tests", "Random_histories_match_the_oracle", "All_short_histories_of_two_clones_match_the_oracle", "The_oracle_detects_a_join_that_ignores_unseen_events")
unit("contending-and-killed-writers", "Notaro.Engine.IntegrationTests", "Contending_writers_lose_nothing", "Killed_writers_lose_no_acknowledged_invalidation")
unit("store-namespaces", "Notaro.Engine.IntegrationTests", "Worktrees_and_new_remote_urls_share_a_store_but_other_namespaces_do_not")
unit("long-lived-and-damaged-stores", "Notaro.Engine.IntegrationTests", "Damaged_envelopes_and_lost_events_are_errors_and_temporary_files_are_ignored")


class Waiting:
    """A run whose child has started and ends when it is told to."""

    def __init__(self, w, gate, *options):
        self.w, self.gate = w, gate
        started = pathlib.Path(f"{gate}.started")
        started.unlink(missing_ok=True)
        self.process = w.start("run", *options, child=("wait", str(gate)))
        until(started.exists, "child started")
        started.unlink()

    def end(self, code):
        self.gate.write_text(str(code))
        result = self.w.finish(self.process)
        self.gate.unlink()
        return result


@generic("failures-block-delayed-success")
def delayed_success_after_failures_in_two_clones(tools):
    with Shell(tools) as w:
        gate = w.base / "gate"
        w.share()
        clones = [w.clone("b"), w.clone("c")]
        for c in clones:
            expect(node(Waiting(c, gate, "--force").end(1))[1:], ("failed", "invalidated"), "an independent failure always leaves its event")
        delayed = Waiting(w, gate)
        for c in clones:
            expect(c.notaro("publish").exit_code, 0, "publish")
        expect(w.notaro("refresh").exit_code, 0, "refresh during the run")
        late = delayed.end(0)
        expect((late.exit_code, late.report["validation"]["evidence"]), (0, "superseded"), "a success that has not seen the failures", late)
        verify = lambda c: c.notaro("verify", child=("wait", str(gate))).exit_code
        expect(verify(w), 1, "no evidence")
        expect(Waiting(w, gate).end(0).report["validation"]["evidence"], "created", "a fresh success has seen them")
        w.notaro("publish")
        for c in clones:
            c.notaro("refresh")
        expect([verify(c) for c in (w, *clones)], [0, 0, 0], "everywhere")


@generic("concurrent-outcome-reconciliation")
def concurrent_success_and_failure(tools):
    with Shell(tools) as w:
        verify = lambda: w.notaro("verify", child=("wait", "same")).exit_code

        def cross(*codes):
            """Runs of one validation that have all started before the first ends. They end in the given order."""
            gates = [w.base / f"gate{i}" for i in range(len(codes))]
            runs = []
            for gate in gates:
                gate.unlink(missing_ok=True)
                runs.append(w.start("run", "--force", child=("wait", "same"), env={"PROBE_GATE": str(gate)}))
                until(pathlib.Path(f"{gate}.started").exists, "child started")
                pathlib.Path(f"{gate}.started").unlink()
            results = []
            for gate, run_, code in zip(gates, runs, codes):
                gate.write_text(str(code))
                results.append(w.finish(run_).report["validation"]["evidence"])
            return results

        expect((cross(0, 0), verify()), (["created", "created"], 0), "two successes")
        expect((cross(1, 0), verify()), (["invalidated", "superseded"], 1), "a success that has not seen the failure")
        expect((cross(0, 1), verify()), (["created", "invalidated"], 1), "a failure that has not seen the success")
        expect((cross(1, 0, 1, 0), verify()), (["invalidated", "superseded", "invalidated", "superseded"], 1), "several of both")
        expect((cross(0), verify()), (["created"], 0), "a later success restores")


@generic("contending-and-killed-writers")
def many_processes(tools):
    with Shell(tools) as w:
        for same in (True, False):
            processes = [w.start("run", "--force", child=("print", "x" if same else str(i))) for i in range(32)]
            results = [p.communicate(timeout=100) and p.returncode for p in processes]
            expect(results, [0] * 32, f"32 writers, same key {same}")
        expect(w.notaro("verify", child=("print", "x")).exit_code, 0, "same key")
        expect([w.notaro("verify", child=("print", str(i))).exit_code for i in range(32)], [0] * 32, "every key")
        refs = w.git("for-each-ref", "refs/notaro")
        expect(refs, "", "no Git ref per local write")


@generic("store-namespaces")
def urls_worktrees_and_namespaces(tools):
    with Shell(tools) as w:
        result = w.base / "result"
        child = ("outside", str(result))
        result.write_text("0")
        w.notaro("run", child=child)
        w.share()
        expect(w.notaro("verify", child=child).exit_code, 0, "adding the remote keeps the evidence")
        w.notaro("publish")
        result.write_text("1")
        w.notaro("run", "--force", child=child)
        w.git("remote", "set-url", "origin", (w.base / "origin.git").as_uri())
        expect((w.notaro("refresh").exit_code, w.notaro("verify", child=child).exit_code), (0, 1), "the unpublished failure survives another URL")

        w.git("worktree", "add", "-q", w.base / "tree", "-b", "tree")
        w.notaro("run", child=("exit", "0"))
        expect(w.notaro("verify", child=("exit", "0"), cwd=w.base / "tree").exit_code, 0, "worktrees share the store")
        expect(w.git("status", "--porcelain"), "", "the repository is untouched")
        w.configure(store={"kind": "git", "settings": {"branch": "other/store"}}, inputs={"p": {"kind": "platform"}})
        w.notaro("run")
        w.configure(store={"kind": "git"}, inputs={"p": {"kind": "platform"}})
        expect(w.notaro("verify").exit_code, 1, "another branch is another store")
        (w.root / "notaro.yaml").unlink()

        w.git("init", "-q", "--bare", w.base / "unrelated.git")
        w.git("remote", "set-url", "origin", w.base / "unrelated.git")
        expect(w.notaro("refresh").exit_code, 2, "the same name for an unrelated repository")


@generic("long-lived-and-damaged-stores")
def growth_and_damage(tools):
    with Shell(tools) as w:
        result = w.base / "result"
        child = ("outside", str(result))
        sizes = {}
        for i in range(1, 61):
            result.write_text(str(i % 2))
            w.notaro("run", "--force", child=child)
            sizes[i] = w.envelopes()[0].stat().st_size
        expect(len(w.envelopes()), 1, "one envelope")
        per_failure = (sizes[60] - sizes[2]) / 29
        expect(abs((sizes[60] - sizes[30]) / 15 - (sizes[30] - sizes[2]) / 14) < 20 and per_failure < 1000, True, f"linear growth {sizes}")

        envelope = w.envelopes()[0]
        content = envelope.read_text()
        (envelope.parent / f"{envelope.stem}.json.tmp").write_text("{")
        expect(w.notaro("verify", child=child).exit_code, 0, "an interrupted temporary file is no evidence and no error")
        for damaged in (content[: len(content) // 2], "", "{}"):
            envelope.write_text(damaged)
            expect(w.notaro("verify", child=child).exit_code, 2, "damage is an error and not a miss")
        envelope.unlink()
        expect(w.notaro("verify", child=child).exit_code, 1, "a deleted file cannot be told from a miss")
        return {"bytesPerFailure": round(per_failure), "bytesAfterFirstSuccess": sizes[2], "bytesAfter30Failures": sizes[60]}
