#!/usr/bin/env bash
# publish-executable.sh VERSION RUNTIME FILE: compiles the executable ahead of time, for linux-x64 or linux-arm64.
# Needs Docker on x64. A native executable requires at least the glibc it was linked with, so it is linked with the
# glibc 2.27 of the images that build .NET itself, whatever this machine has. They also link for arm64.
set -euo pipefail

version=$1 runtime=$2 file=$(realpath -m "$3")
images=mcr.microsoft.com/dotnet-buildtools/prereqs
case $runtime in
  linux-x64) image=$images:azurelinux-3.0-net11.0-cross-amd64@sha256:6a158cded6142791b1b53235dbc278c43803b4d6799ca488eb7bdf364a4dc4da ;;
  linux-arm64) image=$images:azurelinux-3.0-net11.0-cross-arm64@sha256:64aaa8cb987ba68739f561c24daa79efb3ffdf839f7e84a4498510131d3006dc ;;
  *) echo "The runtime '$runtime' is not supported." >&2; exit 1 ;;
esac
cd "$(dirname "${BASH_SOURCE[0]}")/../../.."

dotnet=$(dirname "$(readlink -f "$(command -v dotnet)")")
packages=$(dotnet nuget locals global-packages --list | sed 's/^[^:]*: *//')
staging=$(mktemp -d)
trap 'rm -rf "$staging"' EXIT
mkdir -p "$packages" "$staging/home"

# The same paths inside and outside, and a separate folder for everything that is built, so that nothing leaks between them.
docker run --rm --user "$(id -u):$(id -g)" --workdir "$PWD" \
  --volume "$PWD:$PWD:ro" --volume "$dotnet:$dotnet:ro" --volume "$packages:$packages" --volume "$staging:$staging" \
  --env "HOME=$staging/home" --env "NUGET_PACKAGES=$packages" --env "MinVerVersionOverride=$version" \
  --env DOTNET_CLI_TELEMETRY_OPTOUT=1 --env DOTNET_NOLOGO=1 \
  "$image" "$dotnet/dotnet" publish src/Notaro.Cli --configuration Release --runtime "$runtime" --artifacts-path "$staging/build" \
  -p:SysRoot="/crossrootfs/${runtime#linux-}" -p:LinkerFlavor=lld --output "$staging/output"
install -D -m 755 "$staging/output/notaro" "$file"
