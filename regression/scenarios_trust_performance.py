"""F01, F04, F05: limits of trust, and what a run costs. Measurements are reported and never compared with a threshold."""
import hashlib, json, os, resource, statistics, time

from harness import Shell, Workspace
from run import expect, generic, scenario


def timed(action):
    """Wall-clock and processor seconds of everything that the action starts and waits for."""
    before, started = resource.getrusage(resource.RUSAGE_CHILDREN), time.monotonic()
    result = action()
    after = resource.getrusage(resource.RUSAGE_CHILDREN)
    return result, round(time.monotonic() - started, 2), round(after.ru_utime + after.ru_stime - before.ru_utime - before.ru_stime, 2)


@generic("F01")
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


@generic("F01")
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


@scenario("F04")
def cost_and_savings(tools, sdk, platform):
    """Real builds of trivial tests: this shows the overhead. It says nothing about savings in a real repository."""
    w, plain = Workspace(tools, sdk, platform), Workspace(tools, sdk, platform, hook=False)
    try:
        for each, notaro in ((w, True), (plain, False)):
            each.project("A", notaro=notaro).project("B", "mstest", notaro=notaro).solution("All", "A", "B").commit()
            each.test("All.slnx", env={"NOTARO_FORCE": "true"})
        facts = {}
        for name, each, env, executed in (("without Notaro", plain, {}, 2), ("miss", w, {"NOTARO_FORCE": "true"}, 2), ("all reused", w, {}, 0)):
            samples = []
            for _ in range(3):
                r, wall, processor = timed(lambda: each.test("All.slnx", env=env))
                expect((r.exit_code, len(r.executed)), (0, executed), name, r)
                samples.append((wall, processor))
            facts[name] = {"wallSeconds": statistics.median(s[0] for s in samples), "childProcessorSeconds": statistics.median(s[1] for s in samples), "testProjectsExecuted": executed}
        r, wall, _ = timed(lambda: w.wrapped("All.slnx"))
        facts["all reused, wrapped"] = {"wallSeconds": wall, "reportedMilliseconds": r.report["durationMs"]}
        return facts
    finally:
        w.close(), plain.close()


@generic("F05")
def large_store(tools):
    """35,000 records, made from one real envelope, over a real remote on the local disk."""
    with Shell(tools) as w:
        w.share()
        w.notaro("run")
        sample = w.envelopes()[0]
        text, records = sample.read_text(), sample.parent.parent
        for i in range(35_000):
            key = hashlib.sha256(str(i).encode()).hexdigest()
            folder = records / key[:2]
            folder.mkdir(exist_ok=True)
            (folder / f"{key}.json").write_text(text.replace(sample.stem, key))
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


@generic("F05")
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
