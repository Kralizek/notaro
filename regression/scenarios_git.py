"""Domain synchronization: explicit synchronization over a Git branch."""
import json, pathlib

from harness import Shell, remove, run
from run import expect, generic, unit
from scenarios_fingerprints import codes

SUITE = "Notaro.Engine.IntegrationTests"
unit("local-first-synchronization", SUITE, "Without_a_remote_evidence_is_local_and_synchronization_fails", "Independent_first_publications_share_a_genesis", "A_colliding_remote_branch_is_reported_and_kept")
unit("evidence-sharing-between-clones", SUITE, "Published_evidence_reaches_another_clone_without_touching_the_source_repository")
unit("competing-publishers", SUITE, "Competing_publishers_lose_nothing", "Changes_during_a_publication_wait_for_the_next_one", "Concurrent_synchronizations_of_worktrees_are_serialized")
unit("interrupted-synchronization", SUITE, "A_killed_synchronization_never_accepts_more_than_it_imported", "A_lost_local_store_needs_a_refresh_that_warns", "A_refresh_restores_a_single_lost_envelope_although_the_tip_is_unchanged")
unit("store-history-integrity", SUITE, "Shallow_checkouts_stay_shallow_and_complete_ones_stay_complete", "An_invalid_remote_is_refused_and_changes_nothing", "Local_substitutes_for_history_do_not_hide_a_rewritten_remote")
unit("push-hooks-and-remote-policies", SUITE, "A_rejecting_or_unreachable_remote_keeps_local_evidence")
unit("shared-invalidation", SUITE, "A_shared_invalidation_blocks_an_earlier_success_everywhere")
STORE = "refs/heads/notaro/store"


def verify(w, **kwargs):
    return w.notaro("verify", **kwargs).exit_code


def ok(r, context):
    expect(r.exit_code, 0, context, r)
    return r


@generic("local-first-synchronization")
def first_steps(tools):
    with Shell(tools) as w:
        ok(w.notaro("run"), "offline")
        for verb in ("refresh", "publish"):
            r = w.notaro(verb)
            expect((r.exit_code, r.report["outcome"]), (2, "error"), f"{verb} without a remote", r)
        w.share()
        ok(w.notaro("refresh"), "a remote without a store")
        ok(w.notaro("publish"), "first publication")
        root = w.git("-C", w.base / "origin.git", "rev-list", "--max-parents=0", STORE)
        remove(w.base / "origin.git")
        w.share_again = w.git("clone", "-q", "--bare", w.root, w.base / "origin.git")
        other = w.clone("other")
        ok(other.notaro("run"), "run")
        ok(other.notaro("publish"), "publication by somebody else")
        expect(other.git("-C", w.base / "origin.git", "rev-list", "--max-parents=0", STORE), root, "the same first commit")

        w.git("-C", w.base / "origin.git", "branch", "taken")
        third = w.clone("third")
        third.configure(store={"kind": "git", "settings": {"branch": "taken/store"}})
        third.notaro("run")
        r = third.notaro("publish")
        expect((r.exit_code, "taken" in w.git("-C", w.base / "origin.git", "branch")), (2, True), "a colliding branch", r)


@generic("evidence-sharing-between-clones")
def equivalent_content_elsewhere(tools):
    with Shell(tools) as w:
        w.share()
        other = w.clone("other")
        w.write("source.txt", "two\n")
        w.commit("history of one clone")
        ok(w.notaro("run", env={"NOTARO_ATTESTER": "somebody"}), "run")
        ok(w.notaro("publish"), "publish")
        other.write("source.txt", "draft\n")
        other.commit("different history")
        other.write("source.txt", "two\n")
        before = other.git("status", "--porcelain"), other.git("for-each-ref", "refs/heads"), other.git("ls-files", "-s")
        expect(verify(other), 1, "nothing is fetched implicitly")
        ok(other.notaro("refresh"), "refresh")
        r = ok(other.notaro("run"), "reuse")
        expect((r.executed, r.report["validation"]["attestation"]["attester"]), (0, "somebody"), "original attester", r)
        expect((other.git("status", "--porcelain"), other.git("for-each-ref", "refs/heads"), other.git("ls-files", "-s")), before, "the source repository is untouched")
        expect(w.git("merge-base", "HEAD", "refs/remotes/origin/notaro/store", check=False), "", "the store has its own history")


@generic("competing-publishers")
def competing_clones(tools):
    with Shell(tools) as w:
        w.share()
        clones = [w.clone(f"c{i}") for i in range(4)]
        for i, c in enumerate(clones):
            for j in range(3):
                ok(c.notaro("run", child=("print", str(i), str(j))), "run")
        results = [c.finish(p) for c, p in [(c, c.start("publish")) for c in clones]]
        for c, r in zip(clones, results):
            if r.exit_code:  # The number of retries is bounded. The next attempt has less competition.
                expect("Traceback" in r.output, False, "an honest error", r)
                ok(c.notaro("publish"), "repeated publication")
        ok(w.notaro("refresh"), "refresh")
        expect({verify(w, child=("print", str(i), str(j))) for i in range(4) for j in range(3)}, {0}, "nothing is lost")
        w.git("fetch", "-q")
        expect(int(w.git("rev-list", "--count", "--first-parent", "origin/notaro/store")) >= 5, True, "a history without force")


@generic("interrupted-synchronization")
def lost_local_state(tools):
    with Shell(tools) as w:
        w.share()
        ok(w.notaro("run"), "run"), ok(w.notaro("publish"), "publish")
        w.envelopes()[0].unlink()
        expect(verify(w), 1, "a deleted envelope")
        ok(w.notaro("refresh"), "refresh at the same tip")
        expect(verify(w), 0, "imported again")
        remove(w.root / ".git/notaro")
        for verb in ("run", "publish"):
            r = w.notaro(verb)
            expect((r.exit_code, r.executed, codes(r)), (2, 0, ["store.recovery-required"]), f"{verb} after the store was lost", r)
        r = ok(w.notaro("refresh"), "recovery")
        expect((codes(r), verify(w)), (["sync.warning"], 0), "recovered with a warning", r)


@generic("store-history-integrity")
def shallow_and_rewritten(tools):
    with Shell(tools) as w:
        for i in range(3):
            w.write("source.txt", f"{i}\n"); w.commit()
        w.share()
        ok(w.notaro("run"), "run"), ok(w.notaro("publish"), "publish")
        shallow = w.base / "shallow/repository"
        s = Shell(tools, w.base / "shallow", w.base / "origin.git")
        remove(shallow)
        s.git("clone", "-q", "--depth=1", (w.base / "origin.git").as_uri(), shallow, cwd=w.base)
        ok(s.notaro("refresh"), "shallow refresh")
        expect((s.git("rev-list", "--count", "HEAD"), verify(s)), ("1", 0), "the source stays shallow")
        ok(w.notaro("run", child=("print", "next")), "run"), ok(w.notaro("publish"), "publish")
        ok(s.notaro("refresh"), "a valid advance")
        expect(verify(s, child=("print", "next")), 0, "new evidence")

        origin = w.base / "origin.git"
        accepted = s.git("for-each-ref", "refs/notaro")
        tip = w.git("-C", origin, "rev-parse", STORE)
        rewritten = w.git("-C", origin, "commit-tree", "-m", "squashed", f"{tip}^{{tree}}")
        blob = run(["git", "-C", origin, "hash-object", "-w", "--stdin"], w.root, w.env).stdout.strip()
        tree = run(["git", "-C", origin, "mktree"], w.root, w.env).stdout.strip()
        corrupt = w.git("-C", origin, "commit-tree", "-m", "emptied", "-p", tip, tree)
        for name, change in {"rewritten": ["update-ref", STORE, rewritten], "deleted": ["update-ref", "-d", STORE], "emptied": ["update-ref", STORE, corrupt]}.items():
            w.git("-C", origin, *change)
            for verb in ("refresh", "publish"):
                r = s.notaro(verb)
                expect((r.exit_code, s.git("for-each-ref", "refs/notaro")), (2, accepted), f"{verb}, {name} remote", r)
        w.git("-C", origin, "update-ref", STORE, tip)
        ok(s.notaro("refresh"), "the original history again")


@generic("push-hooks-and-remote-policies")
def hooks_and_policies(tools):
    with Shell(tools) as w:
        w.share()
        marker = w.base / "hook"
        for hook in ("pre-push", "pre-commit"):
            path = w.root / ".git/hooks" / hook
            path.parent.mkdir(exist_ok=True)
            path.write_text(f"#!/bin/sh\ntouch '{marker.as_posix()}'\nexit 1\n"); path.chmod(0o755)
        ok(w.notaro("run"), "run"), ok(w.notaro("publish"), "publish")
        expect(marker.exists(), False, "local hooks do not run")
        policy = w.base / "origin.git/hooks/pre-receive"
        policy.write_text("#!/bin/sh\necho 'unsigned commits are not accepted' >&2\nexit 1\n"); policy.chmod(0o755)
        ok(w.notaro("run", child=("print", "x")), "run")
        r = w.notaro("publish")
        expect((r.exit_code, "unsigned commits are not accepted" in json.dumps(r.report)), (2, True), "the policy of the remote is enforced and shown", r)
        expect(verify(w, child=("print", "x")), 0, "local evidence stays")
        w.git("remote", "set-url", "origin", "ssh://user:secret-password@127.0.0.1:1/repository.git")
        r = w.notaro("publish")
        expect((r.exit_code, "secret-password" in json.dumps(r.report) + r.output), (2, False), "unreachable, without credentials in the report", r)
        ok(w.notaro("run", child=("print", "y")), "ordinary runs need no network")


@generic("shared-invalidation")
def trusted_failure_is_shared(tools):
    with Shell(tools) as w:
        w.share()
        result = w.base / "result"
        child = ("outside", str(result))
        result.write_text("0")
        ok(w.notaro("run", child=child), "run"), ok(w.notaro("publish"), "publish")
        job = w.clone("job")
        ok(job.notaro("refresh"), "refresh")
        result.write_text("1")
        expect(job.notaro("run", "--force", child=child).exit_code, 1, "failure in the trusted job")
        ok(job.notaro("publish"), "publish although the run failed")
        fresh = w.clone("fresh")
        ok(fresh.notaro("refresh"), "refresh")
        expect(verify(fresh, child=child), 1, "the earlier success is blocked")
        ok(w.notaro("refresh"), "refresh")
        expect(verify(w, child=child), 1, "also where it was created")
