# Notaro 0.1.0 — Acceptance index

Normative behavior: [design](design.md). This is a specification of tests to implement, not a report of passing product tests. The design review is resolved; actual product acceptance is outstanding. Each ID denotes an independently reproducible scenario (parameterized variants are required where listed). Do not mark an acceptance case passed based on a spike, unit test count alone, or a child process exit alone.

## Scenario specifications

| Specification | IDs |
| --- | --- |
| [Fingerprint, providers and configuration](acceptance/fingerprints-providers-configuration.md) | A01–A08 |
| [Execution, composition and reporting](acceptance/execution-and-reporting.md) | B01–B13 |
| [Store state and durability](acceptance/store-state-and-durability.md) | C01–C10 |
| [Git synchronization](acceptance/git-synchronization.md) | D01–D07 |
| [Native integration matrix](acceptance/native-integrations.md) | E01–E10 |
| [Trust, distribution and performance](acceptance/trust-distribution-performance.md) | F01–F06 |

## Test method and gates

Use disposable repos/workspaces, a bare remote and at least three independent clones, synthetic provider commands with controlled stdout/errors, an external JSON plugin and gRPC service, test execution markers and controlled MSBuild fixtures. Control environment, SDK, platform, clock order, extra inputs and store state; compare both stdout JSON and actual child execution/markers and inspect remote/local envelopes (test-only access, not user history API). For each scenario record exact version/head, OS/arch, SDK/platform, setup/commands, expected and actual exit, child exit, observations/records, diagnostics, evidence and artifact state. Assert no unintended child execution, write/network transition or provenance alteration. Negative fixtures must actually fail the assertion under a deliberately broken implementation when feasible.

All critical correctness and operational cases must pass on the supported matrix; no false positive evidence accepted, no acknowledged invalidation silently lost. Unsupported/unclassified route must produce no evidence and honest diagnostics; not a pass for advertised support. Report skipped/inapplicable rows with reasons, no invented counts. Capture product logs/artifacts and reproducible test seed. Do not equate exact envelope layout with portable record semantics; test malformed data defensively.

## Traceability and release gate

The release and PR regression gates require the applicable functional scenarios A01–F03. F04 and F05 remain required performance scenarios in the harness, executed independently through the manual Performance workflow. They assert correctness and report measurements, but neither a measurement run nor a timing threshold is a release gate. F06 remains a separate controlled real-repository trial.

- Work package 1: A01–A04, B01–B03, F01.
- Work package 2: A05–A08, C01–C07, F03.
- Work package 3: B01–B13, E08/E10.
- Work package 4 (revised local files and Git transport): C01–C10, D01–D07, F05.
- Work package 5: E01–E10, B04–B11.
- Work package 6: F01–F06, A/B/C/D/E applicable matrix.

Before acceptance, create version-controlled OpenCLI/JSON/protobuf schemas, canonical vectors, explicit integration IDs/build observation contract and provider input-entry encoding/option documentation, compile and cross-language interoperate. Validate full applicable checks at exact milestone SHA. Record failures or intentionally deferred support; don't silently change requirements. No product implementation/merge or certification is authorized by this document.

Spike context: Linux-only model reported 0 errors in 100,000 random and 42,668 bounded exhaustive histories for unique event set; 118 process kills with no acknowledged invalidation lost; 0/160 file writes exhausted vs 84/160 Git-ref at 32 separate-key writers; 0/32 false positive with first hook vs 16/32 per-project. This is strong experimental support, not proof, cross-platform or power-loss evidence, and was not independently rerun for this specification.
