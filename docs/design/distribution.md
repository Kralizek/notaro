# Architecture and distribution

Projects, runtime targets, package and release channels, reference adapters.

[Design index](../design.md) · [Acceptance index](../acceptance.md)

## Specification

### Project boundaries and runtime

Core technology-independent; runtime configuration/providers; shared protocol schemas; CLI host/report/events; shared MSBuild wiring and separate VSTest/MTP NuGet packages plus root hook SDK. .NET 11/C#15 development, compatible shared .NET10 assemblies or multitarget where needed, validated SDK10/11 hosts. One main solution, dependency flow toward core.

### Packaging and release

Release self-contained executable and first-party packages versioned together, GitHub assets/checksums, supported OS/architecture tested; no compulsory AOT or .NET tool: the executable is also available as an optional .NET tool. Dev Container Feature has its own stable version and no Git tag, requires an exact version of Notaro, verifies the checksum of that release and adds PATH, optional GitHub setup Action same assets, no implicit credentials/tests/config/hooks/publication. Local reference plugin/service fixtures, no mandatory external cloud account; S3 reference later separate.

- The [installation guide](../installation.md#supported-platforms) keeps the minimum versions apart from those that acceptance validates. The release report names the systems of its own run.
- Version 1.0.0 has executables for Linux x64 and arm64 with glibc 2.34 or later, for Windows x64 from Windows 10 version 1809, and for macOS 14 or later on Apple silicon. They are compiled ahead of time (Native AOT), see [executable size](../executable-size.md). The executable needs no .NET, but on Linux the OpenSSL library `libssl`. Without it, every operation is an ordinary error with exit code 2.
- Windows gets a `.tar.gz` as well: the system has had `tar` since version 1803, and one format keeps packaging and its checks the same. Its installer is a PowerShell script, because Windows has no bash. The executables for Windows and macOS are not signed by a registered developer; the one for macOS has only the ad hoc signature that the system requires.
- The .NET tool `Notaro.Cli` contains no executable. It names one package for each platform, such as `Notaro.Cli.linux-x64`, and the .NET SDK 10 or later installs the one that fits. So nobody downloads the executables of other platforms, and no .NET runtime is needed. The executable is byte for byte the one of the archive. There is no fallback package that runs on .NET, because that would offer platforms that acceptance does not test.
- .NET decides how it starts such a tool: globally on Windows through a batch file, which changes some arguments, and on Alpine Linux it takes the package for glibc. The [installation guide](../installation.md#net-tool) documents both and recommends the tool manifest of a repository.
- The integration packages bundle the shared engine. `Notaro.Engine` is not published, because no .NET API is promised.

## Related specifications

- [Domain model and engine contracts](domain.md)
- [Native .NET integrations](native-integrations.md)
- [Trust and certifying CI](trust.md)

Decision history: [8250227121](https://github.com/Kralizek/notaro/issues/2#issuecomment-8250227121). The [final review reconciliation](https://github.com/Kralizek/notaro/issues/2#issuecomment-8251700168) supersedes affected historical snapshots.
