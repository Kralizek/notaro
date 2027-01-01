# Measuring the impact of adopting Notaro

Measure in the user's own repository: the one that may adopt Notaro, with its own commits and its own commands. Results from a sample project or another repository do not answer the question. Replay its history in a disposable clone, with and without Notaro, and compare. The result answers three questions, in this order:

1. **Is it correct?** Does every reused success match what the command really does?
2. **Does it hit?** How often is the same content validated again?
3. **Does it pay?** How much time does a hit save, and what does a miss cost?

Tell the user first what you will run and how long it takes. The steps below change nothing in their checkout, their remote or shared systems.

## 1. Estimate first

By default the whole repository is the input. A new commit therefore never hits, even if it only changes documentation. Hits come from **identical content**: repeated runs, a return to an earlier state, another commit with the same files, a merge that equals its tested pull request.

Read the history of the CI system, without changing anything:

- how many runs validated a Git tree (`git rev-parse 'COMMIT^{tree}'`) that a successful run had validated before;
- how long the build, the tests and the other checks take.

This is an opportunity, not a saving: the commands must also be the same, and the evidence must be [shared](ci.md). If content hardly ever repeats and nobody repeats commands locally, say so and ask whether the replay is still wanted.

## 2. Prepare

- **Clone:** independent, not a worktree: `git clone --no-hardlinks`. Remove its remote, and never run `notaro publish`. Its evidence store starts empty.
- **Line endings:** compare `git ls-files --eol` with CI. A global `core.autocrlf` can break format checks and changes every fingerprint. Set it in the clone command: `git clone -c core.autocrlf=...`.
- **Commands:** the existing ones, unchanged. Leave out everything that deploys, migrates or writes to a shared system.
- **Environment:** start commands with a minimal environment without tokens and cloud credentials, but with the variables that CI sets, such as `CI=true`. Use the same one for both sides. If tests read such a variable, a developer's machine without it is a second case to measure. Record the versions of Notaro, SDK and tools, and the digests of container images.
- **Missing tools:** run every command once directly and look for skipped tests. Tests that skip here may run, or fail, in CI.
- **Old commits:** some fail today for reasons that have nothing to do with them, for example new security advisories. Turn such a check off on **both** sides and report it. It is also a finding: the result depends on something that is not an input.

**Sample:** 10 to 20 commits, chosen by a rule such as every ninth, not by expected hits. Add what the rule missed: a change of documentation only, of dependencies, of tests. Keep commits that fail.

## 3. Try to get a false success

Do this before the long replay: a replay in order does not find these cases, and one of them can settle the question for a command. Try each one that applies, in a new clone with an empty store. Always compare with the direct command in a control clone: its exit code, and the passed, failed and skipped tests per project.

- **Outputs of a skipped command.** Take a commit A whose tests fail and a later B that fixes them. Without such a pair, take two commits with different tests. Run only the build with Notaro on A, then on B, and return to A: the build is reused, but the outputs are those of B. A `notaro run -- dotnet test --no-build` now tests B and records evidence for A. This shows only if A has no evidence for its tests yet. The same can happen with every pair of commands of which one reads what the other wrote.
- **No outputs at all.** In a checkout without build outputs, as in CI with shared evidence, the build is reused and `--no-build` fails. This false failure also removes evidence of a good commit.
- **Environment and skipped tests.** Look for variables and installed tools that the tests read. Run with Notaro in one situation, then in the other, and compare. Without the packages, a command with skipped tests that exits with 0 counts as a success.
- **Ignored files.** They are not inputs. Change or delete one that the command reads, for example below `obj/`.
- **A real failure.** It must never be reused, and with the packages the projects that passed must keep their evidence.

A possible false success comes first in the report, whatever the savings are. Name the remedy and try it: declare the [input](configuration.md#inputs), use the packages, wrap build and tests as one command, or do not use Notaro for that command.

## 4. Replay with `notaro run`

Use two clones: one through Notaro, one directly as the control. For each commit, oldest first, check it out in both, restore dependencies, then:

| Step | Expected |
| --- | --- |
| Control: run the command directly | The truth for this commit |
| `notaro verify` | Exit code 1, nothing starts |
| `notaro run` | Starts; `childExitCode` agrees with the control |
| `notaro verify` | 0 after a success, 1 after a failure |
| `notaro run` again | A success is `reused` and nothing starts; a failure runs again |

At the end, return to some earlier commits, and create an empty commit on one (`git commit --allow-empty`). Both should be verified.

**Do not trust Notaro's report alone.** Prove that a command started or did not: put small scripts named like the tools first in `PATH`, which write a line to a file outside the clone and then `exec` the real tool. Log the arguments as well: programs of `executable` inputs are found through the same `PATH` and also start for a reused command.

## 5. Replay with the .NET packages

Only for `dotnet test`. Use another clone with an empty store.

1. On the oldest commit of the sample, make one commit that only adds the packages and the solution hook ([set up](dotnet.md#set-up)). With central package management, put the version in an `ItemGroup` of its own: beside other versions, later updates conflict.
2. Rebase the later commits on it, locally. Keep a list of original and new commits, and check with `git diff ORIGINAL NEW` that every pair differs only by the instrumentation.
3. For each commit, run plain `dotnet test` twice, then `notaro run --integration required --format json -- dotnet test`. On some commits, start with `notaro run`, so that it also meets new content. Do not use `--no-build`: it never gives evidence here. If CI uses it, adopting the packages changes that command; say so in the recommendation, and use the new command for the control too.
4. Compare the passed, failed and skipped tests **per project** with the control. Count hits in `validation.parts[]`: the command itself starts, so its own `execution` is `succeeded` even if every project was reused. Reused projects print no counts; the report has the original ones in `attestation.data` of the part. On a few commits, watch the `testhost` processes to see which projects really ran.
5. Produce a mixed run: with a new fingerprint, test one project, then the solution. An untracked file that is not ignored gives a new fingerprint without touching the code.
6. Return to earlier commits here as well.

A project that runs every time is usually `notEligible`, most often because of [skipped tests](dotnet.md#never-evidence). Give the reason in the report. If it is the slowest project, reusing the others may save nothing, because projects run at the same time.

## 6. Measure time

Only now, on one representative commit. The replay itself is no measurement if anything ran in parallel.

- Nothing else may run on the machine. Repeat each case at least three times, alternate the order, and give the median and the range.
- Compare equal states: an incremental build with an incremental build, and a clean one with a clean one. Developers usually have the first, CI the second. Restore dependencies before.
- Measure the direct command, a miss (`run --force`, or `NOTARO_FORCE=true dotnet test`), a hit, and `verify`. With the packages, also a mixed run, and the build alone with and without them.
- A hit with the packages still builds. A hit without them does not, but also leaves no outputs. Do not compare the two as if they did the same.
- If the direct command is faster than `notaro verify`, one run is enough: it cannot gain.
- CPU time does not include containers and may miss compiler servers.

## 7. Report

State what was run, then give correctness, hits and time separately:

- agreement with the control, as "N of M", and every false success or failure;
- hits per situation: first visit, repeat, return, same content in another commit;
- median and range for each command: direct, miss, hit;
- what was skipped, changed or not tested, including differences from CI;
- a recommendation **per command**.

| Observation | Recommendation |
| --- | --- |
| Slow, complete in itself, content repeats | Use it |
| Faster than a hit | Leave it out: even a hit costs more |
| `dotnet test` of a solution | Prefer the packages |
| Correct, but the slowest project is never eligible | No gain yet. Name what has to change first |
| One command needs the outputs of another | Wrap them as one, or do not use Notaro for them |
| Depends on something that is not an input | Declare it first, then measure again |
| Hits only if fewer files counted | A separate experiment. First find what the tests read outside their own folder |

Never multiply one measured hit by all CI runs. Results of one repository and one machine do not hold for others. Commit IDs, paths, test names and logs of a private repository stay with the user; publish only aggregates, and only if asked.

Afterwards, keep the scripts, raw results and commit list where the user wants them, then delete the clones, packages and images that you created.
