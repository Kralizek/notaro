"""Domains trust and performance: limits of trust, and what a run costs. Measurements are reported and never compared with a threshold."""
import hashlib, json, os, pathlib, statistics, time

import system
from harness import Shell, Workspace
from run import expect, generic, scenario


def timed(action):
    """Wall-clock and processor seconds of everything that the action starts and waits for."""
    before, started = system.child_processor_seconds(), time.monotonic()
    result = action()
    after = system.child_processor_seconds()
    return result, round(time.monotonic() - started, 2), None if after is None else round(after - before, 2)


@generic("cooperative-trust")
def write_access_is_trust(tools):
    with Shell(tools) as w:
        # Whoever can write may claim anything, also in the name of somebody else. This documents the limit.
        w.share()
        w.notaro("run", child=("exit", "0"), env={"NOTARO_ATTESTER": "release-manager@example.invalid"})
        attestation = w.notaro("verify").report["validation"]["attestation"]
        expect(attestation["attester"], "release-manager@example.invalid", "the attester is a claim")
        failing = w.notaro("verify", child=("exit", "1")).report["validation"]
        source = w.envelopes()[0]
        forged = source.parent.parent / failing["fingerprint"][:2] / f"{failing['fingerprint']}.json"
        forged.parent.mkdir(exist_ok=True)
        text = source.read_text().replace(source.stem, failing["fingerprint"]).replace(attestation["validation"], failing["identity"])
        forged.write_text(text)
        expect(w.notaro("verify", child=("exit", "1")).exit_code, 0, "fabricated evidence is accepted: the store is trusted, not authenticated")

        # An untrusted job reads evidence but cannot publish.
        w.notaro("publish")
        job = w.clone("job")
        expect((job.notaro("refresh").exit_code, job.notaro("run").executed), (0, 0), "reuse without write access")
        policy = w.base / "origin.git/hooks/pre-receive"
        policy.write_text("#!/bin/sh\necho 'read-only' >&2\nexit 1\n"); policy.chmod(0o755)
        job.notaro("run", child=("print", "x"))
        expect((job.notaro("publish").exit_code, job.notaro("verify", child=("print", "x")).exit_code), (2, 0), "its evidence stays local")


@generic("cooperative-trust")
def developer_and_trusted_job_agree(tools):
    with Shell(tools) as w:
        w.write("global.json", '{"sdk": {"version": "11.0.101"}}')
        w.configure(inputs={"source": {"kind": "git"}, "platform": {"kind": "platform"}, "sdk": {"kind": "executable", "settings": {"command": ["dotnet", "--version"], "workingDirectory": "root"}}},
                    aliases={"tests": {"command": ["true"]}})
        w.commit()
        w.share()
        job = w.clone("job")
        (w.base / "trusted").mkdir()
        (w.base / "trusted/notaro.yaml").write_text((w.root / "notaro.yaml").read_text())
        developer = w.notaro("run", command=["true"]).report["validation"]
        trusted = job.notaro("run", "--config", w.base / "trusted/notaro.yaml", "--root", job.root, command=["true"]).report["validation"]
        expect((trusted["identity"], trusted["fingerprint"]), (developer["identity"], developer["fingerprint"]), "same recipe, same evidence")


@scenario("execution-overhead")
def cost_and_savings(tools, sdk, platform):
    """Every route with real incremental builds of trivial tests: this shows the overhead, and nothing about savings in a real repository."""
    w, plain = Workspace(tools, sdk, platform), Workspace(tools, sdk, platform, hook=False)
    settings = {"version": 1, "root": True, "inputs": {"source": {"kind": "git"}}, "store": {"kind": "git"}}
    forced, facts = {"NOTARO_FORCE": "true"}, {}
    try:
        for each, notaro in ((w, True), (plain, False)):
            each.project("A", notaro=notaro).project("B", "mstest", notaro=notaro).solution("All", "A", "B")
            each.write("notaro.yaml", json.dumps(settings))
            each.commit()
            each.test("All.slnx", env=forced)
        assembly = pathlib.Path("A/bin/Debug") / w.framework / "A.dll"

        def fresh(each):
            each.write("unrelated.txt", str(time.monotonic_ns()))

        def one_failed():
            fresh(w)
            expect(len(w.test("All.slnx", env={"PROBE_B": "fail"}).executed), 2, "preparation of a mixed run")

        def without_structure():
            fresh(w)
            expect(w.test("All.slnx").exit_code, 0, "preparation of a run that reuses every project")

        routes = [
            # Name, workspace, preparation, action, projects executed, whether the build produces its files.
            ("baseline, without Notaro", plain, None, lambda: plain.test("All.slnx"), 2, True),
            ("generic, cold", plain, lambda: fresh(plain), lambda: plain.wrapped("All.slnx"), 2, True),
            ("generic, warm", plain, None, lambda: plain.wrapped("All.slnx"), 0, False),
            ("native, none reusable", w, lambda: fresh(w), lambda: w.test("All.slnx"), 2, True),
            ("native, all reusable", w, None, lambda: w.test("All.slnx"), 0, True),
            ("native, forced", w, None, lambda: w.test("All.slnx", env=forced), 2, True),
            ("native, mixed", w, one_failed, lambda: w.test("All.slnx"), 1, True),
            ("native, no build", w, None, lambda: w.test("All.slnx", "--no-build"), 2, None),
            ("wrapped native, cold", w, lambda: fresh(w), lambda: w.wrapped("All.slnx"), 2, True),
            ("wrapped native, every project reused", w, without_structure, lambda: w.wrapped("All.slnx"), 0, True),
            ("wrapped native, whole command reused", w, None, lambda: w.wrapped("All.slnx"), 0, False),
        ]
        for name, each, prepare, action, executed, builds in routes:
            samples = []
            for _ in range(3):
                if prepare:
                    prepare()
                if builds is not None:
                    (each.root / assembly).unlink(missing_ok=True)
                evidence = len(w.leaves())
                r, wall, processor = timed(action)
                expect((r.exit_code, len(r.executed)), (0, executed), name, r)
                if builds is not None:
                    expect((each.root / assembly).exists(), builds, f"{name}: files of the build", r)
                else:
                    expect(len(w.leaves()), evidence, f"{name}: no evidence")
                samples.append((wall, processor, (r.report or {}).get("durationMs")))
                each.test("All.slnx", env=forced) if builds is False else None
            facts[name] = {"wallSeconds": statistics.median(s[0] for s in samples), "childProcessorSeconds": None if samples[0][1] is None else statistics.median(s[1] for s in samples), "testProjectsExecuted": executed, "testProjectsSkipped": 2 - executed, "built": builds is not False and name != "native, no build"}
            if samples[0][2] is not None:
                facts[name]["reportedMilliseconds"] = statistics.median(s[2] for s in samples)
        # What Notaro itself needs to observe the inputs and to look for evidence.
        lookups = [w.notaro("verify", "--", *w.test_command("All.slnx")) for _ in range(3)]
        expect([r.exit_code for r in lookups], [0] * 3, "verification only", lookups[0])
        facts["inputs and lookup only"] = {"reportedMilliseconds": statistics.median(r.report["durationMs"] for r in lookups)}
        return facts
    finally:
        w.close(), plain.close()


@generic("store-performance")
def large_store(tools):
    """35,000 records, made from one real envelope, over a real remote on the local disk."""
    with Shell(tools) as w:
        w.share()
        w.notaro("run")
        sample = w.envelopes()[0]
        content, records = sample.read_bytes(), sample.parent.parent
        for i in range(35_000):
            key = hashlib.sha256(str(i).encode()).hexdigest()
            folder = records / key[:2]
            folder.mkdir(exist_ok=True)
            # Exactly the bytes that Notaro writes. With other line ends, every refresh would join every envelope again.
            (folder / f"{key}.json").write_bytes(content.replace(sample.stem.encode(), key.encode()))
        facts = {"records": 35_001, "processors": os.cpu_count()}
        other = w.clone("other")

        def measure(name, clone, *arguments):
            r, wall, processor = timed(lambda: clone.finish(clone.start(*arguments), 300))
            expect(r.exit_code, 0, name, r)
            facts[name] = {"wallSeconds": wall, "childProcessorSeconds": processor}

        measure("first publish", w, "publish")
        measure("unchanged publish", w, "publish")
        measure("first refresh", other, "refresh")
        measure("unchanged refresh", other, "refresh")
        w.finish(w.start("run", child=("print", "new")))
        measure("publish one more", w, "publish")
        measure("refresh one more", other, "refresh")
        measure("lookup", other, "verify")
        expect(other.notaro("verify", child=("print", "new")).exit_code, 0, "the new record arrived")
        facts["remoteBytes"] = sum(p.stat().st_size for p in (w.base / "origin.git").rglob("*") if p.is_file())
        facts["localBytes"] = sum(p.stat().st_size for p in records.rglob("*.json"))
        return facts


@generic("store-performance")
def contention(tools):
    with Shell(tools) as w:
        facts = {"processors": os.cpu_count()}
        for writers in (8, 16, 32):
            for same in (True, False):
                started = time.monotonic()
                processes = [w.start("run", "--force", child=("print", "x" if same else f"{writers}-{i}")) for i in range(writers)]
                reports = [json.loads(p.communicate(timeout=100)[0]) for p in processes]
                expect([r["exitCode"] for r in reports], [0] * writers, f"{writers} writers")
                durations = sorted(r["durationMs"] for r in reports)
                facts[f"{writers} writers, {'one key' if same else 'own keys'}"] = {"wallSeconds": round(time.monotonic() - started, 2), "medianMs": durations[writers // 2], "maximumMs": durations[-1]}
        return facts
