#!/usr/bin/env bash
# The Docker-in-Docker Feature starts its daemon asynchronously.
set -euo pipefail

if timeout "${NOTARO_DOCKER_READY_TIMEOUT:-90}s" bash -c '
    until timeout 5s docker info >/dev/null 2>&1; do
        sleep 1
    done
'; then
    echo "Docker daemon is ready."
    exit 0
fi

echo "Docker daemon did not become ready; check the Docker-in-Docker startup log." >&2
timeout 5s docker version >&2 || true
if [[ -f /tmp/dockerd.log ]]; then
    sudo -n tail -n 100 /tmp/dockerd.log >&2 || true
fi
exit 1
