# Notaro

**Validate once. Verify anywhere.**

Notaro avoids repeating successful validations: tests, linting, formatting checks, static analysis, and infrastructure checks. It records which inputs a command succeeded with, and reuses that evidence when the same validation is due again on your machine, a colleague's machine, or in CI.

Notaro is language- and toolchain-independent. Use your existing commands; no application changes or integration packages are needed for generic validation.

```sh
notaro run -- npm run lint       # execute and record success
notaro run -- npm run lint       # matching evidence: skip execution
notaro verify -- npm run lint    # check evidence only; never execute the command
```

## Works with your existing tools

| Ecosystem | Example validation |
| --- | --- |
| JavaScript / TypeScript (Node.js) | `notaro run -- npm run lint` |
| Deno | `notaro run -- deno test` |
| Python | `notaro run -- ruff check .` |
| Go | `notaro run -- go vet ./...` |
| Rust | `notaro run -- cargo clippy --all-targets -- -D warnings` |
| Terraform | `notaro run -- terraform validate` |
| .NET | `notaro run -- dotnet test` |

These are examples, not required tools or special adapters. Install the necessary tooling and prepare dependencies as you normally would. For example, initialize Terraform before validation.

Run a self-contained validation locally, then share the evidence with `notaro publish`. In CI, `notaro refresh` retrieves it so the same command can reuse matching evidence without repeating the work.

A generic attestation records a successful exit for the configured inputs; it does not prove that every internal check ran or restore files produced by the command. Declare inputs that affect the outcome, and keep artifact-producing steps (when their outputs are needed) and checks against changing external data outside reuse.

## Install

The executable needs no .NET. Each release runs the acceptance tests on the validated versions. The minimum is what the executable and .NET require; the versions in between are expected to work, but are not tested.

| Platform | Minimum | Validated by the acceptance tests |
| --- | --- | --- |
| Linux x64, arm64 | glibc 2.34 and OpenSSL, such as Ubuntu 22.04, Debian 12 or RHEL 9 | Ubuntu 24.04. Only installation and basic use on Debian 12, and only the start on AlmaLinux 9 |
| Windows x64 | Windows 10 version 1809, Windows Server 2019 | Windows Server 2025 |
| macOS on Apple silicon | macOS 14 | macOS 15 |

| Where | How |
| --- | --- |
| Dev container | `"features": { "ghcr.io/kralizek/notaro/notaro:0.1.0": {} }` |
| GitHub Actions | `uses: Kralizek/notaro/actions/setup@v0.1.0` with `version: 0.1.0` |
| Windows, in PowerShell | `$env:VERSION = "0.1.0"; irm https://raw.githubusercontent.com/Kralizek/notaro/v0.1.0/actions/setup/install.ps1 \| iex` |
| macOS | `curl -fsSL https://raw.githubusercontent.com/Kralizek/notaro/v0.1.0/features/notaro/install.sh \| VERSION=0.1.0 bash` |
| By hand | Archive and `SHA256SUMS` from the [releases](https://github.com/Kralizek/notaro/releases) |

Both scripts check the SHA-256. The one for Windows installs into `%LOCALAPPDATA%\Programs\notaro` and adds that folder to your `PATH`. On macOS it is `~/.local/bin`, and the script tells you if that is not on your `PATH`.

The executables are not signed by a registered developer. Windows and macOS may therefore block an archive that you download with a browser. Compare its SHA-256 with `SHA256SUMS`, then release it before you unpack it: `Unblock-File ARCHIVE` in PowerShell, or `xattr -d com.apple.quarantine ARCHIVE` on macOS.

## Use

- **No configuration needed.** In a Git repository, every tracked file counts, and every other file that is not ignored, together with the operating system and architecture. Any change means a fresh run. Commits, branches and timestamps do not matter.
- **`dotnet test` per project.** Add `Notaro.VSTest` or `Notaro.MTP` to test projects and `Notaro.Build` to the solution. A plain `dotnet test` then skips projects with evidence and says so. See [.NET tests](skills/notaro/references/dotnet.md).
- **Share evidence.** `notaro publish` pushes it to the branch `notaro/store` of your remote, and `notaro refresh` fetches it. Nothing else uses the network.
- **Always run once more.** Use `--force`, or `NOTARO_FORCE=true` for `dotnet test`, for example when you need a new coverage report. Reuse restores no files.

## Limits to know

- Environment variables, services, installed tools and ignored files are not inputs by default. If they can change a result, [configure them](skills/notaro/references/configuration.md).
- Evidence is trusted and not signed. Whoever can write to the store can claim a success. Give that right to people and trusted jobs only. See [CI and sharing](skills/notaro/references/ci.md).

## More

- [Configuration](skills/notaro/references/configuration.md), [CI and sharing](skills/notaro/references/ci.md), [own inputs and stores](skills/notaro/references/providers.md), [measuring the impact](skills/notaro/references/measuring.md), [troubleshooting](skills/notaro/references/troubleshooting.md)
- [Agent skill](skills/notaro/SKILL.md) for coding agents that use Notaro
- [Design](docs/design.md), [acceptance scenarios](docs/acceptance.md), [contributing](CONTRIBUTING.md), [security](SECURITY.md)
