#!/usr/bin/env python3
"""S1: Git as the local store versus one file per fingerprint with Git as transport. Throwaway, not product code.

Both use the join from model.py on the state {"events": {id: "invalidation" | digest}, "record": [id, kind, digest] | null}.
  contention  simultaneous writers in separate processes, as in standalone `dotnet test`
  crash       writers and synchronisers in two clones of one bare remote, killed with SIGKILL at random
  scale       publish and refresh with many records
"""
import argparse, fcntl, hashlib, json, multiprocessing as mp, os, pathlib, random, signal, statistics, subprocess, tempfile, time, uuid

ENV = dict(os.environ, GIT_CONFIG_GLOBAL="/dev/null", GIT_CONFIG_SYSTEM="/dev/null", GIT_TERMINAL_PROMPT="0",
           **{f"GIT_{r}_{k}": v for r in ("AUTHOR", "COMMITTER") for k, v in (("NAME", "Notaro"), ("EMAIL", "notaro@notaro.invalid"))})
REF = "refs/heads/notaro/store"
class GitError(Exception): pass
def git(repo, *a, inp=None, ok=True, env=None):
    r = subprocess.run(["git", "-C", str(repo), *a], input=inp, capture_output=True, env={**ENV, **(env or {})})
    if ok and r.returncode: raise GitError(" ".join(a[:2]) + ": " + r.stderr.decode().strip())
    return r.stdout if ok else r

def empty(): return {"events": {}, "record": None}
def dumps(s): return json.dumps(s, sort_keys=True, separators=(",", ":")).encode() + b"\n"
def join(a, b):
    def lives(r, mine, other): return r and all(r[1] == "comp" and v == r[2] for i, v in other.items() if i not in mine)
    keep = [r for r in (a["record"] if lives(a["record"], a["events"], b["events"]) else None,
                        b["record"] if lives(b["record"], b["events"], a["events"]) else None) if r]
    return {"events": {**a["events"], **b["events"]}, "record": max(keep, default=None)}
def delta(op, token):                                                    # op: [id, kind, digest]; token: events observed
    if op[1] == "fail": return {"events": {**token, op[0]: "invalidation"}, "record": None}
    return {"events": {**token, **({op[0]: op[2]} if op[1] == "comp" else {})}, "record": op}
def apply(st, op, token):
    cur = st["record"]
    if cur and cur[1] == "comp" and (op[1] == "pass" or op[1:] == cur[1:]): return st
    return join(st, delta(op, token))
def path(fp): return f"{fp[:2]}/{fp}.json"

def tree(repo, commit):
    out = git(repo, "ls-tree", "-rz", commit).decode().split("\0")[:-1] if commit else []
    return {x.split("\t")[1]: x.split()[2] for x in out if x.split("\t")[1] != "store.json"}
def blobs(repo, ids):
    ids = list(ids); out = git(repo, "cat-file", "--batch", inp="\n".join(ids).encode() + b"\n") if ids else b""; res, p = {}, 0
    for i in ids: e = out.index(b"\n", p); n = int(out[p:e].split()[2]); res[i] = out[e + 1:e + 1 + n]; p = e + n + 2
    return res
def commit(repo, base, changed):
    """Commit `base` tree plus changed {path: bytes}; parent is base."""
    with tempfile.TemporaryDirectory() as t:
        e = {"GIT_INDEX_FILE": t + "/index"}; files = list(changed)
        for i, f in enumerate(files): pathlib.Path(t, str(i)).write_bytes(changed[f])
        ids = git(repo, "hash-object", "-w", "--no-filters", "--stdin-paths", inp="".join(f"{t}/{i}\n" for i in range(len(files))).encode()).decode().split()
        if base: git(repo, "read-tree", base, env=e)
        git(repo, "update-index", "--index-info", inp="".join(f"100644 {i}\t{f}\n" for i, f in zip(ids, files)).encode(), env=e)
        return git(repo, "commit-tree", git(repo, "write-tree", env=e).decode().strip(), *(["-p", base] if base else []), "-m", "evidence").decode().strip()

class Files:
    """Local state: one file per fingerprint in the Git common directory. Git is touched only by sync."""
    def __init__(s, repo): s.repo = pathlib.Path(repo); s.dir = s.repo / "notaro"
    def find(s, fp):
        try: return json.loads((s.dir / path(fp)).read_bytes())
        except FileNotFoundError: return empty()
    def update(s, fp, f):
        p = s.dir / path(fp); p.parent.mkdir(parents=True, exist_ok=True)
        with open(s.dir / (fp[:2] + ".lock"), "w") as l:                 # released by the kernel if the process dies
            fcntl.flock(l, fcntl.LOCK_EX); old = s.find(fp); new = f(old)
            if new != old:
                tmp = p.with_suffix(f".{uuid.uuid4().hex}.tmp")
                with open(tmp, "wb") as h: h.write(dumps(new)); h.flush(); os.fsync(h.fileno())
                os.replace(tmp, p)
        return new
    def apply(s, fp, op, token): s.update(fp, lambda st: apply(st, op, token))
    def all(s): return {f"{p.parent.name}/{p.name}": p.read_bytes() for p in s.dir.glob("??/*.json")}
    def fetch(s):
        r = git(s.repo, "ls-remote", "origin", REF).decode().split()
        if not r: return None
        # An empty refmap: otherwise Git also moves refs/remotes/origin/..., and concurrent fetches fail on that ref.
        git(s.repo, "fetch", "-q", "--no-tags", "--refmap=", "origin", REF)
        return r[0] if git(s.repo, "cat-file", "-e", r[0], ok=False).returncode == 0 else s.fetch()
    def refresh(s, tip=None):
        tip = tip or s.fetch(); local = s.all(); remote = tree(s.repo, tip)
        differ = {f: i for f, i in remote.items() if f not in local or hashlib.sha1(b"blob %d\0" % len(local[f]) + local[f]).hexdigest() != i}
        data = blobs(s.repo, set(differ.values()))
        for f, i in differ.items(): s.update(f[3:-5], lambda st, d=data[i]: join(st, json.loads(d)))
        return tip, remote
    def publish(s, attempts=8):
        for n in range(attempts):
            tip, remote = s.refresh()                                    # local now contains everything at the tip
            changed = {f: d for f, d in s.all().items() if hashlib.sha1(b"blob %d\0" % len(d) + d).hexdigest() != remote.get(f)}
            if not changed: return
            c = commit(s.repo, tip, changed)
            if git(s.repo, "push", "-q", "--no-verify", "origin", f"{c}:{REF}", ok=False).returncode == 0: return
            time.sleep(random.random() * .1 * 2 ** n)
        raise GitError("publish: attempts exhausted")

class GitRef:
    """Local state: the branch itself, one commit per mutation, compare-and-swap on its tip, five attempts (as in #2)."""
    def __init__(s, repo): s.repo = repo
    def tip(s): r = git(s.repo, "rev-parse", "-q", "--verify", REF, ok=False); return r.stdout.decode().strip() or None
    def find(s, fp, tip=None):
        r = git(s.repo, "show", f"{tip or s.tip()}:{path(fp)}", ok=False); return json.loads(r.stdout) if r.returncode == 0 else empty()
    def apply(s, fp, op, token):
        for n in range(5):
            tip = s.tip(); old = s.find(fp, tip); new = apply(old, op, token)
            if new == old: return
            c = commit(s.repo, tip, {path(fp): dumps(new)})
            if git(s.repo, "update-ref", REF, c, tip or "0" * 40, ok=False).returncode == 0: return
            time.sleep(random.random() * .02 * 2 ** n)
        raise GitError("local ref: attempts exhausted")

def bare(where): git(".", "init", "-q", "--bare", where); return where
def writer(kind, repo, fp, bar, q):
    s = kind(repo); bar.wait(); t = time.perf_counter()
    try: s.apply(fp, [uuid.uuid4().hex, "fail", None], {}); q.put(time.perf_counter() - t)
    except GitError: q.put(None)
def contention(reps):
    print(f"contention, {os.cpu_count()} cores, {reps} repetitions: out of attempts / writes, median and maximum ms")
    for same in (False, True):
        for n in (8, 16, 32):
            row = []
            for kind in (GitRef, Files):
                got = []; lost = 0
                for _ in range(reps):
                    with tempfile.TemporaryDirectory() as t:
                        repo = bare(t + "/r"); GitRef(repo).apply("ff" * 32, ["0", "fail", None], {}); bar, q = mp.Barrier(n), mp.Queue()
                        ps = [mp.Process(target=writer, args=(kind, repo, hashlib.sha256(b"k" if same else b"%d" % i).hexdigest(), bar, q)) for i in range(n)]
                        [p.start() for p in ps]; got += [q.get() for _ in ps]; [p.join() for p in ps]
                        if kind is Files and same: lost += n - len(Files(repo).find(hashlib.sha256(b"k").hexdigest())["events"])
                done = [x * 1000 for x in got if x is not None]
                assert not lost; row.append(f"{kind.__name__}: {got.count(None):>3}/{len(got)} {statistics.median(done):7.1f} {max(done):7.1f}")
            print(f"  {n:>2} writers, {'same fingerprint     ' if same else 'different fingerprints'}  " + "   ".join(row), flush=True)

KEYS = [hashlib.sha256(b"key%d" % i).hexdigest() for i in range(6)]
def crash_writer(repo, log, seed):
    r = random.Random(seed); s = Files(repo)
    with open(log, "a", buffering=1) as l:
        while True:
            fp = r.choice(KEYS); token = s.find(fp)["events"]; time.sleep(r.random() * .02)
            kind = r.choice(("pass", "pass", "fail", "comp")); op = [uuid.uuid4().hex, kind, r.choice("XY") if kind == "comp" else None]
            l.write(json.dumps(["intent", fp, op]) + "\n"); s.apply(fp, op, token); l.write(json.dumps(["ack", fp, op]) + "\n")
def crash_syncer(repo, seed):
    r = random.Random(seed); s = Files(repo)
    while True:
        try: r.choice((s.publish, s.refresh))()
        except GitError as e:
            if "exhausted" not in str(e) and "couldn't find remote ref" not in str(e): print("   sync error:", e, flush=True)
        time.sleep(r.random() * .05)
def crash(seconds, seed):
    r = random.Random(seed); kills = 0
    with tempfile.TemporaryDirectory() as t:
        bare(t + "/remote"); clones = [bare(f"{t}/c{i}") for i in range(2)]
        for c in clones: git(c, "remote", "add", "origin", t + "/remote")
        def start(i): return mp.Process(target=crash_writer, args=(clones[i % 2], f"{t}/log{i}", r.random())) if i < 4 else mp.Process(target=crash_syncer, args=(clones[i % 2], r.random()))
        ps = [start(i) for i in range(7)]; [p.start() for p in ps]; end = time.time() + seconds
        while time.time() < end:
            time.sleep(r.random() * .25); i = r.randrange(len(ps)); os.kill(ps[i].pid, signal.SIGKILL); ps[i].join(); kills += 1; ps[i] = start(i); ps[i].start()
        for p in ps: os.kill(p.pid, signal.SIGKILL); p.join()
        for _ in range(2):
            for c in clones: Files(c).publish()
        a, b = (Files(c).all() for c in clones); remote = blobs(t + "/remote", tree(t + "/remote", REF).values())
        shared = {f: remote[i] for f, i in tree(t + "/remote", REF).items()}; assert a == b == shared, "clones and remote differ"
        intents, acks = {}, {}
        for i in range(4):
            for line in open(f"{t}/log{i}"):
                try: what, fp, op = json.loads(line)
                except ValueError: continue                              # cut off by a kill
                (acks if what == "ack" else intents)[op[0]] = (fp, op)
        final = {f[3:-5]: json.loads(d) for f, d in a.items()}
        lost = [o for fp, o in acks.values() if o[1] == "fail" and o[0] not in final[fp]["events"]]
        alien = [i for s in final.values() for i in s["events"] if i not in intents]
        assert not lost and not alien, (lost, alien)
        merges = git(t + "/remote", "rev-list", "--merges", "--count", REF).decode().strip(); n = git(t + "/remote", "rev-list", "--count", REF).decode().strip()
        print(f"crash, seed {seed}: {kills} kills, {len(acks)} acknowledged operations, {n} shared commits, {merges} merge commits: no acknowledged invalidation lost, clones and remote identical", flush=True)

def scale(n):
    with tempfile.TemporaryDirectory() as t:
        bare(t + "/remote"); a, b = bare(t + "/a"), bare(t + "/b")
        for c in (a, b): git(c, "remote", "add", "origin", t + "/remote")
        s = Files(a); body = dumps({"events": {}, "record": ["0" * 32, "pass", None], "pad": "x" * 400})
        for i in range(n):
            fp = hashlib.sha256(b"%d" % i).hexdigest(); p = s.dir / path(fp); p.parent.mkdir(parents=True, exist_ok=True); p.write_bytes(body.replace(b"0" * 32, fp[:32].encode()))
        def timed(label, f): x = time.perf_counter(); f(); print(f"  {label:48} {time.perf_counter() - x:6.2f} s", flush=True)
        print(f"scale, {n} records, no dirty tracking"); timed("first publish of everything", s.publish); timed("publish, nothing new", s.publish)
        s.apply("ab" * 32, ["1", "fail", None], {}); timed("publish, one new record", s.publish); timed("first refresh of an empty clone (fsync per record)", Files(b).refresh)
        timed("refresh, nothing new", Files(b).refresh)

if __name__ == "__main__":
    p = argparse.ArgumentParser(); p.add_argument("what", choices=("contention", "crash", "scale")); p.add_argument("--n", type=int); a = p.parse_args()
    if a.what == "contention": contention(a.n or 5)
    elif a.what == "crash": [crash(8, s) for s in range(a.n or 3)]
    else: scale(a.n or 10_000)
