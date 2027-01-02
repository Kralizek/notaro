"""Domain inputs: fingerprints, input providers and configuration."""
import json, os, pathlib, sys

import system
from harness import CHILD, PROVIDERS, REPOSITORY, Shell, run
from run import expect, generic, unit

PLUGIN = [sys.executable, str(PROVIDERS / "plugin.py")]
SERVICE = ["deno", "run", "-A", "--no-lock", str(PROVIDERS / "service.ts")]
SERVICE_ON_WINDOWS = PROVIDERS / "service-go"  # Neither Deno nor Node.js can listen on a Unix domain socket there.
CONTRACT = str(REPOSITORY / "protocols/proto/notaro/provider/v1/provider.proto")


def fingerprint(w, **kwargs):
    r = w.notaro("verify", **kwargs)
    expect((r.exit_code in (0, 1), r.executed), (True, 0), "verify works and starts nothing", r)
    return r.report["validation"]["fingerprint"]


def codes(r):
    return [d["code"] for d in r.report["diagnostics"]]


def rejected(w, context, *options, **kwargs):
    r = w.notaro("run", *options, **kwargs)
    expect((r.exit_code, r.executed), (2, 0), context + " stops before the command", r)
    return r


unit("canonical-fingerprints", "Notaro.Engine.Tests", "Fingerprints_match_the_golden_vectors", "Command_identities_match_the_golden_vectors", "Valid_documents_have_the_golden_form", "Ambiguous_documents_are_rejected",
     "Invalid_utf8_is_rejected", "Constructed_strings_with_lone_surrogates_are_rejected_instead_of_replaced", "A_missing_value_is_an_error_and_not_null", "Inputs_must_exist_and_have_unique_names", "Structure_digests_match_the_golden_vectors")
unit("git-content-equivalence", "Notaro.Engine.IntegrationTests", "Staging_a_deletion_or_a_move_changes_nothing", "Unusual_index_entries_do_not_matter")
unit("unusual-files-and-links", "Notaro.Engine.IntegrationTests", "Covered_links_contribute_their_text", "Links_that_escape_the_snapshot_are_rejected", "Unreadable_files_are_rejected",
     "A_folder_that_became_a_link_counts_only_through_a_covered_link", "A_link_behind_an_uncovered_link_is_rejected_as_well", "A_file_that_became_a_folder_is_accepted_only_if_git_lists_the_content", "What_cannot_be_examined_is_an_error",
     "A_sparse_file_is_explicitly_absent_and_a_deleted_one_is_no_entry", "Different_trees_stay_different_however_they_are_staged", "Only_the_skip_worktree_flag_makes_a_missing_file_absent")
unit("unusual-files-and-links", "Notaro.Engine.IntegrationTests", "Git_operations_count_only_if_asked_for", "A_rule_cannot_bring_back_metadata", "Data_of_the_user_in_the_workspace_never_counts", "The_actual_folders_of_notaro_are_found", "Names_alone_do_not_make_a_file_metadata", "A_git_directory_elsewhere_in_the_workspace_is_found", "The_case_of_metadata_counts_as_the_volume_decides",
     "A_pointer_to_something_else_hides_nothing", "Repositories_below_a_workspace_without_git_are_treated_alike", "Rules_and_metadata_do_not_weaken_the_check_of_links", "Random_rules_select_what_git_selects", about="filesystem_selection")
unit("unusual-files-and-links", "Notaro.Engine.IntegrationTests", "Special_files_are_rejected", "The_executable_mode_counts_even_if_git_ignores_it", about="modes_and_special_files",
     not_on={"windows": "files have no execute permission there, and folders contain no pipes or devices"})
unit("unusual-files-and-links", "Notaro.Engine.IntegrationTests", "Colliding_names_are_rejected", about="colliding_names",
     not_on={"windows": "the file system cannot store two such names", "macos": "the file system normally cannot store two such names"})
unit("workspace-configuration", "Notaro.Engine.Tests", "An_ancestor_configuration_wins_across_a_git_boundary", "The_closest_configuration_must_be_valid_and_is_never_merged", "Invalid_configurations_are_rejected", "Invalid_input_settings_are_rejected")
unit("external-input-providers", "Notaro.Engine.IntegrationTests", "Malformed_plugin_responses_are_protocol_errors", "Executable_output_is_hashed_exactly_and_failure_is_an_error", "A_failing_plugin_is_an_error")
unit("store-plugin-protocol", "Notaro.Engine.IntegrationTests", "Store_plugins_are_checked_and_may_not_support_synchronization", "Missing_store_operations_are_errors_but_missing_synchronization_is_not", "Find_returns_every_distinct_key_once", "Records_survive_the_transport_unchanged")
unit("managed-provider-services", "Notaro.Engine.IntegrationTests", "Concurrent_first_calls_share_one_service_that_ends_with_its_owner", "Misbehaving_services_are_errors", "Cancelling_one_call_leaves_the_service_usable_and_a_stubborn_service_is_terminated")


@generic("canonical-fingerprints")
def vectors_match_an_independent_implementation(tools):
    r = run([sys.executable, "protocols/tools/verify-vectors.py"], REPOSITORY)
    expect(r.returncode, 0, "independent implementation", r.stdout + r.stderr)


@generic("git-content-equivalence")
def only_content_counts(tools):
    with Shell(tools) as w:
        first = fingerprint(w)
        w.write("source.txt", "two\n")
        second = fingerprint(w)
        w.write("new.txt", "new\n")
        third = fingerprint(w)
        expect(len({first, second, third}), 3, "edits and untracked files count")
        w.git("add", "-A")
        staged = fingerprint(w)
        w.git("commit", "-qm", "one")
        committed = fingerprint(w)
        w.git("switch", "-qc", "other")
        w.git("reset", "-q", "--soft", "HEAD~1")
        w.commit("squashed differently")
        expect({staged, committed, fingerprint(w)}, {third}, "index, commits and branches do not count")
        w.share()
        expect(fingerprint(w.clone("second")), third, "a clone")
        w.write("ignored/file.txt", "x")
        expect(fingerprint(w), third, "ignored files do not count")
        (w.root / ".git/info/exclude").write_text("personal.txt\n")
        w.write("personal.txt", "x")
        expect(fingerprint(w) == third, False, "personal ignore rules cannot hide files")
        (w.root / "personal.txt").unlink()
        w.git("add", "-f", "ignored/file.txt")
        expect(fingerprint(w) == third, False, "tracked files count although they are ignored")


@generic("git-content-equivalence")
def evidence_from_before_staging_counts_in_a_new_clone(tools):
    with Shell(tools) as w:
        for name in ("deleted", "moved", "edited", "folder/one", "folder/two"):
            w.write(name + ".txt", name)
        w.commit()
        w.share()
        for name in ("deleted", "folder/one", "folder/two"):
            (w.root / f"{name}.txt").unlink()
        (w.root / "moved.txt").rename(w.root / "elsewhere.txt")
        w.write("edited.txt", "new")
        r = w.notaro("run")
        expect((r.exit_code, r.executed), (0, 1), "a run before staging", r)
        w.commit()
        expect(w.notaro("publish").exit_code, 0, "publish")
        w.git("push", "-q", "origin", "HEAD")
        other = w.clone("other")
        expect(other.notaro("refresh").exit_code, 0, "refresh")
        r = other.notaro("run")
        expect((r.exit_code, r.executed), (0, 0), "the commit in a new clone", r)
        other.git("sparse-checkout", "set", "nothing")
        other.git("checkout", "-q", "HEAD~1")
        expect(other.notaro("verify").exit_code, 1, "a sparse checkout of the commit before, which misses the same files")
        other.git("sparse-checkout", "disable")
        r = other.notaro("run")
        expect((r.exit_code, r.executed), (0, 1), "the commit before, with the files", r)


@generic("git-content-equivalence")
def nested_workspaces_do_not_collide(tools):
    with Shell(tools) as w:
        for name in ("a", "b"):
            w.configure(f"{name}/notaro.yaml")
        w.commit()
        one, two = fingerprint(w, cwd=w.root / "a"), fingerprint(w, cwd=w.root / "b")
        expect(one == two, False, "siblings with the same relative command")
        w.write("shared.txt", "outside both workspaces")
        expect({one, two} & {fingerprint(w, cwd=w.root / "a"), fingerprint(w, cwd=w.root / "b")}, set(), "the whole repository counts")


def filesystem(w, path="notaro.yaml", **settings):
    w.configure(path, inputs={"source": {"kind": "filesystem", "settings": settings}})


@generic("git-content-equivalence")
def git_operations_do_not_change_a_filesystem_input(tools):
    with Shell(tools) as w:
        def decides(executed, context, shell=w, **kwargs):
            r = shell.notaro("run", **kwargs)
            expect((r.exit_code, r.executed), (0, executed), context, r)

        (w.root / ".gitignore").unlink()
        w.configure(inputs={"source": {"kind": "filesystem"}})
        filesystem(w, "nested/notaro.yaml")
        w.commit()
        w.share()
        decides(1, "the first run")
        for context in ("repeated", "once more"):
            decides(0, context)
        w.write("new.txt", "new")
        decides(1, "a new file")
        w.git("add", "-A")
        decides(0, "staged")
        w.commit()
        decides(0, "committed")
        w.git("commit", "-qm", "empty", "--allow-empty")
        decides(0, "an empty commit")
        for verb in ("publish", "refresh"):
            expect(w.notaro(verb).exit_code, 0, verb)
            decides(0, "after " + verb)
        w.git("push", "-q", "origin", "HEAD")

        other = w.clone("other")
        decides(1, "a clone without evidence", other)
        remote = w.clone("third")
        expect(remote.notaro("refresh").exit_code, 0, "refresh in a clone")
        decides(0, "evidence from another clone", remote)
        r = remote.notaro("run", "--force", child=("exit", "0"))
        expect((r.exit_code, r.executed), (0, 1), "forced", r)

        w.git("worktree", "add", "-q", w.base / "worktree")
        decides(0, "a linked worktree", cwd=w.base / "worktree")
        (w.base / "worktree/new.txt").write_text("edited")
        decides(1, "an edit in the worktree", cwd=w.base / "worktree")
        decides(0, "the other worktree did not change")

        decides(1, "a nested workspace", cwd=w.root / "nested")
        w.git("commit", "-qm", "empty", "--allow-empty")
        decides(0, "the nested workspace again", cwd=w.root / "nested")
        w.write("nested/file.txt", "x")
        decides(1, "an edit in the nested workspace", cwd=w.root / "nested")
        decides(1, "which the outer one contains")
        (w.root / "source.txt").unlink()
        decides(1, "a deleted file")


@generic("unusual-files-and-links")
def filesystem_input_selects_in_three_steps(tools):
    with Shell(tools) as w:
        filesystem(w, ignore=["**/bin/", "*.log", "!important.log", "/TestResults/"])
        w.commit()
        first = fingerprint(w)
        for path in ("bin/x", "a/bin/x", "x.log", "a/x.log", "TestResults/x"):
            w.write(path, "x")
            expect(fingerprint(w), first, f"{path} is left out")
        for path in ("important.log", "a/important.log", "a/TestResults/x", "notaro/x"):
            before = fingerprint(w)
            w.write(path, "x")
            expect(fingerprint(w) == before, False, f"{path} counts")

        w.git("config", "maintenance.auto", "false")  # It runs in the background after a commit, and its lock would count.
        filesystem(w, includeGitMetadata=True, ignore=["!/.git/notaro/", "!/.git/refs/notaro/"])
        runs = [w.notaro("run") for _ in range(2)]
        expect([(r.exit_code, r.executed) for r in runs], [(0, 1), (0, 0)], "the evidence itself never counts", runs[1])
        w.git("commit", "-qm", "empty", "--allow-empty")
        r = w.notaro("run")
        expect((r.exit_code, r.executed), (0, 1), "a commit counts if Git metadata is included", r)

        for settings in ({"exclude": ["bin"]}, {"ignore": ["bin\\Debug"]}, {"ignore": ["# comment"]}, {"includeGitMetadata": "yes"}):
            filesystem(w, **settings)
            expect(codes(rejected(w, str(settings))), ["configuration.invalid"], str(settings))


@generic("unusual-files-and-links", not_on={"windows": "the folder for the user's data cannot be moved with a variable there", "macos": "the folder for the user's data cannot be moved with a variable there"})
def data_of_notaro_in_the_workspace_never_counts(tools):
    with Shell(tools) as w:
        filesystem(w, ignore=["!notaro"])
        home = {"XDG_DATA_HOME": str(w.root / "home/data"), "TMPDIR": str(w.root / "temporary")}
        data = w.root / "home/data"
        data.mkdir(parents=True); (w.root / "temporary").mkdir()
        first = w.notaro("run", env=home)
        expect((first.exit_code, first.executed), (0, 1), "the temporary folder is in the workspace", first)
        for folder in ("sessions", "stores"):
            (data / "notaro" / folder).mkdir(parents=True)
            (data / "notaro" / folder / "x").write_text("x")
            r = w.notaro("run", env=home)
            expect((r.exit_code, r.executed), (0, 0), folder, r)
        (data / "notaro/other").write_text("x")
        r = w.notaro("run", env=home)
        expect((r.exit_code, r.executed), (0, 1), "anything else there counts", r)


@generic("unusual-files-and-links")
def unusual_entries(tools):
    with Shell(tools) as w:
        w.write("pointer.bin", "version https://git-lfs.github.com/spec/v1\noid sha256:0\nsize 3\n")
        w.write(".gitattributes", "*.bin filter=lfs\n")
        w.write("folder/a.txt", "a")
        w.commit()
        pointer = fingerprint(w)
        w.write("pointer.bin", "abc")
        expect(fingerprint(w) == pointer, False, "hydrated bytes are different from a pointer")
        w.git("checkout", "-q", "pointer.bin")
        w.git("sparse-checkout", "set", "nothing")
        sparse = fingerprint(w)
        expect((sparse == pointer, (w.root / "folder").exists()), (False, False), "sparse files are explicitly absent")
        w.git("sparse-checkout", "disable")
        expect(fingerprint(w), pointer, "the complete checkout again")
        (w.root / "folder/a.txt").unlink()
        deleted = fingerprint(w)
        w.git("add", "-A")
        expect((fingerprint(w), len({pointer, sparse, deleted})), (deleted, 3), "a deleted file is neither there nor sparse")
        w.git("reset", "-q", "--hard")

        (w.root / "link").symlink_to("source.txt")
        linked = fingerprint(w)
        (w.root / "link").unlink(); (w.root / "link").symlink_to("folder/a.txt")
        expect(len({pointer, linked, fingerprint(w)}), 3, "the text of a covered link counts")
        for target in ("missing", "../../outside", "ignored", "link"):
            (w.root / "link").unlink(); (w.root / "link").symlink_to(target)
            rejected(w, f"link to {target}")
        (w.root / "link").unlink()
        w.git("init", "-q", "nested")
        w.git("commit", "-qm", "x", "--allow-empty", cwd=w.root / "nested")
        w.git("add", "nested")
        rejected(w, "a submodule")


@generic("cross-platform-portability")
def platform_is_an_explicit_input(tools):
    with Shell(tools) as w:
        def configured(**inputs):
            path = w.base / "configuration/notaro.yaml"
            path.parent.mkdir(exist_ok=True)
            path.write_text(json.dumps({"version": 1, "root": True, "inputs": inputs, "store": {"kind": "git"}}))
            r = w.notaro("verify", "--config", path, "--root", w.root, command=["true"])
            return r.report["validation"]["fingerprint"]

        source, preset = {"kind": "git"}, fingerprint(w, command=["true"])
        expect(configured(source=source), preset, "the preset consists of the repository alone")
        explicit = configured(source=source, platform={"kind": "platform"})
        expect(explicit == preset, False, "the platform counts exactly when it is configured")
        outside = w.base / "outside"
        outside.mkdir()
        (outside / "file.txt").write_text("content", newline="\n")
        files = fingerprint(w, command=["true"], cwd=outside)
        # Another job compares these between operating systems and architectures.
        return {"withPlatform": explicit, "repositoryPreset": preset, "filesystemPreset": files}


unit("cross-platform-portability", "Notaro.Engine.Tests", "Selected_variables_match_the_golden_vectors", "An_exact_name_is_found_as_the_system_finds_it", "Values_that_cannot_be_told_apart_are_rejected_without_revealing_them")


@generic("cross-platform-portability")
def environment_is_an_explicit_input(tools):
    with Shell(tools) as w:
        def seen(names, environment=None, **settings):
            (w.root / "notaro.yaml").unlink(missing_ok=True)
            r = w.notaro("run", "--config", configuration(names, **settings), "--root", w.root, env=environment, command=["git", "--version"])
            expect("secret" in json.dumps(r.report) + "".join(p.read_text() for p in w.envelopes()), False, "no value is reported or stored", r)
            return r.report["validation"].get("fingerprint") if r.exit_code == 0 else codes(r)

        def configuration(names, **settings):
            path = w.base / "notaro.yaml"
            path.write_text(json.dumps({"version": 1, "root": True, "inputs": {"source": {"kind": "git"}, "environment": {"kind": "environment", "settings": {"variables": names} | settings}}, "store": {"kind": "git"}}))
            return path

        both = ["Region", "Level"]
        unset, set_ = seen(both), seen(both, {"Region": "secret-a"})
        expect(len({unset, set_, seen(both, {"Region": "secret-b"}), seen(both, {"Region": ""})}), 4, "unset, empty and two values are different")
        expect({seen(both, {"UNRELATED": "x"}), seen(both[::-1])}, {unset}, "other variables and the order of the list do not count")
        # Another spelling is another variable, except on Windows, where the system itself finds it.
        expect(seen(both, {"REGION": "secret-a"}), set_ if system.WINDOWS else unset, "exact names")
        folded = seen(both, {"Region": "secret-a"}, ignoreCase=True)
        expect({seen(both, {"REGION": "secret-a"}, ignoreCase=True), seen(["level", "REGION"], {"region": "secret-a"}, ignoreCase=True)}, {folded}, "every spelling is the same")
        expect(folded in (set_, seen(both, {"Region": "SECRET-A"}, ignoreCase=True)), False, "values are compared exactly")
        if not system.WINDOWS:  # An environment there cannot normally hold both.
            expect(seen(both, {"Region": "secret-a", "REGION": "secret-a"}, ignoreCase=True), folded, "several spellings with one value")
            expect(seen(both, {"Region": "secret-a", "REGION": "secret-b"}, ignoreCase=True), ["input.failed"], "several spellings with different values")
        for names, settings in (([], {}), (["A", "A"], {}), (["A=B"], {}), (["NOTARO_FORCE"], {}), (["A", "a"], {"ignoreCase": True})):
            expect(seen(names, **settings), ["configuration.invalid"], f"{names} {settings}")
        # Another job compares this between systems.
        return {"environment": folded}


@generic("cross-platform-portability")
def provider_version_is_not_evidence(tools):
    with Shell(tools) as w:
        w.write("../value.json", "[1]")
        w.configure(inputs={"p": {"kind": "plugin", "settings": {"command": [*PLUGIN, "value", str(w.base / "value.json")]}}})
        w.notaro("run")
        warm = w.notaro("run", env={"PLUGIN_VERSION": "2.0.0"})
        expect((warm.exit_code, warm.executed), (0, 0), "same value from a newer provider", warm)
        expect(warm.report["validation"]["attestation"]["providers"]["p"], {"identity": "python-plugin", "version": "1.0.0"}, "original provenance", warm)


@generic("workspace-configuration")
def configuration_and_root(tools):
    with Shell(tools) as w:
        w.write("sub/deep/file.txt", "x")
        expect(w.notaro("verify", cwd=w.root / "sub/deep").report["validation"]["workingDirectory"], "sub/deep", "the Git root is the implicit root")
        w.configure()
        w.write("sub/notaro.yaml", '{"version": 1}')
        rejected(w, "an invalid nested configuration", cwd=w.root / "sub/deep")
        (w.root / "sub/notaro.yaml").unlink()
        for name, changes in {"version": {"version": 2}, "root": {"root": False}, "inputs": {"inputs": {}}, "unknown": {"unknown": 1}}.items():
            w.configure(**changes)
            rejected(w, f"invalid {name}")
        (w.root / "notaro.yaml").unlink()

        outside = w.base / "outside"
        outside.mkdir()
        expect(w.notaro("run", cwd=outside).executed, 1, "without a repository, the files of the directory are the default input")
        w.write("../trusted/notaro.yaml", json.dumps({"version": 1, "root": True, "inputs": {"source": {"kind": "git"}}, "store": {"kind": "git"}}))
        rejected(w, "an external configuration without --root", "--config", w.base / "trusted/notaro.yaml")
        r = w.notaro("run", "--config", w.base / "trusted/notaro.yaml", "--root", w.root)
        expect((r.exit_code, r.executed), (0, 1), "external configuration with a root", r)
        rejected(w, "a working directory outside the root", "--config", w.base / "trusted/notaro.yaml", "--root", w.root, cwd=outside)
        (w.base / "above").mkdir()
        w.git("init", "-q", w.base / "above/repository")
        (w.base / "above/notaro.yaml").write_text((w.base / "trusted/notaro.yaml").read_text())
        rejected(w, "a Git input above the repository", cwd=w.base / "above/repository")


@generic("workspace-configuration")
def trusted_configuration_sees_the_checkout(tools):
    """A developer and a trusted job share a recipe. Their configuration folders select different SDKs, the checkout decides."""
    with Shell(tools) as w:
        for folder, version in ((w.root, "11.0.101"), (w.base / "trusted", "10.0.405")):
            folder.mkdir(exist_ok=True)
            (folder / "global.json").write_text(json.dumps({"sdk": {"version": version}}))
        results = {}
        for mode in ("root", "config"):
            w.configure(inputs={"source": {"kind": "git"}, "sdk": {"kind": "executable", "settings": {"command": ["dotnet", "--version"], "workingDirectory": mode}}})
            (w.base / "trusted/notaro.yaml").write_text((w.root / "notaro.yaml").read_text())
            results[mode] = fingerprint(w) == w.notaro("verify", "--config", w.base / "trusted/notaro.yaml", "--root", w.root).report["validation"]["fingerprint"]
        expect(results, {"root": True, "config": False}, "only root mode observes the SDK of the checkout")
        w.configure(store={"kind": "plugin", "settings": {"command": PLUGIN, "workingDirectory": "current"}})
        rejected(w, "a store in the current directory")


@generic("external-input-providers")
def executables_and_plugins(tools):
    with Shell(tools) as w:
        (w.base / "work").mkdir()

        def with_input(kind, *command):
            (w.root / "notaro.yaml").unlink(missing_ok=True)
            w.configure(inputs={"x": {"kind": kind, "settings": {"command": list(command)}}})

        seen = []
        for text in ("a", "a\\n", "a\\r\\n"):
            with_input("executable", sys.executable, "-c", f"import sys; sys.stdout.write('{text}'); sys.stderr.write('noise')")
            seen.append(fingerprint(w))
        expect(len(set(seen)), 3, "exact bytes of standard output")
        with_input("executable", sys.executable, "-c", "import sys; print('secret-output'); print('secret-error', file=sys.stderr); sys.exit(1)")
        r = rejected(w, "a failing executable")
        expect("secret-output" in json.dumps(r.report), False, "the report does not reveal the output", r)

        provenance = '"provenance":{"identity":"i","version":"1"}'
        with_input("plugin", *PLUGIN, "raw", f'{{"version":1,"value":null,{provenance}}}')
        fingerprint(w)
        for name, response in {"missing value": f'{{"version":1,{provenance}}}', "wrong version": f'{{"version":2,"value":1,{provenance}}}', "text": "nothing", "two documents": f'{{"version":1,"value":1,{provenance}}} 1',
                               "duplicate key": f'{{"version":1,"value":1,"value":1,{provenance}}}', "store response": '{"version":1,"result":"applied"}'}.items():
            with_input("plugin", *PLUGIN, "raw", response)
            rejected(w, name)
        with_input("plugin", *PLUGIN, "fail")
        rejected(w, "a failing plugin")


@generic("store-plugin-protocol")
def store_plugin_in_another_language(tools):
    with Shell(tools) as w:
        state = w.base / "state.json"
        w.configure(store={"kind": "plugin", "settings": {"command": [*PLUGIN, "store", str(state)]}})
        expect([w.notaro("verify").exit_code, w.notaro("run").executed, w.notaro("run").executed, w.notaro("verify").exit_code], [1, 1, 0, 0], "evidence in the plugin")
        r = w.notaro("run", "--force", child=("exit", "0"))
        expect(r.report["validation"]["evidence"], "created", "forced again", r)
        for verb in ("refresh", "publish"):
            r = w.notaro(verb)
            expect((r.exit_code, r.report["outcome"]), (0, "notSupported"), verb, r)
        calls = [json.loads(l) for l in (w.base / "state.json.log").read_text().splitlines()]
        expect("describe" in [c[0] for c in calls], False, "describe is never required")
        expect(all(len(c[1]) == len(set(c[1])) for c in calls if c[0] == "find"), True, "distinct keys")
        w.configure(store={"kind": "plugin", "settings": {"command": [*PLUGIN, "raw", '{"version":1,"lookups":{}}']}})
        expect(w.notaro("verify").exit_code, 2, "a missing key is an error and not a miss")


@generic("managed-provider-services")
def services_in_another_language(tools):
    with Shell(tools) as w:
        log, service = w.base / "service.log", SERVICE
        if system.WINDOWS:
            service = [str(w.base / "service.exe")]
            run(["go", "build", "-o", *service, "."], SERVICE_ON_WINDOWS, check=True, timeout=600)
        w.configure(inputs={"i": {"kind": "service", "settings": {"command": [*service, "input", CONTRACT, str(log)]}}})
        cold, warm = w.notaro("run"), w.notaro("run")
        expect([cold.executed, warm.executed], [1, 0], "input service", cold)
        lines = log.read_text().split()
        expect((lines.count("start"), lines.count("stop")), (2, 2), "one process per invocation, which ends", lines)
        log.unlink()
        w.configure(store={"kind": "service", "settings": {"command": [*service, "store", CONTRACT, str(log)]}})
        r = w.notaro("run")
        expect((r.exit_code, r.report["validation"]["evidence"]), (0, "created"), "store service", r)
        expect(log.read_text().split()[2:], ["Describe", "Find", "Put", "stop"], "calls of one run")
        w.configure(inputs={"i": {"kind": "service", "settings": {"command": [*service, "store", CONTRACT, str(log)]}}})
        rejected(w, "a service with the wrong role")
        w.configure(inputs={"i": {"kind": "service", "settings": {"command": [sys.executable, "-c", "raise SystemExit(3)"]}}})
        rejected(w, "a service that ends at once")


@generic("unusual-files-and-links", not_on={"windows": "files have no execute permission there"})
def a_warm_hit_does_not_survive_a_lost_execute_permission(tools):
    with Shell(tools) as w:
        w.write("check.sh", f"#!/bin/sh\nexec {' '.join(CHILD)} exit 0\n")
        (w.root / "check.sh").chmod(0o755)
        w.commit()
        w.git("config", "core.fileMode", "false")
        first, warm = w.notaro("run", command=["./check.sh"]), w.notaro("run", command=["./check.sh"])
        expect((first.exit_code, first.executed, warm.exit_code, warm.executed), (0, 1, 0, 0), "warm hit", warm)
        (w.root / "check.sh").chmod(0o644)
        expect((w.git("ls-files", "--stage", "check.sh")[:6], w.git("status", "--porcelain")), ("100755", ""), "Git does not see the change")
        after = w.notaro("run", command=["./check.sh"])
        expect((after.exit_code != 0, after.executed), (True, 0), "a command that cannot be executed is not reported as passed", after)
        expect(w.notaro("verify", command=["./check.sh"]).exit_code != 0, True, "nor verified")


@generic("unusual-files-and-links")
def content_behind_an_ignored_link_is_never_fingerprinted_as_absent(tools):
    with Shell(tools) as w:
        w.write(".gitignore", "ignored/\ndir\n")
        w.write("dir/file.txt", "tracked")
        w.git("add", "-f", "dir/file.txt")
        w.commit()
        outside = w.base / "outside"
        (w.root / "dir").rename(outside)
        (w.root / "dir").symlink_to(outside)
        for content in ("one", "two"):
            (outside / "file.txt").write_text(content)
            r = w.notaro("run")
            expect((r.exit_code, r.executed, codes(r)), (2, 0, ["input.unsupported-entry"]), "the link hides what the command reads", r)
