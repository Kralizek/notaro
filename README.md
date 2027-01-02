# Notaro

**Validate once. Verify anywhere.**

Stop repeating validations that have already passed.

You run your tests and linters before pushing a change. Then CI runs them all again — often against exactly the same files. Notaro lets you reuse the evidence of a successful validation instead of paying to execute it twice.

Notaro works with your existing commands, regardless of language or toolchain. Unlike an artifact cache, it records a successful validation against its configured inputs, not the files the command produced.

## How it works

```mermaid
flowchart LR
    A["Developer or coding agent<br/>Run validation locally"] -->|"notaro publish"| B["Shared Git evidence store"]
    B -->|"notaro refresh"| C["CI<br/>Check validation inputs"]
    C --> D{"Matching evidence?"}
    D -->|Yes| E["Reuse success"]
    D -->|No| F["Run validation"]
```

A successful run records an **attestation** against a fingerprint of the validation identity and configured inputs. If the evidence matches, Notaro can reuse it. If it does not, Notaro runs the validation again.

## Quick start

[Install Notaro](#install), then try it in your repository:

```sh
notaro run -- npm run lint       # execute and record success
notaro run -- npm run lint       # matching evidence: skip execution
notaro verify -- npm run lint    # check evidence only; never execute the command
```

To share evidence, push the tested source to your remote and run `notaro publish`. In CI, check out the source, run `notaro refresh` and use the same validation command.

By default, the evidence is stored locally and shared explicitly through your repository's `notaro/store` branch. No separate cache server is required. See [CI and sharing](docs/guide/ci.md) for a complete workflow and trust guidance.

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

No application changes or integration packages are needed for generic validation. These are illustrative commands, not a list of independently acceptance-tested toolchains. Install their tooling and prepare dependencies as you normally would (for example, initialize Terraform before validation).

## Native .NET integration

Notaro also integrates directly with VSTest and Microsoft.Testing.Platform. Add `Notaro.VSTest` or `Notaro.MTP` to test projects and `Notaro.Build` to the solution. A plain `dotnet test` can then reuse results per test project and target framework, running projects without reusable evidence. `notaro run -- dotnet test` skips the whole command, including the build, when every project has evidence.

See the [.NET integration guide](docs/guide/dotnet.md) for setup, supported SDKs and eligibility.

## Real-world results

In a controlled local-to-CI rehearsal using a real .NET solution with 11 test projects, the native integrations reused all 11 projects on a merge with matching inputs.

| CI workload | Median |
| --- | ---: |
| Existing CI commands | 236 s (230–253 s) |
| With Notaro, strict build retained | 75 s (64–96 s) |

**68% less execution time** (161 seconds saved on a full hit).

The median of three rounds includes restore, whitespace checks, script tests and strict build, but excludes checkout and tool setup. This was a rehearsal with disposable clones and a local Git remote, on one Linux x64 machine with .NET SDK 10 and VSTest. It was not a production CI run, a cross-platform measurement or a forecast of savings. A fresh run is necessary when evidence does not match; the actual benefit depends on your workload and hit rate.

[Read the experiment and limitations](https://github.com/Kralizek/notaro/issues/34#issuecomment-8274145470) or [measure the impact on your own repository](docs/guide/measuring.md).

## Install

Notaro is distributed as a standalone executable; no .NET installation is needed for the CLI.

- .NET repositories: `dotnet tool install Notaro.Cli --version VERSION` with a tool manifest, then `dotnet notaro`. It needs the .NET SDK 10 or later, and a version after `1.0.0-alpha.1`.
- Linux (x64 and arm64), Windows (x64) and macOS (Apple silicon): download an archive from [GitHub releases](https://github.com/Kralizek/notaro/releases).
- Dev containers: install with the Notaro Feature.
- GitHub Actions: install with the Notaro setup action.

See the [installation guide](docs/installation.md) for exact-version examples, supported OS versions, checksums and installer instructions.

## Trust and limitations

- **Inputs define equivalence.** By default, in a Git repository, tracked and non-ignored files count, and nothing else. A change to those files triggers a fresh run. Commit IDs and timestamps themselves do not matter.
- **You own validation equivalence.** Declare every input and parameter that can affect the result. The operating system and architecture, environment variables, installed tools, external services and ignored files are not included by default: a success on Linux also counts on Windows, and one in Debug for `Configuration=Release notaro run -- dotnet test`. [Configure](docs/guide/configuration.md) what affects your validation, or run it without reuse if you cannot describe its dependencies reliably.
- **Evidence is not an artifact cache.** A generic attestation records a successful exit, not that every internal check ran. Reuse restores no outputs. You are responsible for producing prerequisites and required artifacts normally, and keeping checks against changing external data outside reuse.
- **Evidence is trusted, not signed.** Anyone who can write to the store can claim a success. Restrict publishing rights to trusted people and jobs.
- **Leave the workspace alone during a validation.** Notaro reads it file by file, not as an atomic snapshot, so concurrent changes, including deliberate ones, [can mislead it](docs/guide/ci.md#trust). Validate in a trusted, suitably isolated environment. This is not a defense against a malicious local user or process.
- **Always run when you need fresh results.** Use `notaro run --force -- COMMAND` or `NOTARO_FORCE=true` for native `dotnet test`, for example when producing coverage reports.

Choose how much reuse is appropriate for your project: [Adopting Notaro](docs/guide/adoption.md) describes how to keep CI executions fresh, reuse evidence on pull requests, or require fresh validation before release.

## Documentation

- [Guide](docs/guide/README.md)
- [Installation](docs/installation.md)
- [Commands and results](docs/guide/commands.md)
- [Configuration](docs/guide/configuration.md)
- [CI and sharing](docs/guide/ci.md)
- [.NET tests](docs/guide/dotnet.md)
- [Custom inputs and stores](docs/guide/providers.md)
- [Measuring the impact](docs/guide/measuring.md)
- [Troubleshooting](docs/guide/troubleshooting.md)
- [Agent skill](skills/notaro/SKILL.md) for coding agents that use Notaro

For contributors: [design](docs/design.md), [acceptance scenarios](docs/acceptance.md), [contributing](CONTRIBUTING.md) and [security](SECURITY.md).
