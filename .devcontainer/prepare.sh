#!/usr/bin/env bash
set -euo pipefail

# The named volumes can predate an automatic UID change on a Linux host.
for dir in "$HOME/.local/share/notaro" "$HOME/.cache/notaro"; do
    if [[ ! -O "$dir" ]]; then
        sudo chown -R "$(id -u):$(id -g)" "$dir"
    fi
done
mkdir -p "$GH_CONFIG_DIR" "$CLAUDE_CONFIG_DIR" "$NUGET_PACKAGES" "$DENO_DIR" "$npm_config_cache" "$TF_PLUGIN_CACHE_DIR"
chmod 700 "$HOME/.local/share/notaro" "$GH_CONFIG_DIR" "$CLAUDE_CONFIG_DIR"
