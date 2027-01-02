#!/usr/bin/env bash
# package.sh VERSION FOLDER: builds the packages and the executable for this machine, like the workflow 'artifacts.yml' does on
# one machine for each platform, and seals them with their checksums and provenance. Publishes nothing.
set -euo pipefail

version=$1
mkdir -p "$2"
output=$(cd "$2" && pwd)
cd "$(dirname "${BASH_SOURCE[0]}")/../../.."
if [[ -n $(ls -A "$output" 2>/dev/null) ]]; then
  echo "The folder '$output' is not empty." >&2
  exit 1
fi
python=$(command -v python3 || command -v python)
bash .github/workflows/scripts/packages.sh "$version" "$output"
bash .github/workflows/scripts/executable.sh "$version" "$output"
"$python" regression/artifacts.py record "$output" local "$version"
"$python" regression/artifacts.py seal "$output" "$version" --local
