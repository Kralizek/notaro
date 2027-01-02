#!/usr/bin/env bash
# executable.sh VERSION FOLDER: builds the archive with the executable for the system and architecture of this machine, and the
# package of the .NET tool with the same file. Needs clang.
# The executable is linked with the glibc of this machine, which decides the oldest distributions that it supports. That
# requirement is documented, see docs/executable-size.md before building on another image.
set -euo pipefail

version=$1
mkdir -p "$2"
output=$(cd "$2" && pwd)
case $(uname -sm) in
  "Linux x86_64") runtime=linux-x64 ;;
  "Linux aarch64") runtime=linux-arm64 ;;
  "Darwin arm64") runtime=osx-arm64 ;;
  MINGW64*x86_64 | MSYS*x86_64) runtime=win-x64 ;;
  *) echo "There is no executable for $(uname -sm)." >&2; exit 1 ;;
esac
cd "$(dirname "${BASH_SOURCE[0]}")/../../.."

staging=$(mktemp -d)
trap 'rm -rf "$staging"' EXIT
published=$staging/publish
if [[ $runtime == win-* ]]; then published=$(cygpath --mixed "$published"); fi
MinVerVersionOverride=$version dotnet pack src/Notaro.Cli --configuration Release --runtime "$runtime" -p:PublishDir="$published/" --output "$output"
executable=notaro
if [[ $runtime == win-* ]]; then executable=notaro.exe; fi
install -m 755 "$staging/publish/$executable" "$staging/$executable"
install -m 644 LICENSE "$staging/LICENSE"
# The same input gives the same archive. The tar of macOS has other names for the same options.
TZ=UTC touch -t 197001010000 "$staging/$executable" "$staging/LICENSE"
owner=(--owner=0 --group=0)
if [[ $runtime == osx-* ]]; then owner=(--uid 0 --gid 0 --no-mac-metadata); fi
tar --create "${owner[@]}" --numeric-owner --directory "$staging" LICENSE "$executable" | gzip --no-name > "$output/notaro-$version-$runtime.tar.gz"
