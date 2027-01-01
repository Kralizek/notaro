# Notaro 0.1.0 — Design index

Status: settled behavioral baseline for implementation planning, not compiled interfaces. See [foundation](foundation.md), [acceptance](acceptance.md) and [review closure](https://github.com/Kralizek/notaro/issues/2#issuecomment-8251700168). Illustrative field spellings and schema fragments are v1 working contracts: version-controlled executable schemas and golden vectors are implementation deliverables; they must preserve these semantics. Routine details below make conservative choices within the agreed design; no new feature authorization.

This index organizes the agreed specification into focused documents. Read the relevant topic before modifying its contracts; cross-cutting changes must reconcile the linked specifications.

## Core and contracts

| Specification | Scope |
| --- | --- |
| [Domain model and engine contracts](design/domain.md) | Validation identity, context, engine and store interfaces, results and execution semantics. |
| [Fingerprint format and equivalence](design/fingerprints.md) | Canonical JSON, digest, numeric and provenance rules. |
| [Portable validation records](design/records.md) | Success evidence, complete structural composition, verification recursion and provenance. |

## Storage and sharing

| Specification | Scope |
| --- | --- |
| [Store state and reconciliation](design/store-state.md) | Event algebra, opaque observation tokens, conflicts and mutation semantics. |
| [Local filesystem storage](design/local-store.md) | Persistent per-fingerprint envelopes, namespaces, locking and crash recovery. |
| [Git synchronization](design/git-synchronization.md) | Branch layout, remote policy, accepted tip, shallow clones, refresh and publish. |

## Composition and extensions

| Specification | Scope |
| --- | --- |
| [Workspace and configuration](design/configuration.md) | Resolution, root, settings, aliases and reuse of whole commands. |
| [Built-in input providers](design/input-providers.md) | Repository/filesystem snapshot inputs, platform, environment variables and executable output. |
| [Provider catalog and process contracts](design/external-providers.md) | Provider kinds, process settings, concurrent calls, diagnostics and failure rules. |
| [JSON/stdio plugin protocol](design/plugin-protocol.md) | One-operation transport, input/store messages, discovery and optional sync. |
| [Managed service gRPC protocol](design/service-protocol.md) | Lifecycle, isolation, unary RPC contracts and protobuf v1. |

## Execution and integration

| Specification | Scope |
| --- | --- |
| [Command line and execution policy](design/cli.md) | CLI surface, hashed identities and aliases, participation, run/verify and force. |
| [Native .NET integrations](design/native-integrations.md) | Supported entry points, capture before build, platform-safe reuse, skipping and opt-out. |
| [Native invocation coordinator protocol](design/invocation-protocol.md) | Wrapped IPC, declaration, correlation, terminal outcomes and protobuf v1. |
| [Machine-readable results and exit status](design/reports.md) | JSON/text contract, dispositions, diagnostics and exit precedence. |
| [Hooksmith event stream](design/events.md) | EventDocument catalog, sequence, delivery semantics and privacy. |

## Security boundary and delivery

| Specification | Scope |
| --- | --- |
| [Trust and certifying CI](design/trust.md) | Cooperative scope, trusted config and publication boundaries. |
| [Architecture and distribution](design/distribution.md) | Projects, runtime targets, package and release channels, reference adapters. |

## Decision history

[provider closure](https://github.com/Kralizek/notaro/issues/2#issuecomment-8236110866), [CLI closure](https://github.com/Kralizek/notaro/issues/2#issuecomment-8250115328), [platform findings](https://github.com/Kralizek/notaro/issues/2#issuecomment-8249075769), [MVP scope](https://github.com/Kralizek/notaro/issues/2#issuecomment-8250227121), [review dispositions](https://github.com/Kralizek/notaro/issues/2#issuecomment-8251076286), [final reconciliation](https://github.com/Kralizek/notaro/issues/2#issuecomment-8251700168). These are historical references; the latter review overrides stale snapshots. Further refinements are recorded in [the documentation review](https://github.com/Kralizek/notaro/pull/7#pullrequestreview-6573352911) and the owner-approved response on issue #2.
