#!/usr/bin/env bash
# Toolchain check shared by the devcontainer and the Copilot coding agent's runner.
set -euo pipefail
root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
dotnet --list-sdks
for version in 8 10 11; do
    dotnet --list-sdks | grep -q "^$version\."
done
deno --version
node --version
npm --version
# Debian's python3-minimal lacks standard modules that regression harnesses need.
python3 -c 'import multiprocessing, sys; print("Python", sys.version)'
terraform version
gh --version
jq --version
shellcheck --version
bash "$root/wait-for-docker.sh"
docker version
docker compose version
work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT
cd "$work"
dotnet new console --name Smoke --output . --framework net10.0 --no-restore
dotnet run
dotnet publish -c Release --self-contained -p:PublishAot=true -o "$work/publish"
"$work/publish/Smoke"
deno eval 'if (1 + 1 !== 2) throw Error("failed")'
node -e 'if (1 + 1 !== 2) process.exit(1)'
printf 'terraform { required_version = ">= 1.0" }\n' > main.tf
terraform init -backend=false -input=false
terraform validate
docker run --rm hello-world
