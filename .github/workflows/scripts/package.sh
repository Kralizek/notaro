#!/usr/bin/env bash
# package.sh VERSION FOLDER [FILE...]: builds the packages and the executable for the architecture of this machine, adds the
# files that executable.sh built on other machines, and writes the checksums of everything. Publishes nothing.
set -euo pipefail

version=$1
mkdir -p "$2"
output=$(cd "$2" && pwd)
shift 2
others=()
for file in "$@"; do others+=("$(realpath "$file")"); done
cd "$(dirname "${BASH_SOURCE[0]}")/../../.."

if [[ -n $(ls -A "$output" 2>/dev/null) ]]; then
  echo "The folder '$output' is not empty." >&2
  exit 1
fi
export MinVerVersionOverride=$version

dotnet build Notaro.slnx --configuration Release --warnaserror
for package in Build VSTest MTP; do
  dotnet pack "src/Notaro.$package" --configuration Release --no-build --output "$output"
done
# Only names the packages of the .NET tool that executable.sh builds.
dotnet pack src/Notaro.Cli --configuration Release --no-build -p:CreateRidSpecificToolPackages=false --output "$output"

bash .github/workflows/scripts/executable.sh "$version" "$output"
if [[ ${#others[@]} -gt 0 ]]; then cp --no-clobber "${others[@]}" "$output"; fi

cd "$output"
sha256sum -- *.nupkg *.tar.gz > SHA256SUMS
cat SHA256SUMS
