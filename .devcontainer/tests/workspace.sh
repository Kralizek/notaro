#!/usr/bin/env bash
# Test the actual lifecycle script against a simulated foreign-owned checkout.
set -euo pipefail
root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
tmp="$(mktemp -d)"
trap 'rm -rf "$tmp"' EXIT
export HOME="$tmp/home" XDG_CONFIG_HOME="$tmp/config"
export GIT_CONFIG_GLOBAL="$tmp/gitconfig" GIT_CONFIG_NOSYSTEM=1
unset GIT_CONFIG_COUNT GIT_CONFIG_PARAMETERS
mkdir -p "$HOME/.local/share/notaro" "$HOME/.cache/notaro" "$tmp/checkout with spaces/.devcontainer" "$tmp/other"
export GH_CONFIG_DIR="$HOME/.local/share/notaro/gh" CLAUDE_CONFIG_DIR="$HOME/.local/share/notaro/claude"
export NUGET_PACKAGES="$HOME/.cache/notaro/nuget" DENO_DIR="$HOME/.cache/notaro/deno"
export npm_config_cache="$HOME/.cache/notaro/npm" TF_PLUGIN_CACHE_DIR="$HOME/.cache/notaro/terraform"
checkout="$(cd "$tmp/checkout with spaces" && pwd -P)"
git init -q "$checkout"
git init -q "$tmp/other"
cp "$root/prepare.sh" "$checkout/.devcontainer/prepare.sh"
export GIT_TEST_ASSUME_DIFFERENT_OWNER=1
if git -C "$checkout" rev-parse --show-toplevel >/dev/null 2>&1; then
    echo "FAIL: expected Git ownership protection before preparation" >&2
    exit 1
fi
# Invoke outside the checkout to check that the path is derived from the script.
cd "$tmp"
bash "$checkout/.devcontainer/prepare.sh"
bash "$checkout/.devcontainer/prepare.sh"
[[ "$(git -C "$checkout" rev-parse --show-toplevel)" == "$checkout" ]]
[[ "$(git config --global --get-all safe.directory)" == "$checkout" ]]
if git -C "$tmp/other" rev-parse --show-toplevel >/dev/null 2>&1; then
    echo "FAIL: unrelated foreign-owned repository became trusted" >&2
    exit 1
fi
echo "PASS: workspace-only Git trust, including idempotence and paths with spaces"
