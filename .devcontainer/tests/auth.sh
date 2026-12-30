#!/usr/bin/env bash
# Hermetic tests: no network or real credentials.
set -euo pipefail
root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
tmp="$(mktemp -d)"
trap 'rm -rf "$tmp"' EXIT
export HOME="$tmp/home" XDG_CONFIG_HOME="$tmp/config" GIT_CONFIG_NOSYSTEM=1
export GIT_CONFIG_GLOBAL="$tmp/gitconfig" GIT_TERMINAL_PROMPT=0
unset GH_TOKEN GITHUB_TOKEN GIT_ASKPASS SSH_ASKPASS GIT_CONFIG_COUNT GIT_CONFIG_PARAMETERS
mkdir -p "$HOME" "$tmp/bin"
cd "$tmp"
cat > "$tmp/bin/gh" <<'MOCK'
#!/usr/bin/env bash
if [[ "$*" == "auth token --hostname github.com" ]]; then
    [[ -n "${MOCK_LOCAL:-}" ]] && printf '%s\n' "$MOCK_LOCAL"
    exit
fi
printf '%s\n' "${GH_TOKEN:-${GITHUB_TOKEN:-${MOCK_LOCAL:-none}}}"
MOCK
cat > "$tmp/bin/host-helper" <<'MOCK'
#!/usr/bin/env bash
cat >/dev/null
if [[ "$1" == get ]]; then
    printf 'username=host\npassword=fake-host\n'
else
    touch "$HOME/host-mutated"
fi
MOCK
chmod +x "$tmp/bin/"*
export PATH="$root/bin:$tmp/bin:$PATH"
git config --global credential.helper "$tmp/bin/host-helper"
# Simulate a conflicting helper copied from a Windows host:
git config --global credential.https://github.com.helper ''
git config --global --add credential.https://github.com.helper '!exit 42'
export GIT_CONFIG_COUNT=2 GIT_CONFIG_KEY_0=credential.https://github.com.helper GIT_CONFIG_VALUE_0=''
export GIT_CONFIG_KEY_1=credential.https://github.com.helper GIT_CONFIG_VALUE_1="!$root/bin/git-credential-github"

git_token() {
    printf 'protocol=https\nhost=github.com\n\n' | git credential fill 2>/dev/null | sed -n 's/^password=//p'
}
assert_equal() {
    [[ "$1" == "$2" ]] || { echo "FAIL: $3" >&2; exit 1; }
    echo "PASS: $3"
}
assert_equal "$(gh api user)" fake-host "gh uses forwarded host"
assert_equal "$(git_token)" fake-host "Git uses forwarded host despite copied config"
export MOCK_LOCAL=fake-local
assert_equal "$(gh api user)" fake-local "gh prefers local login"
assert_equal "$(git_token)" fake-local "Git prefers local login"
export GH_TOKEN=fake-explicit
assert_equal "$(gh api user)" fake-explicit "gh explicit token overrides local"
assert_equal "$(git_token)" fake-explicit "Git explicit token overrides local"
assert_equal "$(gh auth logout)" fake-local "auth management bypasses forwarded/explicit token"
unset GH_TOKEN MOCK_LOCAL
assert_equal "$(gh api user)" fake-host "logout falls back to host"
assert_equal "$(gh auth logout)" none "no local login: logout cannot revoke host token"
printf 'protocol=https\nhost=github.com\nusername=host\npassword=fake-host\n\n' | git credential reject
[[ ! -e "$HOME/host-mutated" ]] || { echo "FAIL: host credential was mutated"; exit 1; }
git config --global --unset-all credential.helper
assert_equal "$(gh api user)" none "no host login: normal unauthenticated gh"
if git_token >/dev/null; then echo "FAIL: unexpected credentials"; exit 1; fi
echo "PASS: Git is unauthenticated without either login"
