#!/usr/bin/env bash
# Downloads one exact Notaro release, checks it and installs the executable. Used by the Dev Container Feature and the
# setup Action. VERSION is required. SHA256, INSTALL_DIRECTORY and DOWNLOAD_URL (the folder with the assets) are optional.
set -euo pipefail

fail() {
  echo "Notaro was not installed: $*" >&2
  exit 1
}

version=${VERSION:-} expected=${SHA256:-} directory=${INSTALL_DIRECTORY:-/usr/local/bin}
[[ $version =~ ^[0-9]+\.[0-9]+\.[0-9]+(-[0-9A-Za-z.-]+)?$ ]] || fail "'$version' is not an exact version such as 0.1.0."
url=${DOWNLOAD_URL:-https://github.com/Kralizek/notaro/releases/download/v$version}

[[ $(uname -s) == Linux ]] || fail "$(uname -s) is not supported."
case $(uname -m) in
  x86_64) runtime=linux-x64 ;;
  aarch64 | arm64) runtime=linux-arm64 ;;
  *) fail "the architecture $(uname -m) is not supported." ;;
esac
if compgen -G '/lib/ld-musl-*' > /dev/null && ! compgen -G '/lib*/ld-linux-*' > /dev/null; then
  fail "distributions with musl, such as Alpine, are not supported."
fi

# .NET uses the OpenSSL of the system. curl and Git usually bring it, but not in every image.
has_openssl() { compgen -G '/lib/*/libssl.so*' || compgen -G '/usr/lib*/libssl.so*' || compgen -G '/usr/lib/*/libssl.so*'; } > /dev/null
if ! command -v curl > /dev/null || ! has_openssl; then
  if [[ $(id -u) != 0 ]] || ! command -v apt-get > /dev/null; then
    fail "curl and the OpenSSL library libssl are required."
  fi
  apt-get update -qq
  DEBIAN_FRONTEND=noninteractive apt-get install -qq -y --no-install-recommends curl ca-certificates openssl > /dev/null
fi

temporary=$(mktemp -d)
trap 'rm -rf "$temporary"' EXIT
archive=notaro-$version-$runtime.tar.gz
curl --fail --silent --show-error --location --retry 3 --output "$temporary/$archive" "$url/$archive" || fail "$url/$archive cannot be downloaded."

if [[ -z $expected ]]; then
  # The published feature brings the checksums of its own version.
  sums=$(dirname "${BASH_SOURCE[0]}")/SHA256SUMS
  if ! grep -qsF "  $archive" "$sums"; then
    sums=$temporary/SHA256SUMS
    curl --fail --silent --show-error --location --retry 3 --output "$sums" "$url/SHA256SUMS" || fail "$url/SHA256SUMS cannot be downloaded."
  fi
  expected=$(awk -v name="$archive" '$2 == name { print $1 }' "$sums")
  [[ -n $expected ]] || fail "there is no checksum for $archive."
fi
actual=$(sha256sum "$temporary/$archive" | cut -d ' ' -f 1)
[[ $actual == "${expected,,}" ]] || fail "the SHA-256 of $archive is $actual instead of $expected."

tar --extract --gzip --file "$temporary/$archive" --directory "$temporary" notaro
mkdir -p "$directory"
install -m 755 "$temporary/notaro" "$directory/notaro"
"$directory/notaro" --version > /dev/null || fail "the installed executable does not start. It needs glibc 2.34 or later."
echo "Installed Notaro $version in $directory."
