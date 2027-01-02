# Acceptance — Trust, distribution and performance

Scenarios of the domains `trust`, `distribution`, `performance` and `trial`. Apply the shared [test method and release gates](../acceptance.md). These are required product scenarios, not tests already passed. Trust and distribution are functional release acceptance. Performance runs independently in the manual Performance workflow, and the trial is a separate experiment.

| Scenario | Setup/action | Required observation |
| --- | --- | --- |
| `cooperative-trust` | Isolated fixture constructs fabricated successful evidence/structure with write access, attester claim differs from author | Demonstrate cooperative trust limitation, no authentication claim. Trusted configuration/root/provider recipe (same fingerprint and alias identity as developer when relevant inputs identical; root-mode SDK and explicit platform), least-privilege read-only untrusted job; validate actual permissions in controlled environment. |
| `executable-distribution` | Self-contained release install on each advertised OS/arch, no .NET11 preinstalled for generic CLI; .NET10/11 host integration | Pinned artifact checksum verified, CLI usable, native loads without unsupported language/runtime dependency. Unsupported install fails clearly; don't advertise untested platforms. |
| `installation-and-tooling` | .NET tool from the release packages with a tool manifest and with a folder, SDK 10/11, VSTest/MTP; Dev Container Feature pinned install, required version; optional setup Action if delivered, wrong checksum/version/arch; verify PATH | Same release binary, arguments and evidence as the executable for the tool of a repository; no hidden config/hooks/credentials/validation/publication; installer smoke tests. Local reference plugin/service work without cloud account. |
| `execution-overhead` | Baseline command vs cold miss, warm command hit, native all/mixed/none reusable, force, no-build unsupported | Identical validation outcome and intended artifact semantics; record actual work skipped, build/test times, wall/CPU/runner time, provider/hash/lookup overhead, reuse reporting. No claimed savings from fabricated tests. Every route is measured; showing elsewhere that it is correct is no measurement. |
| `store-performance` | 35k entries first/incremental refresh/publish, unchanged, contention (8/16/32 writers), repeated invalidations | Record latency distribution, failures, metadata/transfer/disk and CPU, hardware/SDK/project size/repetitions, no new correctness regressions. Compare against spike as context, not a strict timing threshold. |
| `real-repository-trial` | Separately authorized Xilo trial, outside the harness. Completed for 0.1.0-rc.1 in [#34](https://github.com/Kralizek/notaro/issues/34) and [#35](https://github.com/Kralizek/notaro/issues/35), and [repeated for 1.0.0-alpha.1](https://github.com/Kralizek/notaro/issues/34#issuecomment-8291960668) | Actual compute/cost comparison with confidence/limitations; do not mutate Xilo or claim savings as this specification's completion. |

## Normative design

- [Trust and certifying CI](../design/trust.md)
- [Architecture and distribution](../design/distribution.md)
- [Local filesystem storage](../design/local-store.md)
- [Native .NET integrations](../design/native-integrations.md)
