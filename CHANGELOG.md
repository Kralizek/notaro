# Changelog

Consumer-visible changes. The format follows [Keep a Changelog](https://keepachangelog.com/), versions follow [Semantic Versioning](https://semver.org/).

## Unreleased

First release.

- `notaro run` starts a validator only if there is no evidence of an equivalent successful run, and `notaro verify` checks that without starting anything. Both work without any configuration in a Git repository, and the evidence also counts on another operating system or architecture: add the input `platform` where a validation depends on them. What you staged or committed does not matter, also for deleted and moved files: evidence of a run before `git add` counts for the commit.
- `dotnet test` reuses evidence per project and target framework, with the packages `Notaro.VSTest` or `Notaro.MTP` and the solution hook `Notaro.Build`. It supports .NET SDK 10 and 11, solutions, filters and single projects, with and without `notaro run`. Reports such as `--logger trx` or `--report-trx` do not prevent evidence, but a project that is not executed writes none. `notaro run -- dotnet test` skips the whole command if every project has evidence. It then builds nothing, and notices another SDK or a variable such as `Configuration` only if you declare it as an input.
- A later failure with the same inputs invalidates evidence, also in every clone that receives it.
- Evidence is stored locally. `notaro publish` and `notaro refresh` share it over a branch of a Git remote, `notaro/store` by default.
- `notaro.yaml` selects inputs and the store. The input `environment` adds the values of the variables that you name, with an option to ignore the case of names. Own inputs and stores can be programs in any language, through JSON over standard input and output or gRPC.
- The input `filesystem` leaves out Git metadata and everything that Notaro stores, so evidence is reused in a Git repository without further settings. `includeGitMetadata: true` adds Git metadata. **Breaking since `1.0.0-alpha.2`:** `ignore` replaces `exclude` and has the rules of `.gitignore`, including `!`. `exclude` is an error now: rename it, remove `.git`, and put `/` in front of each other pattern to keep its meaning. See [the migration](docs/guide/configuration.md#files-of-the-filesystem-input).
- A project that runs without evidence, or although it has some, says why: in a line of `dotnet test`, and as a diagnostic of that project in the report of `notaro run`. Examples are the number of skipped tests, a missing solution hook, `--no-build`, a filter, or tests that started with other settings than the project describes.
- JSON reports that read the same in every code page, documented exit codes, and an event stream for Hooksmith.
- Self-contained executables of about 20 MB for Linux x64 and arm64 with glibc 2.34 or later, for Windows x64, and for macOS 14 or later on Apple silicon. Those for Windows and macOS are not signed by a registered developer.
- The same executables as the .NET tool `Notaro.Cli`, for the .NET SDK 10 or later. `dotnet tool install` downloads only the one for your platform, and `dotnet notaro` runs the version that the repository chose. A global installation on Windows has [limits](docs/installation.md#net-tool).
- A Dev Container Feature, which has its own version and needs the version of Notaro as its option `version`, a GitHub setup action, and installers for Windows and macOS.
