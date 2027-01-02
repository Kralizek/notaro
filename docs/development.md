# Local development

Open the Notaro checkout in VS Code with the Dev Containers extension and Docker installed,
then select **Dev Containers: Reopen in Container**. The checkout remains a normal writable
host bind mount: files, commits and worktrees are accessible from the laptop. No product
build or restore is required to start the container. Startup registers this specific mounted
checkout in the container user's Git `safe.directory` configuration, avoiding ownership errors
on host bind mounts without disabling Git's protection for other repositories.

## Toolchain

| Tool | Purpose |
| --- | --- |
| .NET SDK 11, 10 and 8 | CLI development, VSTest and Microsoft.Testing.Platform compatibility fixtures |
| Clang, zlib development headers | Native AOT publishing of the executable |
| Deno 2.9.10 | TypeScript external providers and test fixtures |
| Node.js 24 and npm | JavaScript validators and npm test fixtures |
| Python 3 | Regression and acceptance harnesses |
| Terraform 1.17.3 | Terraform validation fixtures |
| Docker Engine and Compose | Isolated integration dependencies, e.g. S3-compatible emulators |
| Git, GitHub CLI, jq, ShellCheck | Development and validation |
| Claude Code CLI and VS Code extension | Optional personal AI assistant |

Versions specify development toolchains, not Notaro's eventual supported framework matrix.
Feature references track their major version, and SDK/runtime versions track their selected
release lines. Rebuild to refresh tools. A future implementation's SDK pin should be aligned
with the image configuration.

Docker-in-Docker uses its own daemon and storage, not the laptop's Docker socket. It requires
a privileged container; this is a trusted development environment, not a sandbox for
untrusted PR code. Docker image pulls are needed for integration tests. Startup waits up to
90 seconds for the nested daemon to respond; if it fails, the readiness script reports the
Docker startup log instead of silently skipping Docker tests. The Docker feature uses the
nft-backed iptables compatibility frontend, with automatic legacy switching disabled;
this avoids missing legacy NAT tables on modern Linux kernels.

## Authentication

On the host, run the following once if not already configured:

```sh
gh auth login
gh auth setup-git
```

VS Code forwards host Git credentials into the attached container on demand. The `gh`
wrapper and HTTPS Git credential helper resolve github.com credentials in this order:

1. Explicit `GH_TOKEN` or `GITHUB_TOKEN` for the process.
2. A separate, persisted container-local GitHub CLI login.
3. The host's Git credentials via VS Code.

No host token handoff file, home-directory mount or exported shell-wide token is needed.
The helper never stores or erases credentials on the host. A host-specific helper such as
Windows' `gh.exe` copied into Git configuration is bypassed for github.com. This applies to
HTTPS remotes, not SSH remotes. Use `gh api user --jq .login` to check the selected identity
without printing a token.

To override the host identity, run `gh auth login` **inside** the container. Account
management commands always target the container's own login. `gh auth logout` removes the
local login and falls back to VS Code forwarding; it may revoke the local token. Headless
devcontainer CLI sessions without VS Code forwarding must use a separate login or an
explicit environment token. The forwarding is not available until VS Code attaches.

For another tool needing a GitHub token, pass it only for that invocation, for example:

```sh
GITHUB_TOKEN="$(gh auth token --hostname github.com)" terraform plan
```

Claude Code uses a separate configuration directory in the persistent state volume.
Run `claude` and sign in to your own account (or use `claude auth login`).
No Anthropic API key or shared host Claude configuration is required. Set
`DEVCONTAINER_CLAUDE_PROFILE` on the host before launching VS Code to select an alternate
state volume (GitHub and Claude login), e.g. `personal` or `work`.

The state volume contains credentials and is private; don't share or archive it with
source code. Anyone with access to this privileged container can use its active credentials,
including forwarded host credentials while VS Code is attached. The separate cache volume
holds NuGet, Deno, npm and Terraform downloads and can be removed safely.

## Validation

```sh
bash .devcontainer/tests/auth.sh
bash .devcontainer/tests/toolchain.sh
bash .devcontainer/tests/smoke.sh
```

The first test uses fake credentials only. The second checks installed tools, a .NET
console build and Native AOT publish, Deno, Node and Python execution, Terraform validation
and a real Docker container. The third is the full devcontainer check: it runs the first two,
the workspace trust test and the Claude Code CLI check. The GitHub Actions Devcontainer
workflow runs the smoke test without personal credentials. The host-forwarding bridge and
Claude OAuth login still need an interactive laptop check.

## What CI runs

The workflow CI always starts. `.github/workflows/scripts/plan.py` decides from the changed paths what a change needs, and combines the needs of all its areas:

| Area | Source checks | Repository tests | Acceptance |
| --- | --- | --- | --- |
| Documents, skill, devcontainer, the workflows Performance, Devcontainer, Copilot setup and Feature | | | |
| `features/`, `actions/`, and the documents in packages and archives: `LICENSE`, `src/*/README.md` | | | `installation` |
| `tests/` | yes | yes | |
| `src/`, `protocols/` | yes | yes | `pull-request` |
| `regression/`, all other workflows and their scripts, shared configuration, **everything unknown or uncertain** | yes | yes | `comprehensive` |

Checks that take seconds, such as the links in documents and the tests of the scripts, run for every change. The plan of the base branch decides, so a change of the plan cannot exempt itself. Changing the base of a pull request starts no run, and its checks still are about the former base: push or start CI again. After the merge, `master` is validated by what really changed.

CI builds and tests the configuration `Release`, which is what users get. Before January 2027 it ran the suites in `Debug` as well. That was given up on purpose: no source or test depends on the configuration, and developers use `Debug` all the time.

The acceptance profiles are in [`regression/profiles.json`](../regression/profiles.json):

| `pull-request` | Repository tests, engine | SDK 10 | SDK 11 | Evidence handoff |
| --- | --- | --- | --- | --- |
| Linux x64 | full | full | full | yes |
| Linux arm64 | full | smoke | smoke | yes |
| Windows x64 | full | smoke | full | yes |
| macOS arm64 | full | smoke | smoke | yes |

- `comprehensive` is every functional case on every system that it applies to. Every release needs it, also a prerelease. For a pull request, add the label `comprehensive-acceptance` before a push, or start CI on its branch by hand, which uses this profile by default. Do that if a change could behave differently between systems. The label is read when a run starts; adding it alone starts nothing.
- `profiles.json` lists the smoke cases with the reason for each.
- `installation` is the released files and their installers.
- A report of a reduced profile says so, and the release refuses it.

After a merge, CI looks for a validation of the same source tree. Every successful run for a pull request records the tree that it tested, which is the merge with its base at that time. If the pushed commit has exactly this tree, then all sources, workflows, scripts and versions are the same, and CI runs only the source checks and the repository tests on Linux x64. Otherwise, for example because `master` moved on before the merge, it validates the commit like a pull request. A change of `.github/` or `regression/` is always validated again, because a pull request runs its own version of them and could otherwise vouch for itself. A record older than seven days does not count, because runner images change. A release never relies on this: it validates its own commit comprehensively.

The job `Validation result` always runs. It fails if a planned job did not succeed, if a job was skipped without a plan, or if a case that the profile requires has no passing result. It is the only check that a branch protection needs to require.

### Timings

Each run of CI and Release keeps an artifact `timings` for 90 days. `timings.json` has the jobs with their steps and the time that each waited for a runner, the repository test suites by framework, and every acceptance case with its start and duration. It also says what was planned, which commit was tested and on which system. So two states of the pipeline can be compared by the same jobs, suites and cases, instead of by the duration of whole runs, which depends on the runners that are free. The [baseline of January 2027](measurements/ci-2027-01/README.md) is kept in the repository.

It records for every case whether the harness executed it or read it from a report of a suite that the same workflow run executed (`observed`). Evidence of an earlier validation is neither. A test project that is skipped because of such evidence writes no report, and then the reports are incomplete and refused. This must stay distinguishable when Notaro validates its own changes one day, which it does not do yet.

## Coding agents

[AGENTS.md](../AGENTS.md) is the canonical guidance for agents that develop Notaro.
`CLAUDE.md` imports it and `.github/copilot-instructions.md` points to it.

GitHub's Copilot coding agent does not use the devcontainer. The
[Copilot setup workflow](../.github/workflows/copilot-setup-steps.yml) prepares its Ubuntu
runner instead, without secrets. It reads the .NET, Deno, Node.js and Terraform versions from
`devcontainer.json` and the system packages from `.devcontainer/apt-packages.txt`, then runs
the same `toolchain.sh` check. Change versions and packages in those files only. Copilot uses
the workflow only once it is on the default branch, and starts work even if a setup step
failed, so agents should run `toolchain.sh` when a tool seems to be missing.
