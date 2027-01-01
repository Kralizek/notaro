# Measuring the impact of adopting Notaro

Measure in the user's own repository: the one that may adopt Notaro, with its own commits and its own commands. Results from a sample project or another repository do not answer the question. Use its real history in disposable clones, with and without Notaro, and compare.

The main benefit to look for is the **handoff**: a developer or an agent validates a change locally, pushes it, and CI accepts that run instead of repeating it. Reuse depends on the content, never on the commit: between two commits with different content there is nothing to save, and between two with the same content there is. The result answers three questions, in this order:

1. **Is it correct?** Does every reused success match what the command really does?
2. **Does it hit?** How often does CI, or anybody else, validate content that was already validated?
3. **Does it pay?** How much time does a hit save, and what does a miss cost?

Tell the user first what you will run and how long it takes. The steps below change nothing in their checkout, their remote or shared systems.

## 1. Estimate first

Evidence belongs to the **inputs**, not to a commit. A new commit with identical inputs reuses it: after an amended message, a rebase or squash that leaves the same files, an empty commit, or a merge that equals its branch. A commit that changes an input misses. By default every file of the repository is an input, so a change of documentation alone already misses.

Look for identical content that is validated more than once: a local run before the push and the CI run after it, a pull request and its merge, a repeated run, a return to an earlier state.

Read the history of the CI system, without changing anything:

- **Pushes:** how many CI runs follow a push? Each one is a candidate if its author ran the checks before. The history of CI does not show that: ask the user what developers and agents run locally, and on which system.
- **Pull requests:** CI often tests the merge with the target branch. It has the files of the developer only if the target has not moved since. Count how often the tree of the merge (`git rev-parse 'COMMIT^{tree}'`) equals that of the branch.
- **Repeats inside CI:** how many runs validated a tree that a successful run had validated before?
- **Time:** how long do the build, the tests and the other checks take?

These are opportunities, not savings. If nobody validates locally and CI hardly ever repeats content, say so and ask whether to continue.

## 2. Prepare

- **Clone:** independent, not a worktree: `git clone --no-hardlinks`. Remove its remote, so that nothing can reach the real one. Its evidence store starts empty. Run `notaro publish` only in section 4, where the remote is a local folder.
- **Line endings:** compare `git ls-files --eol` with CI. A global `core.autocrlf` can break format checks and changes every fingerprint. Set it in the clone command: `git clone -c core.autocrlf=...`.
- **Commands:** the existing ones, unchanged. Leave out everything that deploys, migrates or writes to a shared system.
- **Environment:** start commands with a minimal environment without tokens and cloud credentials, but with the variables that CI sets, such as `CI=true`. Use the same one for both sides. If tests read such a variable, a developer's machine without it is a second case to measure. Record the versions of Notaro, SDK and tools, and the digests of container images.
- **Missing tools:** run every command once directly and look for skipped tests. Tests that skip here may run, or fail, in CI.
- **Old commits:** some fail today for reasons that have nothing to do with them, for example new security advisories. For this experiment only, turn such a check off on **both** sides, for example with `NuGetAudit=false`, and report it. Never recommend that setting for real use: see [changing external data](#changing-external-data). It is also a finding: the result depends on something that is not an input.

**Sample:** about 10 commits, chosen by a rule such as every ninth, not by expected hits. Add what the rule missed: a change of documentation only, of dependencies, of tests. Keep commits that fail.

## 3. Try to get a false success

Do this before the long replay: a replay in order does not find these cases, and one of them can settle the question for a command. Try each one that applies, in a new clone with an empty store. Always compare with the direct command in a control clone: its exit code, and the passed, failed and skipped tests per project.

- **Outputs of a skipped command.** Take a commit A whose tests fail and a later B that fixes them. Without such a pair, take two commits with different tests. Run only the build with Notaro on A, then on B, and return to A: the build is reused, but the outputs are those of B. A `notaro run -- dotnet test --no-build` now tests B and records evidence for A. This shows only if A has no evidence for its tests yet. The same can happen with every pair of commands of which one reads what the other wrote.
- **No outputs at all.** In a checkout without build outputs, as in CI with shared evidence, the build is reused and `--no-build` fails. This false failure also removes evidence of a good commit.
- **Environment and skipped tests.** Look for variables and installed tools that the tests read. Run with Notaro in one situation, then in the other, and compare. Without the packages, a command with skipped tests that exits with 0 counts as a success.
- **Ignored files.** They are not inputs. Change or delete one that the command reads, for example below `obj/`.
- **A real failure.** It must never be reused, and with the packages the projects that passed must keep their evidence.

A possible false success comes first in the report, whatever the savings are. Name the remedy and try it: declare the [input](configuration.md#inputs), use the packages, wrap build and tests as one command, or do not use Notaro for that command.

### Changing external data

Evidence says nothing about data that changes outside the repository, such as security advisories: the same files can pass today and fail tomorrow. Find the command that **fails** on them, because that one must not be skipped. With NuGet it is often not the restore: `dotnet restore` reports an advisory as a warning and exits with 0, and only a later `dotnet build -warnaserror` fails. If that build is reused, nobody notices.

The recommendation for real use is a separate step that every CI run executes **without Notaro**, before the reusable command, and that fails by itself according to the user's policy:

```sh
dotnet restore -warnaserror      # Never wrapped. Here every restore warning fails, also advisories
notaro run -- dotnet test
```

Keep auditing enabled there. Do not rely on the restore inside a command that may be skipped. The step does not guarantee that the advisories are complete or up to date. The same holds for other scanners that use remote data. Check it: with evidence for the tests present, the step must still run and its failure must fail the job.

## 4. Rehearse the handoff

This is the most important measurement. Play both roles with a remote in a local folder (`git clone --bare`): one clone is the developer, and a **new clone for every CI run** is the runner. For .NET tests, first add the packages as in [section 6](#6-replay-with-the-net-packages).

1. Developer: on a branch, apply the changes of a real commit, and run the checks **as developers of this repository run them**, before committing.
2. Developer: commit, `git push`, `notaro publish`.
3. CI: make a new clone as the workflow does, restore and audit without Notaro, run `notaro refresh`, then the commands **as the workflow runs them**, with its variables.
4. CI again, without `notaro refresh`. This is the time that a hit saves; include `refresh` on the other side.

Repeat it for a few commits, and for the situations that occur here:

| Situation | Expected |
| --- | --- |
| CI checks out the pushed branch | Hit |
| The commit was amended or rebased after the local run, with the same files | Hit |
| CI tests the merge, and the target has not moved | Hit |
| CI tests the merge, and the target has moved, even by documentation | Miss |
| An untracked file, or a change that was not committed, existed during the local run | Miss: other content was tested |
| The developer ran Debug, CI runs Release | Miss with the packages. Without them, different arguments miss, but a variable is not noticed |
| Another operating system, architecture or, with the packages, SDK version | Miss. If the rehearsal cannot show it, report it as not tested |
| The local run failed or skipped tests | Miss with the packages. Without them, skipped tests count as a success |

For a wrapped command, the arguments must be the same in both places; an additional logger is another command. With the packages, loggers make no difference, but `--no-build` in CI prevents all reuse. A miss that only comes from a difference between the local and the CI command is the cheapest improvement: recommend one command for both.

With the packages, CI still restores and builds, and skips only the tests. If later steps need build outputs, keep the build.

Accepting a local run means trusting the machine and the person: evidence is not signed. Whether CI may skip a required check on that basis is the **user's decision**, never yours. Present the [trust rules](ci.md#trust) with the numbers, and the option to run everything with `--force` at chosen points, such as before a release.

## 5. Replay with `notaro run`

The replay checks correctness over many kinds of change. It does not show the benefit: a commit with new content is a miss the first time.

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

## 6. Replay with the .NET packages

Only for `dotnet test`. Use another clone with an empty store.

1. On the oldest commit of the sample, make one commit that only adds the packages and the solution hook ([set up](dotnet.md#set-up)). With central package management, put the version in an `ItemGroup` of its own: beside other versions, later updates conflict.
2. Rebase the later commits on it, locally. Keep a list of original and new commits, and check with `git diff ORIGINAL NEW` that every pair differs only by the instrumentation.
3. For each commit, run plain `dotnet test` twice, then `notaro run --integration required --format json -- dotnet test`. On some commits, start with `notaro run`, so that it also meets new content. Do not use `--no-build`: it never gives evidence here. If CI uses it, adopting the packages changes that command; say so in the recommendation, and use the new command for the control too.
4. Compare the passed, failed and skipped tests **per project** with the control. Count hits in `validation.parts[]`: the command itself starts, so its own `execution` is `succeeded` even if every project was reused. Reused projects print no counts; the report has the original ones in `attestation.data` of the part. On a few commits, watch the `testhost` processes to see which projects really ran.
5. Produce a mixed run: with a new fingerprint, test one project, then the solution. An untracked file that is not ignored gives a new fingerprint without touching the code.
6. Return to earlier commits here as well.

A project that runs every time is usually `notEligible`, most often because of [skipped tests](dotnet.md#never-evidence). Give the reason in the report. If it is the slowest project, reusing the others may save nothing, because projects run at the same time.

## 7. Measure time

Only now, on one representative commit. The replay itself is no measurement if anything ran in parallel.

- Nothing else may run on the machine. Repeat each case at least three times, alternate the order, and give the median and the range.
- Compare equal states: an incremental build with an incremental build, and a clean one with a clean one. Developers usually have the first, CI the second. Restore dependencies before.
- Measure the direct command, a cold miss, a hit, and `verify`. With the packages, also a mixed run, and the build alone with and without them.
- A **cold miss** has no evidence for its inputs: what the first run of new content costs. Produce a new one for every repetition, with an untracked file that is not ignored and changes each time. Confirm it in the report: `verification` is `missing` and `evidence` is `created`.
- A **forced run** (`run --force`, or `NOTARO_FORCE=true dotnet test`) executes although evidence exists and does not look for it (`notEvaluated`). It is what a deliberate real run costs. Never report it as a miss or count it in a hit rate. If you measure it, give it its own row, even if the times are similar.
- The overhead is the cold miss minus the direct command, in the same state.
- A hit with the packages still builds. A hit without them does not, but also leaves no outputs. Do not compare the two as if they did the same.
- If the direct command is faster than `notaro verify`, one run is enough: it cannot gain.
- CPU time does not include containers and may miss compiler servers.

## 8. Report

State what was run, then give correctness, hits and time separately:

- agreement with the control, as "N of M", and every false success or failure;
- the handoff: each situation from section 4, hit or miss, and the time of the CI run with and without evidence;
- other hits: repeat, return, same content in another commit;
- median and range for each command: direct, cold miss, hit, and forced in a row of its own if measured;
- what was skipped, changed or not tested, including differences from CI;
- a recommendation **per command**.

| Observation | Recommendation |
| --- | --- |
| Slow, complete in itself, and developers run it before they push | Use it, with `publish` after the local run and `refresh` in CI |
| Developers run another command than CI | Agree on one command first |
| Faster than a hit | Leave it out: even a hit costs more |
| `dotnet test` of a solution | Prefer the packages |
| Correct, but the slowest project is never eligible | No gain yet. Name what has to change first |
| One command needs the outputs of another | Wrap them as one, or do not use Notaro for them |
| Depends on something that is not an input | Declare it first, then measure again |
| Checks external data that changes, such as advisories | A separate step without Notaro in every CI run, with auditing enabled |
| Hits only if fewer files counted | A separate experiment. First find what the tests read outside their own folder |

Never multiply one measured hit by all CI runs: a run is saved only if somebody validated the same content before and published it. Results of one repository and one machine do not hold for others. Commit IDs, paths, test names and logs of a private repository stay with the user; publish only aggregates, and only if asked.

Afterwards, keep the scripts, raw results and commit list where the user wants them, then delete the clones, packages and images that you created.
