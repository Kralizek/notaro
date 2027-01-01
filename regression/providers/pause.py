"""A step of a build that waits. pause.py FILE creates FILE.reached and ends when FILE.go exists, or fails after a minute."""
import pathlib, sys, time

pathlib.Path(sys.argv[1] + ".reached").touch()
for _ in range(600):
    if pathlib.Path(sys.argv[1] + ".go").exists():
        sys.exit(0)
    time.sleep(0.1)
sys.exit(1)
