"""A JSON/stdio provider that shares no code with Notaro: an input, or a store that keeps one linear history in a file."""
import contextlib, json, os, pathlib, sys

if os.name == "nt":
    import msvcrt
    lock = lambda f: msvcrt.locking(f.fileno(), msvcrt.LK_LOCK, 1)
    unlock = lambda f: (f.flush(), f.seek(0), msvcrt.locking(f.fileno(), msvcrt.LK_UNLCK, 1))
else:
    import fcntl
    lock, unlock = lambda f: fcntl.flock(f, fcntl.LOCK_EX), lambda f: None

mode, *rest = sys.argv[1:]
request = json.load(sys.stdin)
print("plugin diagnostics", file=sys.stderr)
PROVENANCE = {"identity": "python-plugin", "version": os.environ.get("PLUGIN_VERSION", "1.0.0")}


def answer(**properties):
    print(json.dumps({"version": 1, **properties}))


@contextlib.contextmanager
def state(path):
    """A record and a counter per fingerprint. A writer that has not seen the latest counter does not get its record in."""
    with open(path, "a+") as f:
        f.seek(0)
        lock(f)
        content = json.loads(f.read() or "{}")
        yield content
        f.seek(0), f.truncate(), f.write(json.dumps(content)), unlock(f)


if mode == "store":
    operation = request["operation"]
    with open(rest[0] + ".log", "a") as log:
        log.write(json.dumps([operation, request.get("fingerprints")]) + "\n")
    with state(rest[0]) as entries:
        if operation == "find":
            answer(lookups={f: {"revision": str(entries.get(f, [0])[0]), "record": entries.get(f, [0, None])[1]} for f in request["fingerprints"]})
        elif operation in ("put", "remove"):
            record = request.get("record")
            fingerprint = record["fingerprint"] if record else request["fingerprint"]
            counter, current = entries.get(fingerprint, [0, None])
            seen = request["observedRevision"] == str(counter)
            if record and not seen:
                answer(result="superseded")
            else:
                entries[fingerprint] = [counter + 1, record]
                answer(result="applied")
        else:
            answer(result="notSupported")
elif mode == "value":
    answer(value=json.loads(pathlib.Path(rest[0]).read_text()), provenance=PROVENANCE, future="ignored")
elif mode == "per-validation":  # A folder with a file for every target. Its content only matters for that validation.
    file = pathlib.Path(rest[0]) / pathlib.PurePosixPath(request["validation"].get("target") or "command").name
    answer(value=[request["validation"]["identity"], file.read_text()], provenance=PROVENANCE)
elif mode == "raw":
    print(rest[0])
elif mode == "fail":
    answer(value=1, provenance=PROVENANCE)
    sys.exit(7)
