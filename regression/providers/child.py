"""The wrapped command of the scenarios. Every start leaves a marker, so that no report has to be trusted for it."""
import json, os, pathlib, signal, sys, time, uuid

markers = pathlib.Path(os.environ["PROBE"]) / "child"
markers.mkdir(parents=True, exist_ok=True)
(markers / uuid.uuid4().hex).write_text("")
action, *rest = sys.argv[1:]
if action == "exit":
    sys.exit(int(rest[0]))
if action == "append":
    with open(rest[0], "a") as f:
        f.write("changed\n")
    sys.exit(int(rest[1]))
if action == "outside":  # The result depends on something that is no input.
    sys.exit(int(pathlib.Path(rest[0]).read_text()))
if action == "wait":  # Reports its start, then ends with the code that somebody writes.
    gate = os.environ.get("PROBE_GATE", rest[0])  # Another gate for the same validation.
    pathlib.Path(gate + ".started").write_text("")
    while not (os.path.exists(gate) and os.path.getsize(gate)):
        time.sleep(0.02)
    sys.exit(int(pathlib.Path(gate).read_text()))
if action == "print":
    print(json.dumps(rest))
    print("child error output", file=sys.stderr)
if action == "kill":
    os.kill(os.getpid(), signal.SIGKILL)
