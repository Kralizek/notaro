# Installing Notaro

Notaro is a standalone executable; you do not need to install .NET to use it. In a repository that uses .NET anyway, the [.NET tool](#net-tool) is the simplest way: the repository then decides the version for everybody.

Choose an exact published version from the [GitHub releases](https://github.com/Kralizek/notaro/releases). In the examples below, replace `X.Y.Z` with that version (including any prerelease suffix); Git tags have a leading `v`, but installer version inputs do not.

## Supported platforms

Each release runs the acceptance tests on the validated versions. The minimum is what the executable and .NET require; the versions in between are expected to work, but are not tested.

| Platform | Minimum | Validated by the acceptance tests |
| --- | --- | --- |
| Linux x64, arm64 | glibc 2.34 and OpenSSL, such as Ubuntu 22.04, Debian 12 or RHEL 9 | Ubuntu 24.04. Only installation and basic use on Debian 12, and only the start on AlmaLinux 9 |
| Windows x64 | Windows 10 version 1809, Windows Server 2019 | Windows Server 2025 |
| macOS on Apple silicon | macOS 14 | macOS 15 |

## .NET tool

Needs the .NET SDK 10 or later, and a version of Notaro after `1.0.0-alpha.1`, which was published without it. In the repository:

```sh
dotnet new tool-manifest     # Only if the repository has none
dotnet tool install Notaro.Cli --version X.Y.Z
dotnet notaro --version
```

Commit the tool manifest, `dotnet-tools.json` or `.config/dotnet-tools.json`. After a checkout, everybody else and every CI job runs `dotnet tool restore` once. Write `dotnet notaro` wherever the documentation says `notaro`. Evidence is the same in both cases.

- .NET downloads only the executable for your platform, about 10 MB. `Notaro.Cli` names one package for each of the [supported platforms](#supported-platforms); never install `Notaro.Cli.linux-x64` and the others directly.
- `dotnet notaro` starts the .NET command line first, which takes up to about 0.2 seconds each time.
- The manifest is a file of the repository. A new version of any tool in it is a changed input, so every validation runs once more.
- **Windows, outside a repository:** `dotnet tool install --global Notaro.Cli` creates a batch file, `notaro.cmd`, because that is how .NET starts native tools. Arguments with `%NAME%`, `^`, `&` or `|` reach your command changed, and Git Bash, Git hooks and programs that start `notaro` without a shell do not find it. Use `dotnet notaro` with a manifest or the [installer](#windows-powershell). Linux and macOS are not affected.
- **Alpine Linux** is not supported. .NET installs the tool there without an error, but it does not start (`not found`).

## Dev containers

Add the following to your `devcontainer.json`:

```json
{
  "features": {
    "ghcr.io/kralizek/notaro/notaro:1": { "version": "X.Y.Z" }
  }
}
```

Rebuild the container. `:1` is the version of the feature, which only installs, and `version` is the version of Notaro. By default, the feature downloads the checksum from the same release as the executable. To pin the content as well, set the option `sha256`.

## GitHub Actions

```yaml
- uses: Kralizek/notaro/actions/setup@vX.Y.Z
  with:
    version: X.Y.Z
```

See [CI and sharing](guide/ci.md) for a complete workflow and evidence-store permissions. Keep checks against changing data, such as the NuGet audit, [in a step without Notaro](guide/ci.md#checks-that-must-run-every-time).

## Windows (PowerShell)

```powershell
$env:VERSION = "X.Y.Z"
irm "https://raw.githubusercontent.com/Kralizek/notaro/v$env:VERSION/actions/setup/install.ps1" | iex
```

The installer verifies the archive's SHA-256, installs into `%LOCALAPPDATA%\Programs\notaro` and adds that folder to your user PATH.

## macOS (Apple silicon)

```sh
VERSION=X.Y.Z
curl -fsSL "https://raw.githubusercontent.com/Kralizek/notaro/v$VERSION/features/notaro/install.sh" | VERSION="$VERSION" bash
```

The installer verifies the archive's SHA-256 and installs into `~/.local/bin`. It tells you if that directory is not on your PATH.

## Manual installation

Download the archive for your platform and `SHA256SUMS` from the same release. Compare the archive's SHA-256 with the corresponding entry before extracting it. Put the executable in a directory on your PATH.

The executables are not signed by a registered developer. Windows and macOS may therefore block an archive downloaded through a browser. After verifying its origin and checksum, you can unblock the archive before unpacking it: `Unblock-File ARCHIVE` in PowerShell, or `xattr -d com.apple.quarantine ARCHIVE` on macOS.

## Verify the installation

```sh
notaro --version
```
