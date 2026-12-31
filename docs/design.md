# Notaro 0.1.0 — Design specification

Status: settled behavioral baseline for implementation planning, not compiled interfaces. See [foundation](foundation.md), [acceptance](acceptance.md) and [review closure](https://github.com/Kralizek/notaro/issues/2#issuecomment-8251700168). Illustrative field spellings and schema fragments are v1 working contracts: version-controlled executable schemas and golden vectors are implementation deliverables; they must preserve these semantics. Routine details below make conservative choices within the agreed design; no new feature authorization.

## 1. Domain and fingerprint

Opaque nonempty, case-sensitive validation identity; optional filesystem target; separate validation context (working directory). Paths in persisted descriptors use root-relative normalized slash separators, root '.', no absolute/escaping paths. Runtime directory is resolved against consumer workspace. Do not normalize opaque argument strings, names or provider values. Inputs must all contribute; failure is operational error, not partial key. Fingerprint document:

```json
{"version":1,"validation":"vstest:example","inputs":{"sdk":"11.0.100","source":"abc123"}}
```

RFC 8785 JCS UTF-8 bytes → SHA-256 lowercase 64 hex. Object member order irrelevant, arrays ordered, names/identity/value significant. JSON null valid, missing required value invalid; reject duplicate properties, invalid Unicode, non-interoperable numeric values and integers outside ±(2^53−1); exact higher precision values encoded as strings. Provider identity/version, paths as such, attester, execution time, raw args and reporting data are not separate hashed fields. Providers must reflect context-dependent state in contributions. Ordinary executable contribution hashes exact stdout bytes (including newlines; lowercase SHA-256 string); stderr not input. Never log raw input values by default.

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

Composition (same record union, no stored constituent fingerprints):

```json
{
  "kind":"composite","version":1,
  "validation":"command:sha256:example",
  "fingerprint":"bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb",
  "parts":[{"validation":"vstest:example","target":"tests/Api.Tests.csproj","workingDirectory":".","attestationEnabled":true}]
}
```

Nonempty, complete, explicitly enabled/disabled parts; reject duplicate identities, invalid paths, cycles, unknown record kinds. Structural equivalence is order-independent canonical digest of complete descriptors (sort by stable identity, include target, directory, opt-out), independent of record selection ID. Recursive verification computes constituent fingerprints in portable contexts, never assumes producer child hashes; disabled means no lookup or input contribution for that part; all recursively evaluated verified plus admissibility policy required. A composition is structure, not proof.

Working domain surface (C# 15 union case names, simplified supporting types):

```csharp
public interface IInputProvider
{
    Task<FingerprintContribution> GetContributionAsync(Validation validation,
        ValidationContext context, CancellationToken cancellationToken);
}
public interface IValidationStore
{
    Task<IReadOnlyDictionary<ValidationFingerprint, ValidationLookup>> FindAsync(
        IReadOnlyCollection<ValidationFingerprint> fingerprints, CancellationToken cancellationToken);
    Task<StoreMutationResult> PutAsync(ValidationRecord record, StoreRevision observedRevision,
        CancellationToken cancellationToken);
    Task<StoreMutationResult> RemoveAsync(ValidationFingerprint fingerprint,
        StoreRevision observedRevision, CancellationToken cancellationToken);
}
public interface IValidationStoreSynchronization
{
    Task RefreshAsync(CancellationToken cancellationToken);
    Task PublishAsync(CancellationToken cancellationToken);
}
public interface INotaro
{
    Task<VerificationResult> VerifyAsync(Validation validation, ValidationContext context,
        CancellationToken cancellationToken);
    Task<ReportingResult> ReportAsync(VerificationResult verification, ExecutionResult execution,
        CancellationToken cancellationToken);
    Task<CompositionRegistrationResult> RegisterCompositionAsync(VerificationResult verification,
        ImmutableArray<ValidationPart> parts, CancellationToken cancellationToken);
}
```

Use records for value objects/provenance/validation/lookup; immutable required init properties for attestations. ValidationRecord union Attestation|CompositeValidation; VerificationResult retains validation, context, lookup (record or miss plus revision), outcome (AttestationFound|AttestationMissing|CompositeVerification with EvaluatedPart|DisabledPart). ExecutionResult Succeeded(data)|Failed; ReportingResult Attested|Invalidated|InputsChanged|Superseded (unchanged when applicable); CompositionRegistrationResult Registered|InputsChanged|Superseded|Unchanged. StoreMutationResult Applied|Superseded|Unchanged. Single-key FindAsync extension overload, not separate interface method. Return each distinct requested key, including misses; no cross-key atomic snapshot. Operational errors exceptions, never normal misses. Engine verifies and records, integration/executor performs work. Definitive fresh outcome only after consistency recheck; changed inputs mutate neither key. No evidence mutation for reuse, cancellation, process launch failure, disabled/partial/unproven work. Forced run still observes revision. No failed attestation; definitive failure with consistent inputs invalidates.

## 2. Store invariants and synchronization

Per-fingerprint envelope: serialize version, key, set E of unique events (UUIDv7, invalidation or composition-claim digest), optional currently eligible record with selection UUIDv7. A stored record implicitly observed E except own equivalent composition claims. Record survives merge iff all events newly visible from other side are equivalent claims of its own composition; a direct record tolerates none. Join unions E, rejects duplicate IDs with different payload, filters each candidate, then deterministic max ID of surviving equivalent kinds/structures (direct attestations may differ in provenance). No survivor means null record; keep all events. UUID order does not establish causality. No synthetic conflict IDs, predecessor graph, LWW for conflicting structures, or event deletion. Logical merge commutative/associative/idempotent is required (spike tested, not proved). Metadata persists even if a record is absent.

| Operation with captured observation | State/effect | Result |
| --- | --- | --- |
| Direct put | Current composition or any unseen event | Superseded, no change |
| Direct put | Otherwise | Applied if selected, otherwise Superseded; eligible record selected deterministically |
| Composition put | Same eligible structure current | Unchanged; no event or revision change |
| Composition put | Otherwise | Add unique claim even if candidate loses; Applied or Superseded |
| Remove | Any state incl missing/stale | Add unique invalidation; Applied |
| Retry same already stored event | Identical ID+payload | Unchanged |
| Import | Join | No fake execution |

A direct record cannot beat unseen claims even when already invalidated. Same-structure claim exception cannot clear unseen failures. Fresh consistent execution observing all events may restore evidence. Generate operation ID once across provider-internal retries; not a cross-call exactly-once API. A registration that was a no-op then rerun after changed structure may create a new claim. Unknown mutation outcome after external transport failure is error, never blindly retry. Token opaque to engine, binds fingerprint and store identity plus observed event IDs (or equivalent state). Empty observation on pristine miss. Reject malformed, foreign or unavailable observed event IDs, including on miss; resolve IDs against permanent event state. No retained historical token mapping. Tokens/events not serialized in portable reports. Remove cleanup of prior direct evidence re-reads current kind; racing conservative invalidation can cost fresh work, not create false positives. No retention/compaction or consumer history API.

### Local files

One sharded envelope per fingerprint (e.g. first two hex characters directory, complete digest filename), separate versioned metadata. Git store local data resides under Git common directory, partitioned by workspace/effective remote+branch identity; fallback filesystem data outside input scope with isolated namespace. Worktrees share same logical store, separate stores cannot leak evidence. Lock per key/shard, read latest state, apply join/mutation, flush temporary file, atomic replacement and durability semantics appropriate to advertised OS; never expose partial JSON. Interrupted updates recover without reviving or losing acknowledged invalidations. Corrupt/missing expected data is operational error, not silent empty state. No local branch commits, global CAS, transparent mutation batch, daemon or dirty tracking. Independent files need no global snapshot.

### Git transport

Default remote origin, configurable branch `notaro/store` under refs/heads (orphan, deterministic genesis/version descriptor, dedicated machine author/committer). Use Git CLI with isolated temporary index; no normal checkout/index/worktree/source ref writes. No network activity for ordinary run/verify. No configured remote: local operation remains useful, but explicit refresh/publish fail operationally (exit 2); this differs from a provider without optional sync capability, which reports notSupported. Preserve append-only accepted remote ref in store namespace, reject non-descendant/deleted/recreated previously accepted remote, malformed layout, incompatible version, ref prefix collision; no forced push, repair or bypass of remote security. Git author metadata is not evidence identity; signing deferred; protected/signed-commit-only branch failure is actionable. A distinct store branch ruleset should allow direct unsigned store updates while protecting against force push/deletion; never change source branch rules. A shallow source checkout can fetch only store ref and sufficient needed ancestry to establish accepted-tip continuity without deepening unrelated branches. No historical per-record/merge-base traversal.

Refresh: acquire/coordinate per-store sync, fetch/validate remote tip and descriptor, join per-key state durably under local lock, only then advance accepted tip. Interrupted refresh repeatable; monotonic event union. Detect remote corruption (including vanished permanent events/keys inconsistent with append-only state). Publish: refresh accepted snapshot, build candidate tree from it plus merged local envelopes, commit only changed snapshot; non-force fast-forward push `--no-verify`, bounded retry after remote advance by re-fetch/join/rebuild. Concurrency cannot lose local updates made after scan; they can await next publish. Advance accepted reference only once all remote state durably folded in. Serialize sync or equivalent CAS so bookkeeping never regresses; unrelated local writes remain concurrent. Optional Git hook can invoke explicit publish; no automatic install. Publish failure does not roll back local evidence. No implicit network, archival, automatic compaction or forced remote history rewrite.

## 3. Configuration and input material

Explicit --config wins; otherwise upward from working directory until root:true notaro.yaml or filesystem root, remembering Git root for defaults. Encounter invalid/nested file → error; no merging, downward discovery, multi-root/repo, cross-root composition. Explicit --root independently identifies checkout/root when config is external. All physical path handling uses resolved root for portable descriptors; declared config origin retained for provider process modes. Validate version:1, root:true, nonempty named inputs, one store, mandatory kind; explicit config entirely replaces presets. No profiles, selectors or implicit environment inputs; NOTARO_ reserved.

Defaults: Git repository scope actual tracked and non-ignored untracked content (not index or commit), plus OS and architecture; outside Git workspace filesystem contents plus same platform metadata. Honor repository .gitignore for untracked rather than global excludes/.git/info/exclude. Tracked ignored files still included. Canonical sorted root-relative paths, entry type/normalized executable mode when relevant, digest of actual bytes; no timestamp/staging status in identity. Tracked→untracked→staged→committed equivalent content yields same contribution. Include pathname/type/mode changes; reject uncertain/special entries (e.g. unsupported submodule, symlink, LFS/sparse materialization) rather than silently omit; no following external symlink. Filesystem walk deterministic with explicit exclusions, metadata/store outside fingerprinted content; reject unreadable/unsupported paths, case/normalization collisions instead of collapsing them. Exact input entry schema and path/platform golden vectors must be fixed and tested before implementation acceptance. Ignored build artifacts, arbitrary env/toolchain/settings are not comprehensively observed by default. Configure additional relevant values deliberately.

Example (illustrative setting names where schemas remain to be generated):

```yaml
version: 1
root: true
inputs:
  source:
    kind: git
  sdk:
    kind: executable
    settings:
      command: ["dotnet", "--version"]
  database:
    kind: plugin
    settings:
      command: ["deno", "run", "database.ts"]
store:
  kind: git
  settings:
    remote: origin
    branch: notaro/store
```

Workspace integration default optional; explicit CLI > matching alias > workspace > optional. Full composition reuse separate explicit workspace/alias opt-in (default off), not automatically implied by YAML or required integration; configure all relevant inputs including SDK/toolchain, platform, effective environment/build settings and topology. Cannot prove completeness of arbitrary environment. Generic commands can cache in zero config under cooperative assumptions.

## 4. Providers

Kinds Git/filesystem in both roles; executable input only, plugin and service either role. Independent input/store declaration types with opaque settings; no dynamic third-party .NET loading. settings.command argument vector, no implicit shell, inherited environment; settings.workingDirectory config (default), root, current (only executable and single-call input plugins); service and any store reject current. Runtime context is passed separately. Providers control credentials, errors not misses; no raw secrets logged. Concurrent calls allowed; implementation upholds same mutation algebra. No user timeout config; cancellation and bounded lifecycle mandatory.

Plugin reads one UTF-8 JSON request stdin, writes one strict JSON response stdout, stderr diagnostic; nonzero error, unknown required enum/op/version/missing required fields error, ignore additive optional response properties. Example contribution:
```json
{"version":1,"operation":"getContribution","validation":{"identity":"vstest:example","target":{"path":"tests/Api.Tests.csproj"}},"context":{"workingDirectory":"/workspace/repo"}}
{"version":1,"value":{"schema":"abc","data":"def"},"provenance":{"identity":"database","version":"1.0.0"}}
```
Target optional, explicit null contribution valid. Store (schematic):
```json
{"version":1,"operation":"find","fingerprints":["<a>","<b>"]}
{"version":1,"lookups":{"<a>":{"revision":"opaque-a","record":null},"<b>":{"revision":"opaque-b","record":{}}}}
{"version":1,"operation":"put","observedRevision":"opaque-b","record":{}}
{"version":1,"operation":"remove","fingerprint":"<a>","observedRevision":"opaque-a"}
{"version":1,"result":"unchanged"}
```
Empty record objects above are placeholders for full portable union, not valid actual payloads. Mutation responses applied|superseded|unchanged. Describe request version/operation describe; response version, role input|store, capabilities list (open; synchronization means both operations). Optional refresh/publish result completed|notSupported; latter no-op. No mandatory describe before optional invocation. Mandatory notSupported is error. Roles separate, no generic remote/auth protocol.

Service started lazily once per configured instance/invocation; concurrent startup shared. Notaro allocates unique private local IPC (prefer Unix-domain socket with validated actual platform/user permissions), passes transport-qualified descriptor via NOTARO_SERVICE_ENDPOINT; bounded startup/readiness and Describe role check. Stdin EOF lifetime signal, bounded shutdown/termination and endpoint cleanup even on cancellation/parent exit. Concurrent unary calls via persistent connection; diagnostics stdout/stderr. No TCP public endpoint, independent remote service or daemon in MVP. Adapter may mediate remote backend. gRPC version in package; opaque JSON bytes not protobuf numeric coercion. Unspecified/missing mandatory values invalid, explicit false required where optional boolean used. Optional sync UNIMPLEMENTED/NOT_SUPPORTED successful no-op; mandatory non-OK error. No blind retries after ambiguous mutation.

Working merged protobuf:
```protobuf
syntax = "proto3";

package notaro.provider.v1;

import "google/protobuf/timestamp.proto";

service ProviderDiscovery {
  rpc Describe (DescribeRequest) returns (DescribeResponse);
}

service InputProvider {
  rpc GetContribution (ContributionRequest) returns (ContributionResponse);
}

service ValidationStore {
  rpc Find (FindRequest) returns (FindResponse);
  rpc Put (PutRequest) returns (MutationResponse);
  rpc Remove (RemoveRequest) returns (MutationResponse);
}

service StoreSynchronization {
  rpc Refresh (RefreshRequest) returns (SynchronizationResponse);
  rpc Publish (PublishRequest) returns (SynchronizationResponse);
}

message DescribeRequest {}

enum ProviderRole {
  PROVIDER_ROLE_UNSPECIFIED = 0;
  PROVIDER_ROLE_INPUT = 1;
  PROVIDER_ROLE_STORE = 2;
}

message DescribeResponse {
  ProviderRole role = 1;
  repeated string capabilities = 2;
}

message Validation {
  string identity = 1;
  optional string target = 2;
}

message ValidationContext {
  string working_directory = 1;
}

message ContributionRequest {
  Validation validation = 1;
  ValidationContext context = 2;
}

message ContributionResponse {
  bytes value = 1;
  ProviderProvenance provenance = 2;
}

message ProviderProvenance {
  string identity = 1;
  string version = 2;
}

message Attestation {
  string validation = 1;
  string fingerprint = 2;
  string attester = 3;
  google.protobuf.Timestamp executed_at = 4;
  map<string, ProviderProvenance> providers = 5;
  optional bytes data = 6;
}

message FindRequest {
  repeated string fingerprints = 1;
}
message FindResponse {
  map<string, ValidationLookup> lookups = 1;
}
message ValidationLookup {
  string revision = 1;
  ValidationRecord record = 2;
}
message ValidationRecord {
  oneof record {
    Attestation attestation = 1;
    CompositeValidation composite = 2;
  }
}
message CompositeValidation {
  string validation = 1;
  string fingerprint = 2;
  repeated ValidationPart parts = 3;
}
message ValidationPart {
  string validation = 1;
  optional string target = 2;
  string working_directory = 3;
  optional bool attestation_enabled = 4;
}
message PutRequest {
  ValidationRecord record = 1;
  string observed_revision = 2;
}
message RemoveRequest {
  string fingerprint = 1;
  string observed_revision = 2;
}


enum MutationResult {
  MUTATION_RESULT_UNSPECIFIED = 0;
  MUTATION_RESULT_APPLIED = 1;
  MUTATION_RESULT_SUPERSEDED = 2;
  MUTATION_RESULT_UNCHANGED = 3;
}

message MutationResponse {
  MutationResult result = 1;
}

message RefreshRequest {}

message PublishRequest {}

enum SynchronizationResult {
  SYNCHRONIZATION_RESULT_UNSPECIFIED = 0;
  SYNCHRONIZATION_RESULT_COMPLETED = 1;
  SYNCHRONIZATION_RESULT_NOT_SUPPORTED = 2;
}

message SynchronizationResponse {
  SynchronizationResult result = 1;
}

```

## 5. CLI execution and native augmentation

Use OpenCLI as the formal definition. Verbs run/verify -- EXECUTABLE ARG..., refresh, publish, help/version. --config, --root, --format text|json, --quiet, --events-output as applicable; run --force, --preserve-exit-code; run/verify --alias and --integration optional|expected|required. Reject meaningless options; exact parsed argv after --, direct process invocation. Generic identity command:sha256:<lowercase 64 hex> over JCS {args:[...],directory:"."}. No raw argv persisted in identity/reports/events. Alias identity incorporates alias name plus canonical definition digest (command, directory, ordered optionalPrefixes semantics); exact automatic or explicit match, reject ambiguity, changed definition changes identity. An omitted directory is the declaring config directory; permitted ordered prefixes do not permit chained prefixes or extra arguments. Unchanged alias intentionally covers equivalent accepted invocations. Hash not encryption. Force via --force or NOTARO_FORCE=true; all reuse off, identity/opt-out unchanged. Force for artifacts; no automatic inference.

| Participation | run on miss/silence | generic evidence read/write |
| --- | --- | --- |
| optional | execute; silence allows generic reporting | yes, only if no observed native participation |
| expected | execute; silence warns | never |
| required | execute; silence operational error 2 | never |

Verify never launches process; expected/required generic hit is miss; admissible fully verified composition may short-circuit any policy only with explicit opt-in. Default run launches native to enable part-level reuse. Observed native participation prohibits fallback; old direct record replaced by eligible complete composition, otherwise invalidated conservatively. Complete parent registration needs authoritative full scope (inner test manifest is not outer script validation), successful outer exit and consistent inputs, regardless of successful leaves. Definitive outer failure invalidates parent, independent eligible successful leaves persist; cancelled/infra/nondefinitive no parent failure mutation. Disabled parts remain structural and block full verify; they still participate and report actual outcome, including when all parts opt out. Partial invocations never masquerade as full. Nested wrapper with active parent: safely reject/delegate with parent notified, no independent coordinator or generic fallback. Multiple actual occurrences require unique execution correlation even same validation identity; no conflating retries and real repeated runs.

### Integration and observation

Same root/config/input and identity rules wrapped and standalone. Platform identity distinguishes project root-relative path, TFM, configuration, platform/RID, toolchain and effective settings; include skip opt-in; unknown partial/filter/option semantics ineligible; project-natural working directory portable, same across entry modes. All relevant observations before first relevant compilation; root hook for solution, entry-project before BuildProject AND VSTest. Wrapped coordinator may share pre-launch snapshot only for identical provider/context/observation semantics; early declarations/capture for target-dependent providers or forgo evidence. Recheck before reuse/execution and after actual validation; changed inputs no mutations for that part; parent registration prohibited when relevant parent inputs change. Unsupported no-build reliably detected → bypass; no comprehensive detection claim. Standalone solution without root hook no evidence; standalone project with proven entry capture uses local runtime, no standalone composition/coordinator. Tests still execute normally. Transient restored edits and stale incremental outputs remain limits. No build provenance/forced rebuild/automatic dependency analysis.

SDK 10/11 VSTest and MTP SDK-style solution, solution-filter or explicit project conditioned on supported hooks. VSTest visible reuse console summary without MSBuild warning/error events, otherwise execute fresh. MTP SDK 11 requires complete unambiguous module plan, safe SDK-only aggregate zero-test exit 8 handling only for actual safe reuse, not general normalization; SDK10 differs. If plan/correlation/user exit policy unsafe run fresh. No fake tests, no test count invention. Fresh actual zero tests and skipped tests default ineligible (deliberate per-project skip opt-in affects identity/inputs); failed actual test invalidates even with skips. Persist actual passed/failed/skipped counts in integration data; reuse original counts. Build/restore failure not definitive failing leaf; aborted/unstarted/noTests don't mutate. Partial and disabled don't reuse or mutate. Project-native opt-out (working MSBuild property NotaroAttestationEnabled=false) is separate from force and workspace configuration. IDE/watch/direct executable/module glob/unhooked traversal unsupported absent evidence.

Wrapped coordinator private invocation-scoped local IPC announced with compatible version, resolved root, config, working directory, runtime argv, force and attester; no persistent argv. Launch single coordinator before child, no second engine on known incompatible/failed endpoint (execute fresh if safe, explicit CLI surfaces operational error). Standalone fail-open diagnostics do not affect platform exit/warnaserror. Authoritative root only Declare once, complete topology may initially omit descriptors; Begin fills, contradictions/undeclared participant disqualify. Distinct part occurrence IDs, idempotent same request; contradictory duplicate protocol error. One execution ID per Begin; Complete mandatory for begun work incl reuse, abort/noTests; reuse only confirmed. Drain accepted work bounded after process exit; successful child with outstanding Begin or detected independent protocol failure error 2; explained incomplete parts on failed child preserve actual failure rather than new error. Do not synthesize outcomes for missing/disabled parts.

Working unary v1 IPC (shared ValidationPart; version compatibility handshake/metadata and early input capture seam must be concretized and validated, not additional speculative public RPCs):
```protobuf
service InvocationCoordinator {
  rpc Declare(DeclareRequest) returns (DeclareResponse);
  rpc Begin(BeginRequest) returns (BeginResponse);
  rpc Complete(CompleteRequest) returns (CompleteResponse);
}
message DeclareRequest {
  optional bool complete = 1;
  repeated DeclaredPart parts = 2;
}
message DeclaredPart {
  string part_id = 1;
  ValidationPart part = 2; // existing shared portable descriptor; absent until known
}
message DeclareResponse {}
message BeginRequest {
  string part_id = 1;
  ValidationPart part = 2;
  optional bool partial = 3;
  optional bool reuse_allowed = 4;
}
message BeginResponse {
  string execution_id = 1;
  ExecutionDecision decision = 2;
  DecisionReason reason = 3;
}
enum ExecutionDecision {
  EXECUTION_DECISION_UNSPECIFIED = 0;
  EXECUTE = 1;
  REUSE = 2;
}
enum DecisionReason {
  DECISION_REASON_UNSPECIFIED = 0;
  VERIFIED = 1;
  NOT_VERIFIED = 2;
  FORCED = 3;
  ATTESTATION_DISABLED = 4;
  PARTIAL = 5;
  REUSE_NOT_SUPPORTED = 6;
}
message CompleteRequest {
  string execution_id = 1;
  ExecutionOutcome outcome = 2;
  optional bytes data_json = 3; // opaque UTF-8 JSON, optional stats
}
enum ExecutionOutcome {
  EXECUTION_OUTCOME_UNSPECIFIED = 0;
  SUCCEEDED = 1;
  FAILED = 2;
  REUSED = 3;
  ABORTED = 4;
  NO_TESTS = 5;
}
message CompleteResponse {
  EvidenceDisposition evidence = 1;
}
enum EvidenceDisposition {
  EVIDENCE_DISPOSITION_UNSPECIFIED = 0;
  NO_MUTATION = 1;
  ATTESTED = 2;
  INVALIDATED = 3;
  SUPERSEDED = 4;
  INPUTS_CHANGED = 5;
}

```
Begin requires explicit partial/reuse_allowed/attestation_enabled. Reason precedence disabled, partial, force, platform reuse unsupported, verification; reuse not supported still eligible fresh if provenance valid. No evidence reported as applied on unchanged/superseded; no blind mutation. Reused/aborted/no-tests no mutation. The implementation must provide explicit unchanged/not-eligible result mapping without pretending a new composition/attestation was created. Complete may report fresh outcome following reuse permission; integration owns platform decisions.

### Reports and events

One version:1 JSON report stdout, child stdout/stderr to stderr; text from same model, quiet only suppresses informational text. Fields operation, invocationId, outcome, exitCode, optional childExitCode, durationMs, integration {policy,participation}, optional validation tree and diagnostics. Node identity, root-relative workingDirectory/target, optional fingerprint, verification verified|missing|disabled|notEvaluated|error, execution notStarted|reused|succeeded|failed|aborted|noTests|incomplete, evidence unchanged|created|invalidated|superseded|inputsChanged|notEligible|notAttempted|error, optional composition status registered|unchanged|superseded|inputsChanged|incomplete|notAttempted|error, parts, optional original attestation/data. Deterministic order identity/target then occurrence ID; UTC timestamps, nonnegative duration. Diagnostics stable code/severity/message/optional partId. No revision, endpoint, raw inputs/args or env secrets. Verify no child exit/execution or mutation; sync reports completed|notSupported|error. 0 success, 1 failure/miss, 2 operational error, 3 inputs changed if no higher-priority error or definitive execution failure. Preserve actual childExitCode separately; --preserve-exit-code maps actual child failure, never masks operational error. Superseded/unchanged not execution failure; standalone preserves platform outcome. Explicit failure to persist after successful child remains Notaro error.

Optional --events-output NDJSON Hooksmith EventDocument type,timestamp,source{kind:notaro,id:invocationId}, subject (validation identity/non-secret store id), metadata{version:1,invocationId,sequence}, data (same machine outcomes, no secrets/argv/revision). Catalog validation.verified, validation.executed, validation.reused, attestation.created, attestation.invalidated, composition.recorded, store.refreshed, store.published, invocation.completed. Emit applied mutations only, no fake execution/reuse on permission or sync on notSupported. Sequence local causal order (verified before execute/reuse, result before mutation, completed last); no global order/durable delivery. Destination init failure code 2 before execution; later delivery failure warns not changing exit; standalone no wrapper event stream. No Hooksmith runtime dependency.

## 6. Trust, architecture, distribution

Core technology-independent; runtime configuration/providers; shared protocol schemas; CLI host/report/events; shared MSBuild wiring and separate VSTest/MTP NuGet packages plus root hook SDK. .NET 11/C#15 development, compatible shared .NET10 assemblies or multitarget where needed, validated SDK10/11 hosts. One main solution, dependency flow toward core. Release self-contained executable and first-party packages versioned together, GitHub assets/checksums, supported OS/architecture tested; no compulsory AOT or .NET tool. Dev Container Feature pins/checksums release CLI and adds PATH, optional GitHub setup Action same assets, no implicit credentials/tests/config/hooks/publication. Local reference plugin/service fixtures, no mandatory external cloud account; S3 reference later separate.

Cooperative store trust only. Trusted CI recipe: checkout source subject; use trusted base-branch config/providers and explicit --config/--root; restrict untrusted code to read-only store, do not expose publish credentials to untrusted jobs; verify with appropriate opt-in/required policy or force on trusted tasks. A trusted job executing untrusted code remains unsafe for publishing merely because config is trusted. Explicit publish on failure when trusted/not cancelled to propagate invalidations, no run --publish; never grant untrusted write access to achieve it. Full CI after merge mitigates but does not prevent bad PR acceptance. Signed commits not proof. More detailed decision history: [provider closure](https://github.com/Kralizek/notaro/issues/2#issuecomment-8236110866), [CLI closure](https://github.com/Kralizek/notaro/issues/2#issuecomment-8250115328), [platform findings](https://github.com/Kralizek/notaro/issues/2#issuecomment-8249075769), [MVP scope](https://github.com/Kralizek/notaro/issues/2#issuecomment-8250227121), [review dispositions](https://github.com/Kralizek/notaro/issues/2#issuecomment-8251076286), [final reconciliation](https://github.com/Kralizek/notaro/issues/2#issuecomment-8251700168). These are historical references; the latter review overrides stale snapshots.
