# Changelog

Consumer-visible changes. The format follows [Keep a Changelog](https://keepachangelog.com/), versions follow [Semantic Versioning](https://semver.org/).

## Unreleased

First release.

- `notaro run` starts a validator only if there is no evidence of an equivalent successful run, and `notaro verify` checks that without starting anything. Both work without any configuration in a Git repository, and the evidence also counts on another operating system or architecture. What you staged or committed does not matter, also for deleted and moved files: evidence of a run before `git add` counts for the commit. Add the input `platform` where a validation depends on them.
- `dotnet test` reuses evidence per project and target framework, with the packages `Notaro.VSTest` or `Notaro.MTP` and the solution hook `Notaro.Build`. It supports .NET SDK 10 and 11, solutions, filters and single projects, with and without `notaro run`. Reports such as `--logger trx` or `--report-trx` do not prevent evidence, but a project that is not executed writes none. `notaro run -- dotnet test` skips the whole command if every project has evidence. It then builds nothing, and notices another SDK or a variable such as `Configuration` only if you declare it as an input.
- A later failure with the same inputs invalidates evidence, also in every clone that receives it.
- Evidence is stored locally. `notaro publish` and `notaro refresh` share it over a branch of a Git remote, `notaro/store` by default.
- `notaro.yaml` selects inputs and the store. The input `environment` adds the values of the variables that you name, with an option to ignore the case of names. Own inputs and stores can be programs in any language, through JSON over standard input and output or gRPC.
- A project that runs without evidence, or although it has some, says why: in a line of `dotnet test`, and as a diagnostic of that project in the report of `notaro run`. Examples are the number of skipped tests, a missing solution hook, `--no-build`, a filter, or tests that started with other settings than the project describes.
- JSON reports, documented exit codes, and an event stream for Hooksmith.
- Self-contained executables of about 20 MB for Linux x64 and arm64 with glibc 2.34 or later, for Windows x64, and for macOS 14 or later on Apple silicon. Those for Windows and macOS are not signed by a registered developer.
- A Dev Container Feature, a GitHub setup action, and installers for Windows and macOS.

If you used a release candidate: remove `compositionReuse` from `notaro.yaml`, where it is an error now, and declare what it asked you to check. Everything runs once more, because this changes a file that counts. So it does without a `notaro.yaml`, where the platform is no longer an input.
