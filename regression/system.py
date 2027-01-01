"""What differs between operating systems, so that the scenarios themselves do not."""
import contextlib, hashlib, os, pathlib, platform, shutil, signal, stat, subprocess, sys, tarfile, threading, time

NAME = {"Linux": "linux", "Windows": "windows", "Darwin": "macos"}[platform.system()]
WINDOWS = NAME == "windows"
ARCHITECTURE = {"x86_64": "x64", "amd64": "x64", "aarch64": "arm64", "arm64": "arm64"}[platform.machine().lower()]
RUNTIME = {"linux": "linux", "windows": "win", "macos": "osx"}[NAME] + "-" + ARCHITECTURE
EXECUTABLE = "notaro.exe" if WINDOWS else "notaro"


def _git_shell(name):
    """Git brings a shell to Windows. The 'bash' on the path there may be the one of WSL, which is another system."""
    if not WINDOWS:
        return name
    root = pathlib.Path(shutil.which("git")).resolve()
    return next(str(p / "usr/bin" / f"{name}.exe") for p in root.parents if (p / "usr/bin" / f"{name}.exe").exists())


SH, BASH = _git_shell("sh"), _git_shell("bash")


def environment(variables):
    """Adds the small programs of a Unix system, which also come with Git, behind everything else."""
    return variables | {"PATH": variables.get("PATH", variables.get("Path", "")) + os.pathsep + str(pathlib.Path(SH).parent)} if WINDOWS else variables


def remove(folder, ignore_errors=True):
    """Git marks its objects as read-only, and Windows then refuses to delete them."""
    if WINDOWS:
        for parent, _, files in os.walk(folder):
            for file in files:
                with contextlib.suppress(OSError):
                    os.chmod(os.path.join(parent, file), stat.S_IWRITE)
    shutil.rmtree(folder, ignore_errors=ignore_errors)


def verify_checksums(folder):
    """Every listed file that exists must be the right one."""
    for line in (folder / "SHA256SUMS").read_text().splitlines():
        expected, name = line.split(maxsplit=1)
        file = folder / name.lstrip("*")
        if file.exists() and hashlib.sha256(file.read_bytes()).hexdigest() != expected:
            raise RuntimeError(f"{name} does not have its published checksum")


def extract(archive, name, folder):
    with tarfile.open(archive) as source:
        target = folder / name
        target.write_bytes(source.extractfile(name).read())
        target.chmod(0o755)


# A process that can be interrupted alone, together with everything that it starts.
GROUP = {"creationflags": subprocess.CREATE_NEW_PROCESS_GROUP} if WINDOWS else {}
SESSION = GROUP if WINDOWS else {"start_new_session": True}


def cancel(process):
    """Asks one process to end. Windows has only console events for that, and they reach a whole group."""
    process.send_signal(signal.CTRL_BREAK_EVENT if WINDOWS else signal.SIGTERM)


def interrupt(process):
    """What Ctrl+C in a terminal does to a process of its own SESSION. Only Ctrl+Break can be sent to a group on Windows."""
    process.send_signal(signal.CTRL_BREAK_EVENT) if WINDOWS else os.killpg(process.pid, signal.SIGINT)


def processes_about(text):
    """Command lines of the processes that mention a text."""
    if WINDOWS:
        query = ["powershell", "-NoProfile", "-Command", "[Console]::OutputEncoding = [Text.Encoding]::UTF8; Get-CimInstance Win32_Process | ForEach-Object { \"$($_.ProcessId) $($_.CommandLine)\" }"]
        lines = subprocess.run(query, capture_output=True, text=True, check=True).stdout.splitlines()
        return [line for line in lines if str(text).lower() in line.lower()]
    return [line for line in subprocess.run(["pgrep", "-fl" if NAME == "macos" else "-af", str(text)], capture_output=True, text=True).stdout.splitlines() if "pgrep" not in line]


class Pipe:
    """A named pipe with one reader. It reads everything, or goes away after the first bytes."""

    def __init__(self, folder, breaks=False):
        self.lines, self.breaks = [], breaks
        if WINDOWS:
            import _winapi
            self.path = rf"\\.\pipe\notaro-regression-{os.getpid()}-{time.monotonic_ns()}"
            self.handle = _winapi.CreateNamedPipe(self.path, _winapi.PIPE_ACCESS_INBOUND if hasattr(_winapi, "PIPE_ACCESS_INBOUND") else 1, 0, 1, 65536, 65536, 0, 0)
        else:
            self.path = folder / f"pipe-{time.monotonic_ns()}"
            os.mkfifo(self.path)
        self.thread = threading.Thread(target=self._read, daemon=True)
        self.thread.start()

    def _read(self):
        data = b""
        if WINDOWS:
            import _winapi
            try:
                _winapi.ConnectNamedPipe(self.handle, False)
                while True:
                    data += _winapi.ReadFile(self.handle, 1 if self.breaks else 65536)[0]
                    if self.breaks:
                        break
            except OSError:
                pass  # The writer has closed its end.
            _winapi.CloseHandle(self.handle)
        else:
            with open(self.path, "rb", buffering=0) as source:
                data = source.read(1) if self.breaks else source.readall()
        self.lines = data.decode().splitlines()

    def finish(self):
        self.thread.join(10)
        return self.lines


def child_processor_seconds():
    """Of every child that has ended, or None where the system does not add them up."""
    if WINDOWS:
        return None
    import resource
    usage = resource.getrusage(resource.RUSAGE_CHILDREN)
    return usage.ru_utime + usage.ru_stime


def terminal(command, cwd, env, timeout):
    """Runs a command in a real terminal and returns its exit code and the raw output."""
    env, deadline = env | {"TERM": "xterm-256color"}, time.monotonic() + timeout
    if WINDOWS:
        import winpty  # The package pywinpty.
        process, output = winpty.PtyProcess.spawn(command, cwd=str(cwd), env=env, dimensions=(50, 200)), ""
        stop = threading.Timer(timeout, lambda: process.terminate(force=True))
        stop.start()
        try:
            while True:
                output += process.read(65536)
        except EOFError:
            pass
        finally:
            stop.cancel()
        return process.wait(), output
    import pty, select
    pid, master = pty.fork()
    if pid == 0:
        os.chdir(cwd)
        os.execvpe(command[0], command, env)
    output = b""
    while True:
        ready, _, _ = select.select([master], [], [], 1)
        if ready:
            try:
                data = os.read(master, 65536)
            except OSError:
                data = b""
            if not data:
                break
            output += data
        if time.monotonic() > deadline:
            os.kill(pid, signal.SIGKILL)
            break
    _, status = os.waitpid(pid, 0)
    return os.waitstatus_to_exitcode(status), output.decode(errors="replace")
