#!/usr/bin/env bash
# package.sh VERSION FOLDER [RUNTIME...]: builds everything that a release consists of, with checksums. Publishes nothing.
set -euo pipefail

version=$1 output=$(realpath -m "$2")
shift 2
runtimes=("$@")
[[ ${#runtimes[@]} -gt 0 ]] || runtimes=(linux-x64 linux-arm64)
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

staging=$(mktemp -d)
trap 'rm -rf "$staging"' EXIT
for runtime in "${runtimes[@]}"; do
  dotnet publish src/Notaro.Cli --configuration Release --runtime "$runtime" --self-contained -p:PublishSingleFile=true -p:DebugType=embedded --output "$staging/$runtime"
  install -m 755 "$staging/$runtime/notaro" "$staging/notaro"
  # The same input gives the same archive.
  tar --create --sort=name --owner=0 --group=0 --numeric-owner --mtime=@0 --directory "$staging" notaro --directory "$PWD" LICENSE | gzip --no-name > "$output/notaro-$version-$runtime.tar.gz"
done

cd "$output"
sha256sum -- *.nupkg *.tar.gz > SHA256SUMS
cat SHA256SUMS
