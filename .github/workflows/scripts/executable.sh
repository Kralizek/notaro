#!/usr/bin/env bash
# executable.sh VERSION FOLDER: builds the archive with the executable for the architecture of this machine. Needs clang.
# The executable is linked with the glibc of this machine, which decides the oldest distributions that it supports. That
# requirement is documented, see docs/executable-size.md before building on another image.
set -euo pipefail

version=$1 output=$(realpath -m "$2")
case $(uname -sm) in
  "Linux x86_64") runtime=linux-x64 ;;
  "Linux aarch64") runtime=linux-arm64 ;;
  MINGW64*x86_64 | MSYS*x86_64) runtime=win-x64 ;;
  *) echo "There is no executable for $(uname -sm)." >&2; exit 1 ;;
esac
cd "$(dirname "${BASH_SOURCE[0]}")/../../.."
mkdir -p "$output"

staging=$(mktemp -d)
trap 'rm -rf "$staging"' EXIT
MinVerVersionOverride=$version dotnet publish src/Notaro.Cli --configuration Release --runtime "$runtime" --output "$staging/publish"
executable=notaro
if [[ $runtime == win-* ]]; then executable=notaro.exe; fi
install -m 755 "$staging/publish/$executable" "$staging/$executable"
# The same input gives the same archive.
tar --create --sort=name --owner=0 --group=0 --numeric-owner --mtime=@0 --directory "$staging" "$executable" --directory "$PWD" LICENSE | gzip --no-name > "$output/notaro-$version-$runtime.tar.gz"
