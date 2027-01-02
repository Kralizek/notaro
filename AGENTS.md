# Notaro — developer-agent guide

Canonical instructions for agents that develop this repository. Agent-specific files
(`CLAUDE.md`, `.github/copilot-instructions.md`) only point here; change rules here, not there.
Guidance for agents that *use* Notaro is a separate product deliverable (`skills/notaro/`).
Consumer documentation is canonical in `docs/guide/`; the skill is derived from it. Edit the
guide, then run `python3 .github/workflows/scripts/skill-references.py`, which writes
`skills/notaro/references/`. Product documentation links to the guide, never into the skill,
except to `SKILL.md` or the folder to introduce or install it.

## Sources of truth

1. [Design index](docs/design.md) and its linked specifications define behavior.
2. [Acceptance index](docs/acceptance.md) defines the 54 scenarios that demonstrate it. Their names describe
   them and stay stable; `python3 regression/run.py --list` prints them.
3. [Issue #8](https://github.com/Kralizek/notaro/issues/8) tracks 1.0.0: work packages, exact
   approved layout and the
   [implementation direction](https://github.com/Kralizek/notaro/issues/8#issuecomment-8252580459).

Read the relevant specification before changing its contract. The merged docs override older
issue comments and spikes. Consequential design changes need the owner's decision; record
smaller deviations, including any from the layout, with their reasons in #8 before making them.

## Invariants

These are reminders; the linked documents define the exact semantics.

- Prefer fresh work over false evidence. Anything unsupported, partial or unproven is
  ineligible: it neither reads nor writes evidence.
- Only a definitive successful execution creates an attestation. There are no failure records;
  a definitive failure with consistent inputs invalidates. ([domain](docs/design/domain.md))
- A composition is structure, never positive evidence. Verify every constituent; a disabled
  part prevents full verification. ([records](docs/design/records.md)) When all are verified, the
  whole command is skipped, without an opt-in. ([configuration](docs/design/configuration.md))
- **Notaro is a validation-evidence platform, not a build system.** The core guarantees reuse only
  for admissible evidence against the same validation identity and configured input contributions.
  Consumers own the completeness of those inputs, their validator's prerequisites and required
  artifacts; reuse restores nothing. Integrations own workload-specific execution, eligibility and
  diagnostics, not the consumer's declaration of equivalence. See the
  [responsibility boundary](docs/foundation.md#responsibility-boundary).
- The core and generic CLI/coordinator stay workload-agnostic. No hidden inputs, automatic
  dependency discovery, workload-specific command interpretation or environment injection.
  The current presets contain source alone. Future opt-in workload presets may help consumers
  configure explicit inputs, but must not silently change the fingerprint contract.
  Document what a skipped command cannot observe and how to declare it.
  ([configuration](docs/design/configuration.md))
- Store state is an event set. Joins union events, never delete them, and never revive a record
  that has not observed an invalidation. No last-writer-wins. ([store state](docs/design/store-state.md))
- Evidence lives in local files, one envelope per fingerprint. Git is only the transport, used
  by explicit `refresh` and `publish`. ([local store](docs/design/local-store.md),
  [Git](docs/design/git-synchronization.md))
- Capture inputs before the first relevant compilation and recheck them afterwards. Changed or
  unproven inputs mean no evidence. ([native integrations](docs/design/native-integrations.md))
- Trust is cooperative, not cryptographic. Never give untrusted code publishing credentials.
  ([trust](docs/design/trust.md))
- Notaro failures never masquerade as validator outcomes, or the reverse.
  ([reports](docs/design/reports.md))

## Layout and architecture

#8 holds the full tree. Create each project with its work package, never as empty scaffolding.

| Path | Responsibility |
| --- | --- |
| `src/Notaro.Engine` | Domain, verification, configuration, providers, stores, shared IPC |
| `src/Notaro.Cli` | Self-contained `notaro` executable and its .NET tool packages, coordinator host, reports and events |
| `src/Notaro.VSTest`, `src/Notaro.MTP` | Independent platform integration packages |
| `src/Notaro.MTP.Launcher` | Process that stands in for an MTP module, shipped inside `Notaro.MTP` |
| `src/Notaro.Build` | Shared MSBuild wiring, root hooks and pre-build capture |
| `tests/` | `Notaro.{Engine,Cli,VSTest,MTP}.Tests` and `Notaro.Engine.IntegrationTests` |
| `regression/` | Regression and acceptance harness with its fixtures |
| `protocols/` | Language-independent OpenCLI, JSON and protobuf contracts |
| `docs/guide` | Canonical consumer manual |
| `features/notaro`, `actions/setup`, `skills/notaro` | Distribution, and agent guidance derived from the guide |

- Dependencies flow toward Engine, which knows nothing of the CLI, VSTest, MTP or Hooksmith.
- One solution (`Notaro.slnx`), central package management, shared build properties.
- Develop with the .NET 11 SDK and C# 15. Engine and code loaded by native hosts must run on
  .NET 10; prove it with tests on both SDKs rather than dropping an advertised SDK.
- Schemas and golden vectors in `protocols/` are contracts. Change them together with the
  design docs, generated code and consumers.

## Environment and validation

Use the existing devcontainer; [local development](docs/development.md) covers tools,
authentication and the Copilot runner. Do not create a second environment.

```sh
bash .devcontainer/tests/toolchain.sh                      # tools work; use when one seems missing
bash .devcontainer/tests/smoke.sh                          # full devcontainer check
shellcheck -x -P SCRIPTDIR .devcontainer/*.sh .devcontainer/tests/*.sh .devcontainer/bin/*
```

Run these before every milestone:

```sh
dotnet format --verify-no-changes
dotnet build --warnaserror
dotnet test                                                # every suite; Engine runs on .NET 10 and 11
dotnet test tests/Notaro.Engine.Tests -f net10.0           # one fast suite on one runtime
python3 protocols/tools/verify-vectors.py                  # golden vectors, independent of the C# code
python3 regression/run.py                                  # acceptance scenarios by name; see regression/README.md
```

- Use **NUnit** for all repository unit and integration tests. Unit tests cover the domain,
  vectors, reconciliation and configuration; integration tests cover files, Git, processes, IPC,
  concurrency and native wiring.
- The regression harness may use any suitable runtime (Python, Deno, shell). Its fixtures are
  real NUnit, xUnit and MSTest projects, across VSTest, MTP and SDKs 10 and 11.
- Evidence crosses systems. What enters a fingerprint or an identity must be the same on all of them;
  the handoff jobs of `acceptance.yml` prove it with real executables.
- Spike PRs [#5](https://github.com/Kralizek/notaro/pull/5) and
  [#6](https://github.com/Kralizek/notaro/pull/6) are evidence. Reimplement their cases; keep
  their branches and never merge their code.
- Keep fast tests, integration tests and regression workloads separate. Report acceptance by
  scenario name with SHA, OS, architecture and SDK. Test counts, spikes and exit codes alone do not
  pass a scenario; report untested ones as untested.

## Changes, documentation and releases

- One logical change per PR, without unrelated refactoring. Update tests, docs and contracts
  together with behavior.
- `CHANGELOG.md` describes consumer-visible changes under `## Unreleased`. Amend
  an existing entry before adding another; leave out CI, tests, refactoring and docs. Never
  rewrite published sections.
- Follow [MinimalOpenAPI](https://github.com/Kralizek/MinimalOpenAPI/blob/master/docs/releasing.md)
  release conventions, as described in [releasing](docs/releasing.md): `v` tags, SemVer, one
  manually dispatched workflow with channels and dry run, one version for everything except the
  Dev Container Feature, which has its own and no Git tag.
- Never print, commit or forward credentials.

**Never merge, tag, release or publish without the owner's explicit authorization.** Green CI,
an approving review or a finished stack is not authorization.

## Autonomous execution

- Start with a dependency graph of work packages. Deliver small, independently reviewable PRs;
  stack dependent ones and parallelize independent ones where practical.
- Continue without waiting for human review or per-PR approval; the owner may review at any time.
  Interrupt only for consequential design changes or unresolved blockers.
- Validate each milestone and recover from failures within the budgets below. Track dependencies,
  merge order, decisions and outstanding work in #8.
- On completion report the PR graph, proposed merge order, exact validated SHAs, acceptance
  results, blocker resolutions and deferred findings.

## CI observation and recovery

Observe CI at coherent milestones, not on every commit. Record the PR head SHA. Work out from
event, branch, path filters and [the plan of CI](docs/development.md#what-ci-runs) which checks apply. `Validation result`
summarizes those of CI. Do not wait for unrelated
checks, and never count a missing required check as a success.

1. **Discover** the expected checks: up to 6 queries in total, the first immediately and the
   others 30 seconds apart. If any never appears, report `BLOCKED` with evidence.
2. **Await** results: up to 10 queries in total, the first immediately and the others 30 seconds
   apart. Let all applicable checks finish before classifying failures. If any is still running,
   report `PENDING` with the SHA, the unresolved checks and the recovery state; do not claim
   success. Independent work may continue.
3. **Recover** from failures: diagnose from logs, make a bounded in-scope fix, run local checks,
   push and observe the new SHA.

| Failure | Recovery attempts per authorized implementation round |
| --- | ---: |
| Lint or format | 3 |
| Code regression | 5 |
| Transient infrastructure, with evidence | 3 |

The counters are independent, count every attempt started and do not reset on new commits or
reruns. Stop and report a blocker when a budget is exhausted, the cause is ambiguous, access is
missing or the fix needs an out-of-scope architectural change. Explicit owner overrides win.
Do not claim to be monitoring once execution has stopped.

At each milestone report the validated SHA, applicable checks and results, merge status, used and
remaining recovery attempts, pending checks and blockers. Recommend independent review according to
complexity and risk. After an authorized merge, verify the applicable post-merge checks, not
unrelated release or deployment workflows.

## Copilot review

You may request a Copilot review when a PR is sufficiently refined, not on each commit or
milestone: `gh pr edit <number> --add-reviewer @copilot`. Poll for up to 10 minutes, 30 seconds
apart, then continue. Read the summary, inline comments and threads in full, and classify every
actionable finding with reasons and evidence:

| Likelihood | Severity | Disposition |
| --- | --- | --- |
| High | High | Blocking: resolve and validate before the stack is ready for acceptance |
| High | Low | Fix opportunistically, or record a specific follow-up with rationale |
| Low | High | Fix opportunistically, or record a specific follow-up with rationale |
| Low | Low | Fix if easy and worthwhile, or dismiss with an explicit reason |

When reviewing changes to the engine, CLI, configuration, integrations or consumer guidance,
check the [responsibility boundary](docs/foundation.md#responsibility-boundary). In particular,
reject hidden workload-specific inputs or behavior in the generic core; require explicit
configuration and evidence that relevant declared differences cause a miss while equivalent
portable inputs still reuse. Do not promise that reuse produces artifacts or proves undeclared
dependencies. A proposed change to this boundary requires the owner's decision before implementation.

When reviewing, check every change of what builds the executable: the runner images and jobs in
`artifacts.yml`, `executable.sh`, and the .NET SDK version. They decide the glibc that users need.
Report it as High/High if the PR neither updates the
[documented requirement](docs/executable-size.md#glibc) everywhere that section lists nor states,
with the measured version, that it stays the same.

- A later PR in the stack may carry the fix when rewriting a parent is costly; avoid needless
  rebases. Link the finding to the fixing PR or follow-up issue and explain the choice.
- A High/High finding blocks until its fix is validated, wherever it lands. Dismissing, deferring
  or resolving a thread is not a fix. Assess whether intermediate merges are safe and state any
  ordering constraints.
- Reply to and resolve addressed threads on agent-owned work. Leave human conversations open.
- Findings do not expand scope automatically.
