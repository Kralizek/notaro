# Notaro — Project foundation

**Validate once. Verify anywhere.**

Notaro is a proposed technology-agnostic system for recording, sharing, and verifying evidence of software validations, so that humans, AI agents, and CI can avoid repeating work that has already been done against equivalent inputs.

The project is at the design stage. The commands and configuration examples below are intended interfaces, not implemented functionality.

## Motivation

Local development and CI frequently perform the same validation work. As agents accelerate development and generate more commits and pull requests, duplicating this work can increase feedback latency, runner congestion, and compute costs.

Notaro separates validation execution from the decision to accept its results. Tests, linting, compilation checks, static analysis, and other validations can all be candidates for reuse when their relevant inputs and evidence are satisfactory.

## Objectives

- Eliminate redundant validation execution, locally and in CI.
- Share validation results across developers, agents, and execution environments.
- Preserve confidence in the results when execution and verification happen in different environments.
- Reduce compute costs and feedback times without significantly changing existing development workflows.

## Guiding principles

- **Technology agnostic:** the core does not know about .NET, test frameworks, or a particular CI provider.
- **Transparent by design:** prefer native integrations that preserve ordinary commands; provide a wrapper as a universal fallback.
- **Content-based validity:** evidence is applicable when all relevant inputs are equivalent, not merely when branch names or commit IDs match.
- **Explicit dependencies:** every input that can affect the outcome must contribute to the fingerprint. When equivalence cannot be established, do not reuse evidence.
- **Time independence:** elapsed time alone does not invalidate evidence. Time can be an explicit input when it matters.
- **Preserved provenance:** reuse does not change the original executor, execution timestamp, or assurance of the evidence.
- **Cooperative trust:** start with collaborative humans and agents, with stronger assurance where practical.
- **Conservative reuse:** missing, invalid, or unacceptable evidence requires fresh validation or rejection, according to the caller's policy.
- **Progressive adoption:** require no replacement of existing CI workflows, mandatory configuration file, central service, or external plugin runtime.
- **Transparency of results:** distinguish reused results from freshly executed validations.

## Basic concepts

| Concept | Definition |
| --- | --- |
| Validation | A unit of work whose outcome can be evaluated. |
| Input | Anything that can influence the outcome of a validation. |
| Fingerprint | A deterministic representation of a validation definition and its relevant inputs. |
| Attestation | Evidence of actual execution against a particular fingerprint, including its outcome and original provenance. |
| Input provider | A component responsible for calculating the fingerprint contribution of an input. |
| Attestation store | A component responsible for storing and retrieving attestations. |

The primary lookup is by validation fingerprint, not by producer, branch, or commit.

## Execution model

1. A validation is requested, either through the wrapper or a native integration.
2. The relevant input providers determine the fingerprint.
3. Notaro queries the attestation store.
4. If acceptable evidence exists, Notaro reuses it.
5. Otherwise, Notaro requests or performs fresh execution when permitted, recording the resulting evidence.
6. A verifier-only caller rejects a request when acceptable evidence is absent.

A validation may only be reused if the evidence covers the requested work and the inputs actually used during execution match the declared fingerprint. An attestation is not a substitute for required output artifacts or intentional side effects.

## CLI and integrations

The CLI is the primary integration boundary. The intended implementation is .NET, with a self-contained executable as the preferred distribution model.

```sh
# Reuse acceptable evidence, or execute and record the result.
notaro run -- dotnet test

# Require acceptable evidence without executing the validator.
notaro verify -- dotnet test

# Execute regardless of reusable evidence and record the result.
notaro run --force -- dotnet test

# Other validators use the same model.
notaro run -- dotnet format --verify-no-changes
notaro run -- terraform validate
notaro run -- npm run lint
```

The wrapper controls execution of a validator; native integrations instead retain control and use the CLI's machine-readable contract to prepare and complete validations. For .NET, VSTest and Microsoft.Testing.Platform are the intended integration levels, rather than coupling the core to NUnit, xUnit, or MSTest. Integrations should be able to submit batches of validations to avoid spawning a process per test.

A team may accept evidence on pull requests while requiring a fresh validation on its main branch. Evidence produced by either local development or CI is eligible for subsequent use if accepted by the consumer's policy. Accepting a local attestation in CI does **not** make it a CI-executed validation.

## Extensibility and configuration

There are two primary provider extension points: **input providers** and **attestation stores**.

- Built-in implementations may be ordinary .NET components.
- External implementations should use a language-independent JSON request/response contract over standard input and output.
- Deno is a supported direction for source-based TypeScript plugins, not a required runtime or the implementation platform of the CLI.
- Begin with a simple per-invocation protocol; defer long-lived RPC, WebAssembly, and other plugin hosts until justified.

Inputs may be Git source snapshots, project dependencies, a certificate, a test database snapshot, a calendar period, or other domain-specific state. Multiple providers may contribute to a fingerprint. Calendar-dependent validations can use a provider returning the year, month, day, or other explicitly selected period instead of a general time-to-live.

Notaro should have a single canonical configuration format, available to all integrations, but zero-configuration usage should remain possible. The working filename is `notaro.yaml`, with `NOTARO_` as the environment variable prefix.

Configuration describes how the engine is composed: providers, their settings, and stores. It is not a replacement for a CI workflow or a validation orchestration language. Shared configuration and inheritance may be useful; detailed syntax and resolution rules are not yet established.

Local storage is a natural default candidate. A Git-backed shared store (including a dedicated orphan branch) is an infrastructure-free candidate for collaboration. Git Notes, object storage, and other backends are possible alternatives, not requirements of the core.

## Trust and correctness

Notaro records attestations; it does not claim cryptographic proof that arbitrary computation was performed correctly. Trust depends on the producer, the evidence, and the receiving policy. A signature can establish integrity and attribution, but does not independently establish that a claimed execution happened.

The central acceptance policy remains authoritative even if a local hook is bypassed. In particular, CI should not silently trust executable plugin definitions or weakened validation requirements introduced by an untrusted pull request.

Time-independent validity does not imply permanent storage. Evicting evidence should cause a cache miss, not make equivalent inputs inherently invalid. Auditing, signing, retention, and synchronization require separate design decisions.

## Non-objectives

- Replace CI/CD platforms, build systems, or testing frameworks.
- Schedule distributed tasks.
- Implement automatic individual-test dependency impact analysis as an initial requirement.
- Create a universal validation orchestration or rule-selection language.
- Defend against fully compromised execution environments.
- Achieve cryptographically provable arbitrary computation.

## Open design decisions

- Exact domain contracts, attestation format, and signing strategy.
- Validation granularity and the dependency-discovery capabilities of native integrations.
- Configuration schema, discovery, inheritance, and precedence.
- Store implementations, synchronization, concurrent updates, and retention.
- Git hooks and CI integration details, including independent auditing and acceptance policies.
- MVP scope, compatibility, distribution, and performance measurements.

## Project status

Design only. Implementation, packaging, and release plans are not yet established.
