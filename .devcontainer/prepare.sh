#!/usr/bin/env bash
set -euo pipefail

# The named volumes can predate an automatic UID change on a Linux host.
for dir in "$HOME/.local/share/notaro" "$HOME/.cache/notaro"; do
    if [[ ! -O "$dir" ]]; then
        sudo chown -R "$(id -u):$(id -g)" "$dir"
    fi
done
# shellcheck disable=SC2154 # The Dockerfile sets npm_config_cache.
mkdir -p "$GH_CONFIG_DIR" "$CLAUDE_CONFIG_DIR" "$NUGET_PACKAGES" "$DENO_DIR" "$npm_config_cache" "$TF_PLUGIN_CACHE_DIR"
chmod 700 "$HOME/.local/share/notaro" "$GH_CONFIG_DIR" "$CLAUDE_CONFIG_DIR"

# A host bind mount may have a different owner, especially on Docker Desktop.
# Trust only this intentionally mounted checkout, never all repositories.
workspace="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd -P)"
if ! git config --global --fixed-value --get-all safe.directory "$workspace" >/dev/null; then
    git config --global --add safe.directory "$workspace"
fi
