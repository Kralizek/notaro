# Releasing Notaro

Releases follow the conventions of [MinimalOpenAPI](https://github.com/Kralizek/MinimalOpenAPI/blob/master/docs/releasing.md): one manually started workflow calculates the version, validates the files as a consumer would use them, creates the tag and the GitHub release, and publishes. Never create a tag or a release by hand.

## What a release consists of

All parts share one version. `.github/workflows/scripts/package.sh VERSION FOLDER` builds the first two locally. It builds the executable for the system and architecture of the machine only. In the workflow, `executable.sh` builds the others on their own runners.

The runner image that builds an executable for Linux decides the glibc that users need. A change of it must update the [documented requirement](executable-size.md#glibc).

| Part | Destination |
| --- | --- |
| `Notaro.Build`, `Notaro.VSTest`, `Notaro.MTP` | NuGet.org, GitHub Packages, GitHub release |
| `notaro-VERSION-linux-x64.tar.gz`, `-linux-arm64.tar.gz`, `-win-x64.tar.gz`, `-osx-arm64.tar.gz` and `SHA256SUMS` | GitHub release |
| Dev Container Feature with the checksums of its version | `ghcr.io/kralizek/notaro/notaro` |
| `actions/setup`, with the installer for Windows | The tag itself |

Only platforms that passed acceptance get an executable.

## Prerequisites, once

- A NuGet trusted publishing policy, so that no API key is stored. The owner creates it on [NuGet.org](https://www.nuget.org/account/trustedpublishing), signed in as `Kralizek`, the user that `publish.yml` names:

  | Field | Value |
  | --- | --- |
  | Package owner | `Kralizek` |
  | Repository owner | `Kralizek` |
  | Repository | `notaro` |
  | Workflow file | `publish.yml`, without its folder |
  | Environment | Empty: the workflow uses none |
  | Scope | Must allow both new packages and new versions of existing ones. A name pattern must match `Notaro.Build`, `Notaro.VSTest` and `Notaro.MTP`, for example `Notaro.*` |

  A new policy can start as active for 7 days only, until the first successful publication. Check before a release that it is active. A dry run does not use it. See [trusted publishing](https://learn.microsoft.com/nuget/nuget-org/trusted-publishing).
- After the first release: make the package `notaro/notaro` in GitHub Packages public, so that dev containers can load the feature.

## Steps

1. Merge a pull request that renames `## Unreleased` in `CHANGELOG.md` to the version, for example `## 1.0.0`, adds an empty `## Unreleased` above it, and sets that version in `features/notaro/devcontainer-feature.json`. A prerelease does not need this.
2. Start **Actions → Release** on `master` with the bump and channel. `dry_run` is on by default: it builds everything, runs the functional acceptance scenarios against the files, and publishes nothing.
3. Read the summary of the run: version, acceptance results per platform, checksums and the release notes. It fails if a required case has no passing result on every platform.
4. Start it again without `dry_run`. It builds and validates again, then publishes exactly the files that it validated. The acceptance results become part of the release notes, and the summary links everything that was published.
5. Check the release, the packages, and an installation in a new dev container.

If the job `Publish the validated files` fails, correct the cause and use **Re-run failed jobs** in the same run. It continues with the same files and version, and skips what is already published. Do not start a new run: once the tag exists, that calculates the next version. The job logs in to NuGet.org before it creates the tag, so without a policy for this workflow it fails before anything is public. A policy with too narrow a scope fails only when the packages are pushed, after the GitHub release exists.

As in MinimalOpenAPI, a release is reported in its notes, which contain the changelog and the merged pull requests, and in the summary of the run. The workflow does not comment on issues or pull requests.

F04 and F05 are independent performance measurements, not release gates. Use Actions → **Performance** to build and measure a selected source ref (branch, tag or commit) on all four supported runners. It produces raw JSON and a cross-platform report without publishing anything. The release report explicitly distinguishes these from functional acceptance; F06 remains a separate real-repository trial.

The first stable release is `1.0.0` with every bump, because no earlier stable tag exists. Until then, the channel `alpha` gives `1.0.0-alpha.1`, `1.0.0-alpha.2` and so on. The changelog of these prereleases is the section `## Unreleased`.

After the first stable release, the workflow refuses prereleases until [#76](https://github.com/Kralizek/notaro/issues/76) is solved: they would take over the tags `latest` and `1` of the Dev Container Feature.
