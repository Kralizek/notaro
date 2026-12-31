# Acceptance — Native integration matrix

Scenarios E01–E10. Apply the shared [test method and release gates](../acceptance.md). These are required product scenarios, not tests already passed.

At minimum SDK 10 and 11 supported versions, VSTest with representative MSTest/xUnit and MTP; fixture explicit project, solution, solution filter, single/multi-TFM, parallel/serial build, SDK default server mode, wrapped/standalone (where supported). Track actual compilation/test markers and counts, not runner summary alone. Record unsupported entry points as such. Regression fixtures [#4](https://github.com/Kralizek/notaro/issues/4), [PR #5](https://github.com/Kralizek/notaro/pull/5) and [PR #6](https://github.com/Kralizek/notaro/pull/6) are evidence, not automatically passing product tests.

| ID | Setup/action | Required observation |
| --- | --- | --- |
| E01 | Cold all execute, warm project reuse, mixed hit/miss, all opted out, force, wrapped-to-standalone cross-use | Same per-project/TFM/effective identity and root; actual tests skipped only when safe; independent leaf outcomes, opt-out reported and no false full verification; original test counts on reuse. |
| E02 | Two projects sharing Lib; edit source immediately after Lib compiles; compare late per-project hook with root/earliest capture; multi-target outer build; MSTest builds before VSTest hook | Late capture control would falsely attest; correct capture prevents evidence for mismatched compiled inputs, including MTP ComputeRunArguments and earlier compiled dependencies. Both BuildProject and VSTest ordering covered. Preserve test outcome and flag changed/ineligible evidence. |
| E03 | Context-dependent input available only after Begin, and shared context-independent inputs | Share capture only with identical semantics; late unknown provider/descriptor disables evidence, no pretending pre-launch repo digest covers all providers; rechecks actually evaluate current values. |
| E04 | Native solution without root hook; single explicit project hook; wrapped solution without authoritative manifest | No standalone solution evidence if pre-build entry unproven; explicit project with early proven capture eligible; no parent registration without complete authoritative scope, independent leaves only if capture proven. Native still runs. |
| E05 | --no-build, detectable VSTestNoBuild/MTP route, unproven provenance; source edited/restored and stale incremental artifact limitation | Detectable no-build bypasses consumption/creation; uncertain route conservative fresh tests/no evidence; document no comprehensive detection or A→B→A/stale artifact guarantee; no full-rebuild mandate. |
| E06 | Actual skipped tests (incl environment-dependent MTP), zero tests, failed+skipped, deliberate per-project skip opt-in then disabled | Default skipped and zero test no positive evidence; opt-in permits nonzero successful run and segregates identity/inputs; definitive failing test invalidates regardless skips; actual counts and exit preserved. |
| E07 | VSTest warm reusable project with warnaserror; MTP SDK11 full-plan all reused, mixed modules, unsafe/partial plan, custom exit policy; SDK10 | Visible reuse without warning/error events; SDK-specific safe exit 8 handling only for actual safe plan, no broad suppression/fake tests; unsafe plan executes fresh. Actual nonzero failing test not masked. |
| E08 | Build/restore fail, pending Begin, unexpected worker exit, version skew (compatible vs unsupported), cancellation and endpoint permissions | True outcome preserved standalone; no orphan processes/second engine; known incompatible integration not silent generic fallback; explicit CLI operational diagnostics, bounded drain, no fake completion/invalidation. |
| E09 | Identity variants project/TFM/config/platform/RID/toolchain/effective options, root/cwd across wrapped and native, test filter | Different material validations distinct; same logical eligible validation portable; unsupported/partial/filter routes fail closed for evidence. |
| E10 | Complete manifest topology unknown then descriptors filled, missing/uninstrumented/disabled, repeated genuine inner invocations and contradictions | One authoritative root declaration, flat native manifest, idempotent same request; unknown scope cannot certify parent, disabled preserved, no generic fallback. |

## Normative design

- [Native .NET integrations](../design/native-integrations.md)
- [Native invocation coordinator protocol](../design/invocation-protocol.md)
- [Command line and execution policy](../design/cli.md)
