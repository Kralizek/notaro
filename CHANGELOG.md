# Changelog

Consumer-visible changes. The format follows [Keep a Changelog](https://keepachangelog.com/), versions follow [Semantic Versioning](https://semver.org/).

## Unreleased

First release.

- `notaro run` starts a validator only if there is no evidence of an equivalent successful run, and `notaro verify` checks that without starting anything. Both work without any configuration in a Git repository.
- `dotnet test` reuses evidence per project and target framework, with the packages `Notaro.VSTest` or `Notaro.MTP` and the solution hook `Notaro.Build`. It supports .NET SDK 10 and 11, solutions, filters and single projects, with and without `notaro run`.
- A later failure with the same inputs invalidates evidence, also in every clone that receives it.
- Evidence is stored locally. `notaro publish` and `notaro refresh` share it over a branch of a Git remote, `notaro/store` by default.
- `notaro.yaml` selects inputs and the store. The input `environment` adds the values of the variables that you name, with an option to ignore the case of names. Own inputs and stores can be programs in any language, through JSON over standard input and output or gRPC.
- JSON reports, documented exit codes, and an event stream for Hooksmith.
- Self-contained executables of about 20 MB for Linux x64 and arm64 with glibc 2.34 or later, for Windows x64, and for macOS 14 or later on Apple silicon. Those for Windows and macOS are not signed by a registered developer.
- A Dev Container Feature, a GitHub setup action, and installers for Windows and macOS.
