# Portable validation records

Success evidence, complete structural composition, verification recursion and provenance.

[Design index](../design.md) · [Acceptance index](../acceptance.md)

## Specification

### Attestation

Portable attestation (JSON serialization v1; illustrative digest):

```json
{
  "kind":"attestation","version":1,
  "validation":"vstest:example",
  "fingerprint":"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa",
  "attester":"developer-a","executedAt":"2026-12-30T14:00:00Z",
  "providers":{"source":{"identity":"git","version":"1.0.0"}},
  "data":{"passed":13,"failed":0,"skipped":0}
}
```

Immutable success-only evidence; named provenance mandatory, optional opaque JSON data. Reuse preserves original provenance/time/attester. Identity resolved once per invocation: NOTARO_ATTESTER > Git author name > OS username. Separate record, fingerprint, configuration, layout and protocol versions. No raw contributions, execution history, revisions, authentication/signature or acceptance chain inside the record.

### Composition

Composition (same record union, no stored constituent fingerprints):

```json
{
  "kind":"composite","version":1,
  "validation":"command:sha256:example",
  "fingerprint":"bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb",
  "parts":[{"validation":"vstest:example","target":"tests/Api.Tests.csproj","workingDirectory":".","attestationEnabled":true}]
}
```

Nonempty, complete, explicitly enabled/disabled parts; reject duplicate identities, invalid paths, cycles, unknown record kinds. Structural equivalence is order-independent canonical digest of complete descriptors (sort by stable identity, include target, directory, opt-out), independent of record selection ID. Recursive verification computes constituent fingerprints in portable contexts, never assumes producer child hashes; disabled means no lookup or input contribution for that part; all recursively evaluated parts must be verified. Then the composition verifies the whole command, for which the inputs are the only contract of equivalence; see [configuration](configuration.md#integration-policy-and-reuse-of-whole-commands). A composition is structure, not proof.

One verification judges one state: all levels use the same observation of the inputs that do not depend on the validation. If other inputs exist, the whole command is observed again at the end, and a difference means that nothing is verified. So evidence of parts for a newer state never confirms the structure of an older one.

## Related specifications

- [Domain model and engine contracts](domain.md)
- [Fingerprint format and equivalence](fingerprints.md)
- [Store state and reconciliation](store-state.md)

Decision history: [8236110866](https://github.com/Kralizek/notaro/issues/2#issuecomment-8236110866), [8239250296](https://github.com/Kralizek/notaro/issues/2#issuecomment-8239250296). The [final review reconciliation](https://github.com/Kralizek/notaro/issues/2#issuecomment-8251700168) supersedes affected historical snapshots.
