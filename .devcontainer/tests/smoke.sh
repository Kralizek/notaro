#!/usr/bin/env bash
# Full devcontainer check.
set -euo pipefail
root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
bash "$root/tests/auth.sh"
bash "$root/tests/workspace.sh"
git -C "$root/.." rev-parse --show-toplevel
claude --version
bash "$root/tests/toolchain.sh"
