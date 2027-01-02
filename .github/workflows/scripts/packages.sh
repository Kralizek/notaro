#!/usr/bin/env bash
# packages.sh VERSION FOLDER: builds the packages that are the same on every platform. executable.sh builds the others.
set -euo pipefail

version=$1
mkdir -p "$2"
output=$(cd "$2" && pwd)
cd "$(dirname "${BASH_SOURCE[0]}")/../../.."
export MinVerVersionOverride=$version

for package in Build VSTest MTP; do
  dotnet pack "src/Notaro.$package" --configuration Release -warnaserror --output "$output"
done
# Only names the packages of the .NET tool that executable.sh builds.
dotnet pack src/Notaro.Cli --configuration Release -p:CreateRidSpecificToolPackages=false -warnaserror --output "$output"
