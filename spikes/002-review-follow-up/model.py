#!/usr/bin/env python3
"""Executable model of per-fingerprint store state (issue #2, D5/S2). Not product code.

Several clones each hold one state. Operations observe a clone's state, run, and are applied later, possibly after the
state has moved on. Clones merge pairwise in any order, so criss-cross histories and repeated merges are included.
The oracle never looks at a design's state: it evaluates the agreed rules on the set of operations a clone has received.

Oracle, for the operations K known at some place:
  invalidation        blocks every record that did not observe it
  composition         blocks every record of another structure, and every direct attestation, that did not observe it
  direct attestation  is void if it had observed a composition that was still eligible (composition precedence)
  registering a structure that is already current is a no-op
"""
import argparse, collections, hashlib, itertools, multiprocessing, random

Op = collections.namedtuple("Op", "id kind digest seen")          # kind: pass | fail | comp; seen: observed op ids

# ---------------------------------------------------------------- oracle
def eligible(op, known, ops):
    if op.kind == "fail": return False
    for o in (ops[i] for i in known):
        if o.id == op.id or o.id in op.seen: continue
        if o.kind == "fail": return False
        if o.kind == "comp" and not (op.kind == "comp" and op.digest == o.digest): return False
    return op.kind == "comp" or oracle(op.seen, ops)[0] != "comp"

def oracle(known, ops):
    good = [ops[i] for i in known if eligible(ops[i], known, ops)]
    comps = {o.digest for o in good if o.kind == "comp"}
    assert len(comps) <= 1
    return ("comp", comps.pop()) if comps else ("pass", None) if good else ("miss", None)

# ---------------------------------------------------------------- designs: empty, token(state), apply(state, op, token), join, verdict
class Events:
    """Proposed. State = (events, record). An event is an invalidation or the claim of one composition's structure.
    The record is kept only while it is eligible, so what it observed need not be stored."""
    name = "event set (proposed)"
    empty = (frozenset(), None); strict = True                                                # assert the uniqueness argument
    claim_id = staticmethod(lambda op: op.id)
    def token(s, st): return st[0]
    def survives(s, rec, new): return rec is not None and all(k == "comp" and rec[1] == "comp" and d == rec[2] for _, k, d in new)
    def join(s, a, b):
        keep = [r for r, new in ((a[1], b[0] - a[0]), (b[1], a[0] - b[0])) if s.survives(r, new)]
        assert not s.strict or len({r[1:] for r in keep}) <= 1, "two different records survived"
        return a[0] | b[0], max(keep, default=None)
    def apply(s, st, op, token):
        cur = st[1]
        if op.kind == "pass" and cur and cur[1] == "comp": return st                       # precedence: superseded
        if op.kind == "comp" and cur and cur[1:] == ("comp", op.digest): return st         # equivalent: no-op
        if op.kind == "fail": delta = token | {(op.id, "fail", None)}, None
        elif op.kind == "comp": delta = token | {(s.claim_id(op), "comp", op.digest)}, (op.id, "comp", op.digest)
        else: delta = token, (op.id, "pass", None)
        return s.join(st, delta)
    def verdict(s, st): return st[1][1:] if st[1] else ("miss", None)

class EventsByStructure(Events):
    name = "event set, claim id = structure only"; strict = False
    claim_id = staticmethod(lambda op: "s" + op.digest)

class Synthetic:
    """My first proposal: invalidation set + record with `cleared`; a composition conflict adds a derived invalidation."""
    empty = (frozenset(), None)
    def __init__(s, by): s.by, s.name = by, f"invalidation set, conflict id from {by}"
    def cid(s, a, b, inv):
        k = {"revisions": sorted((a[0], b[0])), "structures": sorted((a[2], b[2])), "structures + epoch": (sorted((a[2], b[2])), sorted(inv))}[s.by]
        return "c" + hashlib.sha256(repr(k).encode()).hexdigest()[:12]
    def token(s, st): return st[0], st[1] and st[1][0]                                      # also the record it saw
    def join(s, a, b):
        inv = a[0] | b[0]; keep = {r for r in (a[1], b[1]) if r and inv <= r[3]}
        if any(r[1] == "comp" for r in keep): keep = {r for r in keep if r[1] == "comp"}
        if len({r[2] for r in keep}) > 1: x, y = keep; return inv | {s.cid(x, y, inv)}, None
        return inv, max(keep, key=lambda r: r[0], default=None)
    def apply(s, st, op, token):
        cur, (token, saw) = st[1], token
        if op.kind == "pass" and cur and cur[1] == "comp": return st
        if op.kind == "comp" and cur and cur[1:3] == ("comp", op.digest): return st
        if op.kind == "fail": return s.join(st, (token | {str(op.id)}, None))
        rec = (op.id, op.kind, op.digest, token)
        # sequential replacement of an observed structure: retire the old one, deterministically
        if op.kind == "comp" and cur and cur[1] == "comp" and saw == cur[0]:
            i = "x" + str(cur[0]); return token | {i}, rec[:3] + (token | {i},)
        return s.join(st, (token, rec))
    def verdict(s, st): return st[1][1:3] if st[1] else ("miss", None)

class Previous:
    """The design recorded in #2: one envelope at the tip, `previous` graph, tombstones, greater revision on ties."""
    name = "`previous` graph (recorded in #2)"; empty = None
    def token(s, st): return st
    def before(s, a, b): return any(p == a or s.before(a, p) for p in b[3])
    def join(s, a, b):
        if a == b or b is None: return a
        if a is None: return b
        if s.before(a, b): return b
        if s.before(b, a): return a
        if "fail" in (a[1], b[1]) and a[1] != b[1]: return a if a[1] == "fail" else b
        if a[1] != b[1]: return a if a[1] == "comp" else b
        if a[1] == "comp" and a[2] != b[2]: x, y = sorted((a, b)); return (max(x[0], y[0]) + .5, "fail", None, (x, y))
        return max(a, b, key=lambda r: r[0])
    def apply(s, st, op, token):
        if st and op.kind == "pass" and st[1] == "comp": return st
        if st and op.kind == "comp" and st[1:3] == ("comp", op.digest): return st
        return s.join(st, (op.id, op.kind, op.digest, (token,) if token else ()))
    def verdict(s, st): return st[1:3] if st and st[1] != "fail" else ("miss", None)

DESIGNS = [Previous(), Synthetic("revisions"), Synthetic("structures"), Synthetic("structures + epoch"), EventsByStructure(), Events()]

# ---------------------------------------------------------------- histories
# steps: ("start", clone, slot) | ("end", slot, kind, digest) | ("dup", slot) | ("sync", to, from)
def play(design, steps, ids, clones):
    """Returns ops, per-clone knowledge, per-clone state and whether any clone was ever wrong on the way."""
    ops, know, st, slots, done, ids, wrong = {}, [frozenset()] * clones, [design.empty] * clones, {}, {}, iter(ids), None
    for n, x in enumerate(steps):
        if x[0] == "start": slots[x[2]] = (x[1], know[x[1]], design.token(st[x[1]])); continue
        if x[0] == "end":
            c, seen, token = slots.pop(x[1]); op = Op(next(ids), x[2], x[3], seen); now = oracle(know[c], ops)
            st[c] = design.apply(st[c], op, token); done[x[1]] = (c, op, token)
            if op.kind == "comp" and now == ("comp", op.digest): continue                     # no-op, not an event
            ops[op.id] = op; know[c] |= {op.id}
        elif x[0] == "dup":
            c, op, token = done[x[1]]; now = oracle(know[c], ops)                             # same operation applied again
            st[c] = design.apply(st[c], op, token)
            if op.id not in ops and now != ("comp", op.digest): ops[op.id] = op; know[c] |= {op.id}  # was a no-op: takes effect now
        else:
            _, c, d = x; st[c] = design.join(st[c], st[d]); know[c] |= know[d]
        if wrong is None and design.verdict(st[c]) != oracle(know[c], ops): wrong = n
    return ops, know, st, wrong

def judge(design, steps, ids, clones, rnd=None):
    ops, know, st, wrong = play(design, steps, ids, clones)
    truth = oracle(frozenset().union(*know), ops); finals = set()
    for p in itertools.permutations(range(clones)):                                          # merge order
        acc = st[p[0]]
        for k in p[1:]: acc = design.join(acc, st[k])
        finals.add((acc, design.verdict(acc)))
        if clones > 2:                                                                       # grouping, and repeats
            r = design.join(st[p[0]], fold(design.join, [st[k] for k in p[1:]])); finals.add((r, design.verdict(r)))
        r = design.join(acc, st[p[0]]); finals.add((r, design.verdict(r)))
    vs = {v for _, v in finals}
    return dict(wrong_on_the_way=wrong is not None, order=len(vs) > 1, state=len(finals) > 1,
                unsafe=any(v != truth and v[0] != "miss" for v in vs), lost=truth[0] != "miss" and ("miss", None) in vs)

def fold(f, xs):
    acc = xs[0]
    for x in xs[1:]: acc = f(acc, x)
    return acc

def random_history(seed):
    r = random.Random(seed); clones = r.choice((2, 3, 4)); steps, busy, finished, n = [], {}, [], 0
    for _ in range(r.randint(4, 18)):
        x = r.random()
        if x < .35 and len(busy) < 3: busy[n] = 1; steps.append(("start", r.randrange(clones), n)); n += 1
        elif x < .7 and busy:
            k = r.choice(sorted(busy)); del busy[k]; kind = r.choice(("pass", "fail", "comp", "comp"))
            steps.append(("end", k, kind, r.choice("XYZ") if kind == "comp" else None)); finished.append(k)
        elif x < .75 and finished: steps.append(("dup", r.choice(finished)))
        else:
            a, b = r.sample(range(clones), 2); steps.append(("sync", a, b))
    return steps, r.sample(range(1, 1000), n + 1), clones                                    # ids random: clock skew

def chunk(args):
    lo, hi = args; out = {d.name: collections.Counter() for d in DESIGNS}
    for s in range(lo, hi):
        steps, ids, clones = random_history(s)
        for d in DESIGNS: out[d.name].update({k: int(v) for k, v in judge(d, steps, ids, clones).items()})
    return out

# exhaustive: atomic runs (start+end), stale runs (start..end with one step between) and syncs on two clones
def exhaustive(design, length):
    acts = [("run", c, k, g) for c in (0, 1) for k, g in (("pass", None), ("fail", None), ("comp", "X"), ("comp", "Y"))]
    acts += [("open", 0), ("open", 1)] + [("close", c, k, g) for c in (0, 1) for k, g in (("pass", None), ("fail", None), ("comp", "X"))]
    acts += [("sync", 0, 1), ("sync", 1, 0)]; count = 0; bad = collections.Counter()
    def walk(prefix, opened):
        if len(prefix) == length: yield prefix; return
        for a in acts:
            if a[0] == "open" and a[1] in opened or a[0] == "close" and a[1] not in opened: continue
            if a[0] == "sync" and (not prefix or prefix[-1] == a): continue
            yield from walk(prefix + [a], opened ^ {a[1]} if a[0] in ("open", "close") else opened)
    for h in walk([], frozenset()):
        steps, n, cur = [], 0, {}
        for a in h:
            if a[0] == "run": steps += [("start", a[1], n), ("end", n, a[2], a[3])]; n += 1
            elif a[0] == "open": steps.append(("start", a[1], n)); cur[a[1]] = n; n += 1
            elif a[0] == "close": steps.append(("end", cur.pop(a[1]), a[2], a[3]))
            else: steps.append(a)
        for ids in (range(1, n + 1), range(n, 0, -1)):
            count += 1; r = judge(design, steps, list(ids), 2); bad.update({k: int(v) for k, v in r.items()})
    return count, bad

def ex(args): return args, exhaustive(DESIGNS[args[0]], args[1])

def valid(steps):
    opened, closed = set(), set()
    for x in steps:
        if x[0] == "start": opened.add(x[2])
        elif x[0] == "end":
            if x[1] not in opened or x[1] in closed: return False
            closed.add(x[1])
        elif x[0] == "dup" and x[1] not in closed: return False
    return True

def smallest(args):
    """Smallest failing history among 12,000 random ones, after removing every step that is not needed."""
    i, prop = args; best = None
    for seed in range(12_000):
        steps, ids, clones = random_history(seed)
        if not judge(DESIGNS[i], steps, ids, clones)[prop]: continue
        j = 0
        while j < len(steps):
            t = steps[:j] + steps[j + 1:]
            steps, j = (t, 0) if valid(t) and judge(DESIGNS[i], t, ids, clones)[prop] else (steps, j + 1)
        if best is None or len(steps) < len(best[0]): best = steps, ids[:sum(x[0] == "end" for x in steps)]
    return DESIGNS[i].name, prop, best

if __name__ == "__main__":
    p = argparse.ArgumentParser(); p.add_argument("--random", type=int, default=100_000); p.add_argument("--exhaustive", type=int, default=4)
    p.add_argument("--no-counterexamples", action="store_true")
    a = p.parse_args(); cols = ("unsafe", "lost", "order", "state", "wrong_on_the_way")
    with multiprocessing.Pool() as pool:
        total = {d.name: collections.Counter() for d in DESIGNS}; k = max(1, a.random // 40)
        for part in pool.imap_unordered(chunk, [(i, min(i + k, a.random)) for i in range(0, a.random, k)]):
            for n, c in part.items(): total[n].update(c)
        print(f"random histories: {a.random}\n{'design':44}" + "".join(f"{c:>18}" for c in cols))
        for d in DESIGNS: print(f"{d.name:44}" + "".join(f"{total[d.name][c]:>18}" for c in cols), flush=True)
        print("\nexhaustive, two clones", flush=True)
        for (i, n), (count, bad) in pool.imap(ex, [(i, n) for n in range(1, a.exhaustive + 1) for i in (0, 5)]):
            print(f"  length {n}: {count:>8} histories  {DESIGNS[i].name:36} " + "  ".join(f"{c}={bad[c]}" for c in cols))
        if a.no_counterexamples: raise SystemExit
        print("\nsmallest counterexamples found (start clone slot; end slot kind structure; sync to from; ids in order of `end`)")
        for name, prop, best in pool.imap(smallest, [(i, q) for i in range(6) for q in ("unsafe", "order")]):
            print(f"  {name} | {prop}: " + ("none" if best is None else "; ".join(" ".join(str(y) for y in x if y is not None) for x in best[0]) + f"  ids={best[1]}"))
