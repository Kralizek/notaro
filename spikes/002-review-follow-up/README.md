# Follow-up to the design review (#2, D5/S1/S2/D8)

Throwaway evidence for a design discussion. Nothing here is product code or a proposed implementation.

| File | Question | Command | Time |
| --- | --- | --- | --- |
| `model.py` | Which per-fingerprint state never revives disproved evidence, whatever the merge order? | `python3 model.py` | 25 s |
| `stores.py` | Git as the local store, or one local file per fingerprint with Git as transport? | `python3 stores.py contention`, `crash` or `scale --n 35000` | 20–25 s each |
| `prebuild.py` | Where can sources be fingerprinted before `dotnet test` compiles anything? | `python3 prebuild.py [--without-buildproject]` | 30 s |

Requirements: Python 3.11, Git; `prebuild.py` also needs .NET SDKs 10.0.405 and 11.0.100 and NuGet access.
Results below are from one Linux container with 4 cores. Windows and macOS were not tested.

## State model

The proposed state is `(events, record)`. An event has a unique ID and is an invalidation or the claim of one composition.
A record is kept only while it has observed every event, except claims of its own structure. Merging takes the union of the
events and drops records that are no longer eligible.

The oracle evaluates the agreed rules on the operations each clone has received and never looks at a design's state. It
includes stale writers, repeated operations, random revision order (clock skew), 2–4 clones, criss-cross and repeated merges.

100,000 random histories, number that failed:

| Design | Wrongly valid | Wrongly missing | Verdict depends on merge order |
| --- | ---: | ---: | ---: |
| `previous` graph (recorded in #2) | 1,868 | 557 | 608 |
| Invalidation set, conflict ID from revisions | 3,538 | 248 | 360 |
| Invalidation set, conflict ID from structures | 3,552 | 245 | 358 |
| Invalidation set, conflict ID from structures and epoch | 3,547 | 244 | 356 |
| Event set, claim identified by structure only | 1,277 | 0 | 0 |
| **Event set, unique claim ID (proposed)** | **0** | **0** | **0** |

The proposed design also has no failure in all 42,668 histories of up to four steps on two clones. This is testing, not a proof.

Assumptions that affect the counts:

- A direct attestation is blocked by any composition claim it did not observe, even if that composition was itself
  invalidated. Many "wrongly valid" results of the three conflict-ID designs depend on this conservative reading; their
  merge-order failures do not.
- Registering the current structure again changes nothing. If that same registration is replayed after another structure has
  taken over, it counts as a new claim. The cost is an extra run, never a wrongly valid record.

## Local store

Contention, five repetitions, attempts exhausted out of all writes and median time. `GitRef` commits every write and retries
a compare-and-swap five times. `Files` uses a lock, an atomic rename and `fsync`.

| Writers | Fingerprints | GitRef | Files |
| ---: | --- | --- | --- |
| 8 | different | 1/40, 102 ms | 0/40, 2 ms |
| 16 | different | 16/80, 197 ms | 0/80, 3 ms |
| 32 | different | 84/160, 444 ms | 0/160, 4 ms |
| 8 | same | 0/40, 105 ms | 0/40, 7 ms |
| 16 | same | 17/80, 233 ms | 0/80, 12 ms |
| 32 | same | 87/160, 475 ms | 0/160, 20 ms |

`GitRef` starts Git processes; a library would be faster but would still serialise every write on one ref.

Crash test: four writers and three synchronisers in two clones of one remote, killed at random with SIGKILL. Two seeds,
118 kills, 5,900 acknowledged operations: no acknowledged invalidation was lost, and both clones and the remote ended
identical. Power loss was not simulated.

35,000 records without dirty tracking: publish with nothing new 0.9 s, with one new record 1.1 s, refresh with nothing new
1.9 s, first publish 5.5 s, first refresh of an empty clone 10.7 s.

## Capture before the build

Two test projects share `Lib`. A target edits `Lib/U.cs` right after `Lib` has compiled, so the tests run old code while the
working tree holds new code. The result is false evidence if the capture already sees the new code.

32 project runs over both SDKs, VSTest (MSTest and xUnit) and MTP, solution and single project, with the SDK's default
MSBuild server setting:

| Capture point | False evidence |
| --- | ---: |
| Per project: before its own build on VSTest, at `ComputeRunArguments` on MTP | 16 of 32 |
| First hook of the invocation: root hook for a solution, entry project otherwise | 0 of 32 |

- Per-project capture fails for every MTP run. On VSTest it fails when an earlier project already built `Lib`, and for
  projects with `TargetFrameworks`, whose outer build compiles first.
- The entry-project hook must run before `BuildProject` as well as `VSTest`. MSTest's `Microsoft.Testing.Platform.MSBuild`
  package builds in its own `BeforeTargets="VSTest"` target, so a hook on `VSTest` alone was too late
  (`--without-buildproject` shows this).
- Not covered: a file edited and restored during the build, or an incremental build that wrongly considers its output current.
