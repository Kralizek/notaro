# Notaro 1.0.0 — Acceptance index

Normative behavior: [design](design.md). This is a specification of tests to implement, not a report of passing product tests. The design review is resolved; actual product acceptance is outstanding. Each name denotes an independently reproducible scenario (parameterized variants are required where listed). Do not mark an acceptance case passed based on a spike, unit test count alone, or a child process exit alone.

## Scenario specifications

| Specification | Domains |
| --- | --- |
| [Fingerprint, providers and configuration](acceptance/fingerprints-providers-configuration.md) | `inputs` |
| [Execution, composition and reporting](acceptance/execution-and-reporting.md) | `execution` |
| [Store state and durability](acceptance/store-state-and-durability.md) | `store` |
| [Git synchronization](acceptance/git-synchronization.md) | `synchronization` |
| [Native integration matrix](acceptance/native-integrations.md) | `native` |
| [Trust, distribution and performance](acceptance/trust-distribution-performance.md) | `trust`, `distribution`, `performance`, `trial` |

A scenario has a stable, descriptive name, which says what it is about. Its domain only groups it, so a scenario can be added, removed or moved to another domain without renaming any other. [`scenarios.json`](../regression/scenarios.json) lists every name with its domain and title, and `coverage.txt` beside it lists the required cases. The tests of the harness fail if a name is missing in its specification.

Until 1.0.0-alpha.2, scenarios had numbers such as `B05`. [`former-identifiers.json`](../regression/former-identifiers.json) maps all 54 of them to their names, for reading older reports, issues and commits. A result with numbers is never counted as acceptance. Only the Performance workflow translates them, because it can measure older revisions.

## Test method and gates

Use disposable repos/workspaces, a bare remote and at least three independent clones, synthetic provider commands with controlled stdout/errors, an external JSON plugin and gRPC service, test execution markers and controlled MSBuild fixtures. Control environment, SDK, platform, clock order, extra inputs and store state; compare both stdout JSON and actual child execution/markers and inspect remote/local envelopes (test-only access, not user history API). For each scenario record exact version/head, OS/arch, SDK/platform, setup/commands, expected and actual exit, child exit, observations/records, diagnostics, evidence and artifact state. Assert no unintended child execution, write/network transition or provenance alteration. Negative fixtures must actually fail the assertion under a deliberately broken implementation when feasible.

All critical correctness and operational cases must pass on the supported matrix; no false positive evidence accepted, no acknowledged invalidation silently lost. Unsupported/unclassified route must produce no evidence and honest diagnostics; not a pass for advertised support. Report skipped/inapplicable rows with reasons, no invented counts. Capture product logs/artifacts and reproducible test seed. Do not equate exact envelope layout with portable record semantics; test malformed data defensively.

## Traceability and release gate

The release requires the applicable functional scenarios on every supported platform, which are all of them except the domains `performance` and `trial`. `execution-overhead` and `store-performance` remain required performance scenarios in the harness, executed independently through the manual Performance workflow. Pull requests may run a reduced [profile](development.md#what-ci-runs), which is never acceptance of a release. They assert correctness and report measurements, but neither a measurement run nor a timing threshold is a release gate. `real-repository-trial` remains a separate controlled real-repository trial.

Before acceptance, create version-controlled OpenCLI/JSON/protobuf schemas, canonical vectors, explicit integration IDs/build observation contract and provider input-entry encoding/option documentation, compile and cross-language interoperate. Validate full applicable checks at exact milestone SHA. Record failures or intentionally deferred support; don't silently change requirements. No product implementation/merge or certification is authorized by this document.

Spike context: Linux-only model reported 0 errors in 100,000 random and 42,668 bounded exhaustive histories for unique event set; 118 process kills with no acknowledged invalidation lost; 0/160 file writes exhausted vs 84/160 Git-ref at 32 separate-key writers; 0/32 false positive with first hook vs 16/32 per-project. This is strong experimental support, not proof, cross-platform or power-loss evidence, and was not independently rerun for this specification.
