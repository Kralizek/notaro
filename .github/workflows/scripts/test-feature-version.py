#!/usr/bin/env python3
"""A changed feature must not be skipped silently, and an unreadable registry must not look like an unpublished version."""
import http.server, io, json, pathlib, subprocess, sys, tarfile, tempfile, threading, unittest

SCRIPT = pathlib.Path(__file__).with_name("feature-version.py")
NAME = "kralizek/notaro/notaro"
INSTALL = b"#!/bin/sh\necho install\n"


def description(version="1.0.0", **more):
    return json.dumps({"id": "notaro", "version": version, **more}).encode()


def layer(**files):
    buffer = io.BytesIO()
    with tarfile.open(fileobj=buffer, mode="w") as archive:
        for name, data in files.items():
            entry = tarfile.TarInfo("./" + name)
            entry.size = len(data)
            archive.addfile(entry, io.BytesIO(data))
    return buffer.getvalue()


def registry(version=None, blob=None, status=404):
    """Responses by path. Other paths get the status."""
    answers = {"/token": b'{"token": "t"}'}
    if version:
        answers[f"/v2/{NAME}/manifests/{version}"] = b'{"layers": [{"digest": "sha256:0"}]}'
    if blob:
        answers[f"/v2/{NAME}/blobs/sha256:0"] = blob

    class Handler(http.server.BaseHTTPRequestHandler):
        def do_GET(self):
            path = self.path.split("?")[0]
            allowed = path == "/token" or self.headers["Authorization"] == "Bearer t"
            body = answers.get(path) if allowed else None
            self.send_response(200 if body else status if allowed else 401)
            self.send_header("Content-Length", str(len(body or b"")))
            self.end_headers()
            self.wfile.write(body or b"")

        def log_message(self, *_):
            pass

    return http.server.ThreadingHTTPServer(("127.0.0.1", 0), Handler)


def check(server, install=INSTALL, local=description()):
    with server, tempfile.TemporaryDirectory() as folder:
        threading.Thread(target=server.serve_forever, daemon=True).start()
        (pathlib.Path(folder) / "install.sh").write_bytes(install)
        (pathlib.Path(folder) / "devcontainer-feature.json").write_bytes(local)
        try:
            return subprocess.run([sys.executable, SCRIPT, folder, f"http://127.0.0.1:{server.server_port}"], capture_output=True, text=True, timeout=60)
        finally:
            server.shutdown()


class FeatureVersion(unittest.TestCase):
    def accepted(self, r, output):
        self.assertEqual((r.returncode, r.stdout), (0, output + "\n"), r.stderr)

    def refused(self, r, message):
        self.assertEqual((r.returncode, r.stdout), (1, ""), r.stderr)
        self.assertIn(message, r.stderr)

    def published(self, install=INSTALL, text=description()):
        return registry("1.0.0", layer(**{"install.sh": install, "devcontainer-feature.json": text, "README.md": b"text"}))

    def test_an_unknown_version_is_new(self):
        self.accepted(check(registry()), "new")

    def test_the_same_content_is_published(self):
        self.accepted(check(self.published(text=json.dumps(json.loads(description()), indent=4).encode())), "published")

    def test_another_installer_needs_a_new_version(self):
        self.refused(check(self.published(install=b"old")), "published with other content")

    def test_another_description_needs_a_new_version(self):
        self.refused(check(self.published(text=description(options={}))), "published with other content")

    def test_missing_content_is_an_error(self):
        self.refused(check(registry("1.0.0")), "is missing in the registry")

    def test_an_unreadable_registry_is_an_error(self):
        self.refused(check(registry(status=403)), "The registry cannot be read")

    def test_a_prerelease_is_refused(self):
        self.refused(check(registry(), local=description("1.1.0-alpha.1")), "is not stable")


if __name__ == "__main__":
    unittest.main()
