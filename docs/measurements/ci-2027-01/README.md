# CI before and after the restructuring of January 2027

The comparison report of that work, and the timings that later changes can be compared with, such as the use of Notaro in its own CI after `1.0.0-rc.1`. GitHub deletes the original runs and artifacts after a while, so they are kept here. Notaro did not take part in any of these runs.

## Result

| Metric | Before | After | |
| --- | ---: | ---: | --- |
| Pull request, duration | 29 min | 15.5 min | measured |
| Pull request, runner time | 178.4 min | 111.4 min | measured |
| Pull request, jobs | 23 | 29 | long jobs were split |
| Comprehensive validation, runner time | 178.4 min | 156.0 to 168.9 min | measured |
| Comprehensive validation, duration | 29 min | 16.4 min, or 23.6 min when jobs waited for macOS runners | measured |
| Native AOT builds per pull request | 12 | 4 | |
| Systems on which repository tests ran twice | 4 | 0 | |
| Dry run and publication, runner time | 287.5 min | about 162 min | estimate: a dry run, the verification of its candidate, and the former publishing job of 34 seconds |
| After a merge of an already validated tree, runner time | 18.6 min | about 4 min | estimate from the same jobs in other runs |
| After any other merge, runner time | 18.6 min | 111 to 169 min | accepted by the owner: the full regression did not run after merges before |

Of the 67 runner minutes that a pull request saves, about 12 come from work that was done twice. About 55 come from the SDK jobs, mainly because the `pull-request` profile runs fewer cases on Linux arm64, Windows and macOS: 730 instead of 1003 results in all. That is less coverage and not more efficiency. Releases always need all of them.

Most values are from single runs. The same job took up to 30 % longer in one run than in another, so small differences mean nothing. Waiting for runners is recorded separately in every file.

## Files

Each file has the format of the artifact `timings`, see [local development](../../development.md#timings). In the files of the former pipeline, scenarios have their [former identifiers](../../../regression/former-identifiers.json), and `plan`, `observed` and `timing` are missing.

| File | Run | What it is |
| --- | --- | --- |
| `before-pull-request-ci.json`, `before-pull-request-regression.json` | 53252836803, 53252836797 | The two workflows of a pull request |
| `before-after-merge.json` | 53255767863 | CI on `master` |
| `before-dry-run.json`, `before-publication.json` | 53255774841, 53258513271 | Release of `1.0.0-alpha.2` |
| `after-pull-request-profile.json` | 53304226560 | Reduced profile |
| `after-pull-request-profile-before-linux-split.json` | 53296721027 | The same before the SDK jobs of Linux x64 were split |
| `after-comprehensive.json`, `after-comprehensive-quiet-runners.json` | 53301614084, 53294697804 | Comprehensive validation in CI. The second is from before the split and before #93 |
| `after-dry-run.json`, `after-candidate-verification.json` | 53305945427, 53308109631 | Dry run, and the verification of its candidate |

Variants of the harness, each with the ten cases of five expensive functions on SDK 10 between runs of the unchanged harness, in seconds:

| Variant | windows-2025 | macos-15 |
| --- | --- | --- |
| Unchanged, 3 cases at once | 211, 213; second machine 300, 267 | 322, 210 |
| Temporary folder on the other disk | 231, 221 | |
| 4 cases at once | 222 | 222, 212 |
| 2 cases at once | | 298 |
| Without the NuGet audit (second machine) | 274, 268 | |
| `DOTNET_TieredPGO=0` (Windows: second machine) | 247, 242 | 221 |

None was adopted. Only the last one may help, on Windows, and it would test another runtime configuration than the one users have.

## History

The work was reviewed in ten stacked pull requests, which were combined into one squash merge so that no intermediate state reached `master`: [#89](https://github.com/Kralizek/notaro/pull/89) names of scenarios, [#90](https://github.com/Kralizek/notaro/pull/90) dependencies of jobs, [#91](https://github.com/Kralizek/notaro/pull/91) shared artifacts, [#92](https://github.com/Kralizek/notaro/pull/92) reports of repository tests, [#94](https://github.com/Kralizek/notaro/pull/94) profiles and classification, [#95](https://github.com/Kralizek/notaro/pull/95) validation after a merge, [#96](https://github.com/Kralizek/notaro/pull/96) release candidates, [#98](https://github.com/Kralizek/notaro/pull/98) the Performance workflow, [#99](https://github.com/Kralizek/notaro/pull/99) timings, and [#100](https://github.com/Kralizek/notaro/pull/100) findings of the reviews.
