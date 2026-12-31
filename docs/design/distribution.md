# Architecture and distribution

Projects, runtime targets, package and release channels, reference adapters.

[Design index](../design.md) · [Acceptance index](../acceptance.md)

## Specification

### Project boundaries and runtime

Core technology-independent; runtime configuration/providers; shared protocol schemas; CLI host/report/events; shared MSBuild wiring and separate VSTest/MTP NuGet packages plus root hook SDK. .NET 11/C#15 development, compatible shared .NET10 assemblies or multitarget where needed, validated SDK10/11 hosts. One main solution, dependency flow toward core.

### Packaging and release

Release self-contained executable and first-party packages versioned together, GitHub assets/checksums, supported OS/architecture tested; no compulsory AOT or .NET tool. Dev Container Feature pins/checksums release CLI and adds PATH, optional GitHub setup Action same assets, no implicit credentials/tests/config/hooks/publication. Local reference plugin/service fixtures, no mandatory external cloud account; S3 reference later separate.

## Related specifications

- [Domain model and engine contracts](domain.md)
- [Native .NET integrations](native-integrations.md)
- [Trust and certifying CI](trust.md)

Decision history: [8250227121](https://github.com/Kralizek/notaro/issues/2#issuecomment-8250227121). The [final review reconciliation](https://github.com/Kralizek/notaro/issues/2#issuecomment-8251700168) supersedes affected historical snapshots.
