#!/usr/bin/env python3
"""The Dev Container Feature has its own version, without a Git tag: the registry knows which versions exist.

Fails when the version of features/notaro is published with other content, because the publishing tool would silently skip it.
Otherwise prints 'new' or 'published'. FOLDER and REGISTRY are for tests.
"""
import io, json, pathlib, re, subprocess, sys, tarfile

root = pathlib.Path(__file__).resolve().parents[3]
folder = pathlib.Path(sys.argv[1]) if len(sys.argv) > 1 else root / "features/notaro"
registry, name = sys.argv[2] if len(sys.argv) > 2 else "https://ghcr.io", "kralizek/notaro/notaro"


def get(path, *headers):
    """Status and body. curl does not send the token to the storage that the registry redirects to."""
    command = ["curl", "--silent", "--show-error", "--location", "--retry", "3", "--write-out", "%{stderr}%{http_code}", *(a for h in headers for a in ("--header", h)), registry + path]
    r = subprocess.run(command, capture_output=True, check=False)
    status = r.stderr.decode()[-3:]
    if r.returncode != 0 or status not in ("200", "404"):
        sys.exit(f"The registry cannot be read, so the version cannot be checked: {path}: {r.stderr.decode()}")
    return status, r.stdout


def content(install, description):
    return install, json.loads(description)


local = content((folder / "install.sh").read_bytes(), (folder / "devcontainer-feature.json").read_bytes())
version = local[1]["version"]
if not re.fullmatch(r"(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)", version):
    sys.exit(f"The version {version} of the feature is not stable. A prerelease would take over the tags 'latest' and '1'.")
token = "Authorization: Bearer " + json.loads(get(f"/token?scope=repository:{name}:pull")[1])["token"]
status, manifest = get(f"/v2/{name}/manifests/{version}", token, "Accept: application/vnd.oci.image.manifest.v1+json")
if status == "404":
    print("new")
    sys.exit()
status, layer = get(f"/v2/{name}/blobs/{json.loads(manifest)['layers'][0]['digest']}", token)
if status != "200":
    sys.exit(f"The content of version {version} is missing in the registry.")
with tarfile.open(fileobj=io.BytesIO(layer)) as archive:
    files = {pathlib.PurePosixPath(m.name).name: archive.extractfile(m).read() for m in archive if m.isfile()}
if content(files["install.sh"], files["devcontainer-feature.json"]) != local:
    sys.exit(f"Version {version} of the feature is published with other content. Increase the version in features/notaro/devcontainer-feature.json.")
print("published")
