#!/usr/bin/env bash
# Builds the stub tools and packs them into a local folder feed. Nothing is published.
set -euo pipefail
cd "$(dirname "${BASH_SOURCE[0]}")"
feed=../.work/feed
rm -rf "$feed" && mkdir -p "$feed"
for p in Tasks TestLogger Launcher MtpExtension Coordinator Probes/ConsoleStub Probes/TaskStub Probes/BuildLogger; do dotnet build "$p" -c Release -v quiet -nologo; done
for k in VSTest Mtp Root; do dotnet pack Packages/Pack.csproj -c Release -p:Kind=$k -o "$feed" -v quiet -nologo; done
# Same version on every pack: drop stale extractions of these throwaway ids only.
packages="${NUGET_PACKAGES:-$HOME/.nuget/packages}"
rm -rf "$packages"/notaro.spike.{vstest,mtp,root}
ls "$feed"
