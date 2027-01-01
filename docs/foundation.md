# Notaro — Project foundation

**Validate once. Verify anywhere.**

Notaro is a technology-agnostic, content-based validation evidence cache. Humans, agents and CI can share evidence and avoid repeating independent validations against equivalent relevant inputs. It does not schedule work, manage dependencies, or replace a validator.

This is the foundation of the agreed 1.0.0 design. For using Notaro, start with the [README](../README.md). [Design specification](design.md) defines the behavior; [acceptance specification](acceptance.md) defines how it must be demonstrated. [Issue #2](https://github.com/Kralizek/notaro/issues/2) is the decision history, including the [review reconciliation](https://github.com/Kralizek/notaro/issues/2#issuecomment-8251700168). Later approved decisions supersede older snapshots.

## Motivation and principles

Repeated tests, lint, compilation checks and analyses consume local and CI compute and delay feedback. Reuse an actual successful validation only when its identity and every relevant input are equivalent. Branch, commit, timestamp and producer are not the cache key. Prefer fresh work over false evidence. Keep original provenance; reuse is not execution. Adoption should not require a configuration file, hosted service or replacement of CI workflows. Explicit force is required when fresh execution or its artifacts are necessary.

## Responsibility boundary

Notaro is a platform for validation evidence. Be strict about evidence correctness, while leaving what defines equivalence extensible and explicit.

- **Core and generic CLI:** enforce validation identity, configured input contributions, admissibility, provenance, consistency and invalidation. Generic commands are opaque; a successful exit is evidence of that command's outcome, not proof that all internal checks ran. The core and generic coordinator must not infer application dependencies, inject workload-specific variables, interpret workload-specific options or restore artifacts.
- **Integrations:** understand their own execution and outcomes, provide eligibility and actionable diagnostics, and observe their native validation identities. They use the general evidence contracts; they must not move workload knowledge into the core or silently make undeclared dependencies part of whole-command reuse.
- **Consumers (including their agents):** choose the validation, declare every input and parameter that can affect the result, ensure the validator actually performs the intended work, and produce prerequisites and required artifacts. Build outputs, test reports and packages are not restored by reuse. If equivalence cannot be described reliably, run the validation without reuse; when outputs are required, execute the artifact-producing step.

The source-only defaults are a starting point, not a universal proof of equivalence. Future workload-specific presets may make explicit configuration easier to adopt, inspect and override; they are not implicit workload detection or a new feature of 1.0.0. The evidence and invalidation model remains unchanged.

This records the owner decisions in [#43](https://github.com/Kralizek/notaro/issues/43) and [#29](https://github.com/Kralizek/notaro/issues/29); see the [configuration specification](design/configuration.md) for whole-command reuse and its limits.

## Concepts

- **Validation:** opaque stable identity and optional target; an execution context identifies its working directory.
- **Fingerprint:** deterministic digest of the validation identity and named input contributions.
- **Attestation:** immutable evidence of a definitive successful execution.
- **Composition:** a complete structural description of constituent validations; it is not itself positive evidence. Verify each constituent independently, and an opted-out part prevents full verification.
- **Store:** at most one current record per fingerprint, including none. Internal reconciliation metadata prevents stale records from reviving invalidated evidence. No consumer history API.
- **Input provider:** computes a contribution; **store provider:** manages validation records; **integration:** owns the validator execution, using the core/runtime.

## User experience

Commands:

```sh
notaro run -- dotnet test
notaro verify -- dotnet test
notaro run --force -- dotnet test
notaro run -- dotnet format --verify-no-changes
notaro refresh
notaro publish
```

Verify never executes; run reuses admissible evidence or executes. Generic commands are opaque. VSTest and Microsoft.Testing.Platform integrations augment ordinary commands, independently attesting project/TFM validations and, for eligible successful wrapped commands, registering a complete root composition. If every constituent of a complete composition is verified, the whole command is skipped; otherwise it starts and its constituents are reused one by one. A skipped command evaluates nothing, so whatever can change its result must be an input. Native standalone invocations fail open for execution. Explicit evidence commands report Notaro failures separately from child outcomes.

All relevant inputs must be observed before any relevant compilation and rechecked for consistency. Unsupported/no-build or unproven provenance disables evidence where detectable; standalone solution runs require a root hook. Not a build/artifact cache; transient input edits restored before rechecking and stale incremental outputs are known limitations.

## Local-first collaboration

Default in a Git repository: fingerprint the whole containing repository's actual tracked and relevant untracked working-tree contents, and portable workspace scope; use one atomic local file envelope per fingerprint. Git is the explicit sharing transport via a configurable conventional orphan branch (default `notaro/store`) and remote. Local reads/writes work offline; refresh joins incoming events/records, publish merges and pushes append-only snapshots, detects rewritten remote history, and does not run pre-push hooks. Outside Git: use filesystem inputs and a local store outside input scope. Explicit config replaces presets, and no preset contains the platform: declare it when OS/architecture matters. No daemon or automatic network operation.

## Configuration and extensibility

One `notaro.yaml` root configuration (schema version 1), resolved upward from invocation directory, including across Git boundaries; one workspace/repository only. Trusted CI can specify an external configuration and separate workspace root. Two provider roles; built-in Git/filesystem, built-in platform and environment inputs and generic executable-input, JSON/stdio plugin and managed local gRPC service adapters. External processes are trusted executables; no Deno dependency in the CLI (TypeScript plugins may use it). No nested config, multi-root/repo, or independent hosted service kind in MVP.

## Trust

Notaro 1.0.0 is a cooperative store-level trust system. Record writers can fabricate evidence or structure, and a claimed attester name is not authenticated. Fingerprint equivalence is not cryptographic proof of execution. A trusted CI policy must choose trustworthy configuration, providers and write permissions; do not make untrusted code a publisher of trusted evidence. Fresh CI execution remains available for releases, main branch, audit or unsuitable inputs. Signing, attester authentication and richer policy are later work.

## Delivery and scope

.NET 11/C# 15 development, self-contained CLI, compatible native integrations for validated .NET 10/11 SDK hosts; platform-neutral core, runtime composition, language-independent provider/IPC contracts, independent native platform packages and shared root hook. GitHub release artifacts and checksums, Dev Container Feature, optional lightweight GitHub setup Action. Text/JSON results and optional Hooksmith-compatible event stream. Validate advertised OS/architecture support before release.

No workflow scheduler, artifact restoration, individual test dependency graph, automatic dependency-impact analysis, full build provenance, arbitrary nested wrapper support, strong attestation trust, automatic archival/expiry/compaction, hook installation or automatic publication. Measurements must compare actual work and outcomes; cost savings remain hypotheses until a controlled trial.

## Status

The six design packages were reconciled after independent review. The [feasibility spike #4](https://github.com/Kralizek/notaro/issues/4) and [follow-up draft PR #6](https://github.com/Kralizek/notaro/pull/6) provide Linux-only feasibility/model evidence, not product validation. [Issue #8](https://github.com/Kralizek/notaro/issues/8) tracks the implementation and its acceptance results. Release, merging and real-repository trials require separate authorization.
