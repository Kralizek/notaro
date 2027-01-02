# Releasing Notaro

Releases follow the conventions of [MinimalOpenAPI](https://github.com/Kralizek/MinimalOpenAPI/blob/master/docs/releasing.md): one manually started workflow calculates the version, validates the files as a consumer would use them, creates the tag and the GitHub release, and publishes. Never create a tag or a release by hand.

## What a release consists of

All parts share one version. Only the [Dev Container Feature](#the-dev-container-feature) has its own and is not part of a release. `.github/workflows/scripts/package.sh VERSION FOLDER` builds the first three locally. It builds the executable for the system and architecture of the machine only. In `artifacts.yml`, which CI and Release share, `packages.sh` builds the packages for all platforms once, and `executable.sh` builds each executable on a runner of its own system.

Every build records its files and its commit. `regression/artifacts.py seal` joins them, writes `SHA256SUMS` and `provenance.json`, and fails if a platform is missing or a file was built from another commit. Acceptance and publication verify this again. `provenance.json` is not published.

The runner image that builds an executable for Linux decides the glibc that users need. A change of it must update the [documented requirement](executable-size.md#glibc).

| Part | Destination |
| --- | --- |
| `Notaro.Build`, `Notaro.VSTest`, `Notaro.MTP` | NuGet.org, GitHub Packages, GitHub release |
| `Notaro.Cli`, the .NET tool, and `Notaro.Cli.linux-x64`, `.linux-arm64`, `.win-x64`, `.osx-arm64` with its executables | NuGet.org, GitHub Packages, GitHub release |
| `notaro-VERSION-linux-x64.tar.gz`, `-linux-arm64.tar.gz`, `-win-x64.tar.gz`, `-osx-arm64.tar.gz` and `SHA256SUMS` | GitHub release |
| `actions/setup`, with the installer for Windows | The tag itself |

Only platforms that passed acceptance get an executable. `executable.sh` creates the archive and the package of the tool from the same file. The platforms are listed in `Notaro.Cli.csproj`, and the acceptance case `contents` fails if one has no package.

`Notaro.Cli` only names the packages with the executables, so the workflow pushes it after them. NuGet.org checks each package before it lists it, in any order. An installation that fails in the first minutes after a release is therefore no reason to publish again.

## Prerequisites, once

- A NuGet trusted publishing policy, so that no API key is stored. The owner creates it on [NuGet.org](https://www.nuget.org/account/trustedpublishing), signed in as `Kralizek`, the user that `publish.yml` names:

  | Field | Value |
  | --- | --- |
  | Package owner | `Kralizek` |
  | Repository owner | `Kralizek` |
  | Repository | `notaro` |
  | Workflow file | `publish.yml`, without its folder |
  | Environment | Empty: the workflow uses none |
  | Scope | Must allow both new packages and new versions of existing ones. A name pattern must match `Notaro.Build`, `Notaro.VSTest`, `Notaro.MTP` and all packages that begin with `Notaro.Cli`, for example `Notaro.*` |

  A new policy can start as active for 7 days only, until the first successful publication. Check before a release that it is active. A dry run does not use it. See [trusted publishing](https://learn.microsoft.com/nuget/nuget-org/trusted-publishing).

## Steps

1. Merge a pull request that renames `## Unreleased` in `CHANGELOG.md` to the version, for example `## 1.0.0`, and adds an empty `## Unreleased` above it. A prerelease does not need this.
2. Start **Actions → Release** on `master` with the bump and channel. `dry_run` is on by default: it builds everything, runs the functional acceptance scenarios against the files, and publishes nothing. If it succeeds, it is a release candidate.
3. Read the summary of the run: version, acceptance results per platform, checksums and the release notes. It fails if a required case has no passing result on every platform.
4. Start it again without `dry_run`, and with the number of the first run, from its URL, as `candidate`. It builds nothing and repeats no acceptance. It publishes exactly the files of the candidate, whose bump and channel count instead of the inputs. The acceptance results become part of the release notes, and the summary links everything that was published.
5. Check the release, the packages, and an installation in a new dev container.

### What makes a candidate eligible

The job `Verify the candidate` runs in every release and every dry run, before anything is published. It rejects a candidate unless all of this holds:

- It comes from a successful run of this workflow in this repository on the same branch, and its files still exist. They are kept for 90 days.
- Its commit is part of the history of `master`. `master` may have advanced since. The tag, the release and its notes belong to the validated commit, never to the newest one.
- `.github/workflows` is the same in that commit and in `master`. This is a limit of GitHub: it refuses a tag or a release for a commit with other workflow files if the token is the one of a workflow, and that token cannot get the permission. After such a change, do a new dry run.
- Its files still have the recorded artifact digest, checksums and commit, and no platform is missing.
- Its raw results contain a passing result of every case that its commit requires on every platform, for exactly these files. The report is created again and must be the same.
- Nothing was released since from a commit that the candidate does not contain, on any channel. Otherwise an old candidate could be published without the fixes of a newer prerelease. This also means that a patch such as `1.0.1` needs a candidate that contains `1.1.0-alpha.1` once that is released.
- The version calculated for its commit is still the same, and neither its tag nor its package on NuGet.org exists. The only exception is a publication of exactly these files that was interrupted, which can be completed.

The job that publishes checks the files and the eligibility again, right before it logs in to NuGet.org.

With `dry_run` and `candidate`, the run only repeats these checks. Without `candidate` and without `dry_run`, one run builds, validates completely, verifies and publishes. There is no way to publish without comprehensive acceptance.

A dry run may also start on another branch, to rehearse a change of the release process. Its candidate cannot be published.

### When publication fails

If the job `Publish the validated files` fails, correct the cause and use **Re-run failed jobs** in the same run. It continues with the same files and version, and skips what is already published. Do not use **Re-run all jobs** for a release without `candidate`: it builds other files, which are rejected once the tag exists. That is another reason to publish from a candidate, where it does no harm. Do not start a new run: once the tag exists, that calculates the next version or rejects the candidate. If something newer was released in the meantime, **Re-run failed jobs** in the original run is the only way to complete it. The job logs in to NuGet.org before it creates the tag, so without a policy for this workflow it fails before anything is public. A policy with too narrow a scope fails only when the packages are pushed, after the GitHub release exists.

As in MinimalOpenAPI, a release is reported in its notes, which contain the changelog and the merged pull requests, and in the summary of the run. The workflow does not comment on issues or pull requests.

`execution-overhead` and `store-performance` are independent performance measurements, not release gates. Use Actions → **Performance** to build and measure a selected source ref (branch, tag or commit) on all four supported runners. `platform` restricts it to one of them; compare such a run only with the same platform of another run. It produces raw JSON and a cross-platform report without publishing anything. The release report explicitly distinguishes these from functional acceptance; `real-repository-trial` remains a separate real-repository trial.

The first stable release is `1.0.0` with every bump, because no earlier stable tag exists. Until then, the channel `alpha` gives `1.0.0-alpha.1`, `1.0.0-alpha.2` and so on. The changelog of these prereleases is the section `## Unreleased`.

## The Dev Container Feature

The feature only installs an exact version of Notaro that the user chooses, so it changes rarely. It has its own version in `features/notaro/devcontainer-feature.json`, which is always stable. The registry knows which versions exist, so there is no Git tag. The tags `latest`, `1` and `1.0` of the feature therefore never lead to a prerelease of Notaro.

- A change of `install.sh` or of the description needs a new version if the current one is published. CI compares them with the registry and fails otherwise. Use a major version if existing configurations or released versions of Notaro would stop working.
- To publish it, start **Actions → Dev Container Feature** on `master`. `dry_run` is on by default. It installs the newest release in a dev container on both architectures, and publishes only a version that does not exist yet.
- The feature, the setup action and the installers find the files of a release by their names. Do not change the names or the content of the archives without a plan for installers that are already in use.
