# Notaro.MTP

Lets `dotnet test` with Microsoft.Testing.Platform skip a test project when evidence proves that the same tests already passed with the same
inputs, and records new evidence after a successful run. Reference it from every test project:

```xml
<PackageReference Include="Notaro.MTP" Version="VERSION" PrivateAssets="all" />
```

To test a whole solution, also import the root hook from `Notaro.Build`. It supports SDK-style projects with the .NET 10 and 11
SDKs, through `dotnet test` on a solution, solution filter or project. Runs with `--no-build` or a filter execute normally and
record nothing. A project that gives no evidence says why, in the output of `dotnet test` and in the report of `notaro run`.

| MSBuild property | Effect |
| --- | --- |
| `NotaroAttestationEnabled=false` | The project always runs and never has evidence. |
| `NotaroAllowSkippedTests=true` | A successful run counts as evidence although some tests were skipped. Use it only if the inputs cover everything that decides whether a test is skipped. |

A project that is not executed produces no new test report or coverage. Set the environment variable `NOTARO_FORCE=true` when you
need one. Below `notaro run`, set it for that command or use `notaro run --force`: setting it inside a wrapped script has no effect.

Notaro is an evidence engine for validations. See the [.NET guide](https://github.com/Kralizek/notaro/blob/master/docs/guide/dotnet.md), the
[other documentation](https://github.com/Kralizek/notaro/blob/master/docs/guide/README.md) and [the repository](https://github.com/Kralizek/notaro). Use the same version of all Notaro packages and of the `notaro` executable.
