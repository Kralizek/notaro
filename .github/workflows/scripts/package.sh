#!/usr/bin/env bash
# package.sh VERSION FOLDER [ARCHIVE...]: builds the packages and the executable for the architecture of this machine, adds
# the archives that executable.sh built on other machines, and writes the checksums of everything. Publishes nothing.
set -euo pipefail

version=$1 output=$(realpath -m "$2")
shift 2
archives=()
for archive in "$@"; do archives+=("$(realpath -e "$archive")"); done
cd "$(dirname "${BASH_SOURCE[0]}")/../../.."

if [[ -n $(ls -A "$output" 2>/dev/null) ]]; then
  echo "The folder '$output' is not empty." >&2
  exit 1
fi
mkdir -p "$output"
export MinVerVersionOverride=$version

dotnet build Notaro.slnx --configuration Release --warnaserror
for package in Build VSTest MTP; do
  dotnet pack "src/Notaro.$package" --configuration Release --no-build --output "$output"
done

bash .github/workflows/scripts/executable.sh "$version" "$output"
if [[ ${#archives[@]} -gt 0 ]]; then cp --no-clobber "${archives[@]}" "$output"; fi

cd "$output"
sha256sum -- *.nupkg *.tar.gz > SHA256SUMS
cat SHA256SUMS
