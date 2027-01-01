#!/usr/bin/env bash
# Downloads one exact Notaro release, checks it and installs the executable. Used by the Dev Container Feature and the
# setup Action, and by hand on macOS. VERSION is required. SHA256, INSTALL_DIRECTORY and DOWNLOAD_URL (the folder with the
# assets) are optional. Must work with the bash 3.2 of macOS, and when it is read from standard input.
set -euo pipefail

fail() {
  echo "Notaro was not installed: $*" >&2
  exit 1
}

version=${VERSION:-} expected=${SHA256:-} directory=${INSTALL_DIRECTORY:-}
[[ $version =~ ^[0-9]+\.[0-9]+\.[0-9]+(-[0-9A-Za-z.-]+)?$ ]] || fail "'$version' is not an exact version such as 0.1.0."
url=${DOWNLOAD_URL:-https://github.com/Kralizek/notaro/releases/download/v$version}

system=$(uname -s) architecture=$(uname -m)
# A terminal under Rosetta claims to be an Intel Mac.
if [[ $system == Darwin && $(sysctl -n hw.optional.arm64 2> /dev/null) == 1 && $architecture == x86_64 ]]; then architecture=arm64; fi
case "$system $architecture" in
  "Linux x86_64") runtime=linux-x64 ;;
  "Linux aarch64" | "Linux arm64") runtime=linux-arm64 ;;
  "Darwin arm64") runtime=osx-arm64 ;;
  "Linux "* | "Darwin "*) fail "the architecture $architecture is not supported." ;;
  *) fail "$system is not supported." ;;
esac
needs="glibc 2.34 or later"
if [[ $system == Darwin ]]; then
  needs="macOS 14 or later"
  # Only an administrator can write to /usr/local/bin there.
  directory=${directory:-$HOME/.local/bin}
fi
directory=${directory:-/usr/local/bin}
if compgen -G '/lib/ld-musl-*' > /dev/null && ! compgen -G '/lib*/ld-linux-*' > /dev/null; then
  fail "distributions with musl, such as Alpine, are not supported."
fi

# .NET uses the OpenSSL of the system. curl and Git usually bring it, but not in every image.
has_openssl() { [[ $system != Linux ]] || compgen -G '/lib/*/libssl.so*' || compgen -G '/usr/lib*/libssl.so*' || compgen -G '/usr/lib/*/libssl.so*'; } > /dev/null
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
  # The published feature brings the checksums of its own version. Read from standard input, the script has no folder.
  sums=$(dirname "${BASH_SOURCE[0]:-/nonexistent/install.sh}")/SHA256SUMS
  if ! grep -qsF "  $archive" "$sums"; then
    sums=$temporary/SHA256SUMS
    curl --fail --silent --show-error --location --retry 3 --output "$sums" "$url/SHA256SUMS" || fail "$url/SHA256SUMS cannot be downloaded."
  fi
  expected=$(awk -v name="$archive" '$2 == name { print $1 }' "$sums")
  [[ -n $expected ]] || fail "there is no checksum for $archive."
fi
if command -v sha256sum > /dev/null; then hash=(sha256sum); else hash=(shasum -a 256); fi
actual=$("${hash[@]}" "$temporary/$archive" | cut -d ' ' -f 1)
[[ $actual == "$(tr '[:upper:]' '[:lower:]' <<< "$expected")" ]] || fail "the SHA-256 of $archive is $actual instead of $expected."

tar --extract --gzip --file "$temporary/$archive" --directory "$temporary" notaro
mkdir -p "$directory"
install -m 755 "$temporary/notaro" "$directory/notaro"
"$directory/notaro" --version > /dev/null || fail "the installed executable does not start. It needs $needs."
echo "Installed Notaro $version in $directory."
if [[ $system == Darwin && -z ${INSTALL_DIRECTORY:-} && :$PATH: != *":$directory:"* ]]; then
  echo "Add that folder to your PATH, for example in ~/.zprofile: export PATH=\"$directory:\$PATH\""
fi
