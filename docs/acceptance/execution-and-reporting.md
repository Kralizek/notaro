# Acceptance — Execution, composition and reporting

Scenarios B01–B13. Apply the shared [test method and release gates](../acceptance.md). These are required product scenarios, not tests already passed.

Use a generic command that writes a marker then exits a controlled status; compare distinct actual markers, elapsed observations, child exit, root/part evidence before/after. Test with text and JSON unless specific to events.

| ID | Setup/action | Required observation |
| --- | --- | --- |
| B01 | Cold verify, cold run success, warm run and verify same inputs | Verify miss exit 1 no process; run executes once creates evidence; warm run/verify zero with same original provenance and no new actual execution. |
| B02 | Forced execution with/without hit; changed fingerprint; real definite failure then later success | Force executes all eligible work, observes prior revisions; failed result invalidates same key without failed attestation; future verify miss until eligible fresh success. Changed inputs code 3 absent higher precedence, no mutation on either key. |
| B03 | Start failure, cancellation, signal, nondefinitive/aborted and store/provider error; child success plus persistence failure | No misleading evidence; explicit CLI operational error 2 independent of child success, standalone platform outcome unchanged; child failure code 1 or preserved actual code, operational failure higher priority, separate childExitCode. |
| B04 | Build failure before tests and incomplete Begin on failed child, unexplained outstanding Begin on successful child, actual protocol corruption | Explained aborts/no tests no leaf mutation; child failure preserved, successful child outstanding or separate protocol/report error 2. Definitive enclosing failure invalidates parent; no invented failure for never run parts. |
| B05 | Parent with two distinct completed projects, one reused/one fresh, all pass, complete manifest, unchanged inputs; compare root opt-in off/on | Both eligible leaf records independently verified; parent structural only. Off: verify miss for full composition and run launches; on with suitable inputs: run may skip and verify checks leaves, no child execution. |
| B06 | Disabled, uninstrumented, partial, missing descriptor, duplicate/escaping paths, cyclic external composite, nested recursive composition | Explicit disabled no provider/store calls and prevents full verification. Unknown topology, partial or malformed structure not certifiable; recursive traversal rejects cycles, recomputes child fingerprints using portable context. |
| B07 | Inner tests pass but outer script/coverage target fails; stale direct record exists, then native incomplete participation | Root invalidated on definitive outer failure; consistent successful leaves remain; native participation never leaves direct generic fallback valid. Re-read cleanup race may conservatively invalidate newer composition but not false evidence. |
| B08 | Optional/expected/required policy across prior generic hit, composition hit, no participants, observed incomplete, incompatible IPC | Optional silent generic allowed; expected/required generic read/write forbidden; expected silence warns, required error 2; verify never launches; no known integration failure fallback or second engine. Opt-in verified complete composition may skip any policy. Explicit > alias > workspace > optional. |
| B09 | Generic identity golden exact argv/root directory, aliases exact/optional prefix match, ambiguity, same definition vs changed command/directory/prefix | Hash canonical object, unchanged definition stable, changed definition digest changes identity; no args/executable resolution normalization or raw argv in persisted records/events. Mismatching explicit alias error. |
| B10 | Nested wrapper in script, ignored failure, two genuine dotnet test invocations with same stable part identity, duplicate Retry Begin/Complete with contradiction | No generic bypass or false authoritative outer manifest; distinct execution correlation; duplicate idempotent including inflight, conflicting duplicate operational/protocol error; genuine subsequent failure invalidates prior success. |
| B11 | Forced run needing outputs; warm skip, platform forbids reuse despite evidence | Force fresh, actual artifact creation only after execution; skip not artifact cache; reuse_allowed=false still permits safe fresh evidence and reason not forced. |
| B12 | JSON child prints arbitrary stdout/stderr, quiet, deterministic order parallel parts, help/version, invalid arguments | Exactly one parseable report (where feasible); child redirected, separate dispositions and actual child status, UTC/elapsed/diagnostic stable fields, no raw contribution/argv/revision/IPC paths; text reflects same truth. |
| B13 | Hooksmith file/pipe stream fresh/miss/reuse/failure/superseded/unchanged/sync; initialize destination failure and later broken delivery | Valid EventDocument/NDJSON and sequence, completion last, no executed for reused, no applied event for unchanged or superseded; init failure 2 before launch, later delivery warning with same outcome. No standalone wrapper stream. |

## Normative design

- [Command line and execution policy](../design/cli.md)
- [Portable validation records](../design/records.md)
- [Machine-readable results and exit status](../design/reports.md)
- [Hooksmith event stream](../design/events.md)
- [Native invocation coordinator protocol](../design/invocation-protocol.md)
