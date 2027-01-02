<!-- Generated from docs/guide/dotnet.md by .github/workflows/scripts/skill-references.py. Do not edit. -->

# .NET tests

Supports `dotnet test` with the .NET 10 and 11 SDKs. Evidence is kept per test project and target framework.

## Set up

1. Find the platform. If `global.json` has `"test": { "runner": "Microsoft.Testing.Platform" }`, it is MTP, otherwise VSTest. `Notaro.MTP` needs Microsoft.Testing.Platform 2. With a test framework that uses version 1, every test process crashes with a `TypeLoadException`: update the framework or its adapter first (for NUnit, `NUnit3TestAdapter` 6.4.0 works and 5.2.0 does not).
2. Reference `Notaro.MTP` or `Notaro.VSTest` from every test project, for example in a `Directory.Build.props` that applies to test projects only:

   ```xml
   <PackageReference Include="Notaro.VSTest" Version="1.0.0-alpha.1" PrivateAssets="all" />
   ```

   With central package management, put the version in `Directory.Packages.props`.
3. For solutions, create `Directory.Solution.targets` beside the solution. If it exists, add only the import:

   ```xml
   <Project>
     <Import Project="Sdk.targets" Sdk="Notaro.Build" Version="1.0.0-alpha.1" />
   </Project>
   ```

4. Opt out projects whose result depends on something that is not an input, such as a shared test system. Keep the package, so that reports show the project as `disabled`, and add to its project file:

   ```xml
   <PropertyGroup><NotaroAttestationEnabled>false</NotaroAttestationEnabled></PropertyGroup>
   ```

5. Declare every environment variable that changes the build or the tests as an [input](configuration.md#inputs). This also applies to those that only the tests read, and to a plain `dotnet test`. MSBuild uses any variable as a property and ignores the case of its name, but Notaro does not see them: after a normal run, `DefineConstants=FOO dotnet test` is **reused, although it would build something else**. A plain `dotnet test` always notices `Configuration`, `Platform` and `RuntimeIdentifier`; a skipped `notaro run` does not. Properties on the command line (`-p:DefineConstants=FOO`) are always distinguished, so prefer them. Use `-c Release` instead of the variable `Configuration`: with MTP, the SDK itself can test the Debug build although the variable says Release. Otherwise declare the variables:

   ```yaml
   inputs:
     source: { kind: git }
     build:
       kind: environment
       settings:
         variables: [Configuration, DefineConstants]
         ignoreCase: true
   ```

   For **MTP with SDK 11**, also set `DOTNET_CLI_USE_MSBUILD_SERVER=0` for every `dotnet test`, on developer machines and in CI. The MSBuild server can build with the variables of an earlier command, so with an `environment` input its builds give no evidence, and every project runs each time.

6. Run `dotnet test` twice. The second run names the projects that were not executed.

A change of any input runs every project again, also those that do not depend on the changed file.

Use the same version of all packages and of `notaro`. With the [.NET tool](https://github.com/Kralizek/notaro/blob/master/docs/installation.md#net-tool) `Notaro.Cli`, the repository decides the version of the command as well. Without step 3, a plain `dotnet test` of a solution works but gives no evidence, because nothing observed the inputs before the build. `notaro run` observes them itself, so there the projects still get evidence, but the command as a whole does not. MTP with SDK 11 does not even use that evidence without the hook: every project runs again although the report says `verified`, and the diagnostic `dotnet.hook.missing` says why. With an `environment` input, MTP gives no evidence at all without the hook. An own input of kind `plugin` or `service` also needs the hook; without it the report shows `input.failed`.

## Plain or wrapped

- `dotnet test` reuses and records per project. It never fails because of Notaro.
- `notaro run -- dotnet test` does the same, adds the report and exit codes, and records which projects belong to the command. If all of them have evidence next time, it does not even start: see [whole commands](configuration.md#reuse-of-whole-commands). Both use the same evidence.
- A skipped command builds nothing. If a later step needs the build, such as `dotnet publish --no-build`, build in a step of its own without Notaro, or use plain `dotnet test`. Neither does it restore or audit: [run that separately](ci.md#checks-that-must-run-every-time) in CI.

## Properties and variables

| Setting | Effect |
| --- | --- |
| `NotaroAttestationEnabled=false` (MSBuild) | The project always runs. Use it for tests that depend on things that are not inputs |
| `NotaroAllowSkippedTests=true` (MSBuild) | A success counts although tests were skipped, if at least one test passed. Without it, one skipped test prevents evidence. Use it only if the reason for the skip is an [input](configuration.md#inputs): otherwise a success where tests were skipped also counts where they would run and fail |
| `NOTARO_FORCE=true` (environment) | Every project runs. Under `notaro run`, only if it is set for `notaro run` itself |

With `notaro run`, the outer command alone decides about force, and it reads the variable when it starts. If a wrapped script sets `NOTARO_FORCE=true` for its own `dotnet test`, that has **no effect**: projects with evidence are still reused, and the diagnostic `dotnet.force.ignored` says so. Force the whole command instead:

```sh
notaro run --force -- ./test.sh          # or: NOTARO_FORCE=true notaro run -- ./test.sh
```

## Never evidence

These run normally and record nothing: `--no-build`, filters, `--list-tests`, unknown options, `--hangdump` and `--retry-failed-tests` of MTP, `dotnet watch`, a run without tests, a run with skipped tests (see above), and a run whose inputs changed. Each project names its reason: a plain `dotnet test` prints a line that starts with `Notaro:`, and the report of `notaro run` has a [diagnostic](troubleshooting.md#net-projects) for the part. Exceptions are a run without tests, and with VSTest a project that could not be executed to the end. `dotnet test some.dll`, `vstest.console` and starting a test executable do not involve Notaro at all.

If a custom MSBuild target changes the run settings or the arguments of the tests during the build, set them as properties instead, or opt the project out. Notaro compares them with what really starts, but with VSTest only when the tests run: an existing success of the normal settings is still reused. It does not see late changes of variables or of the working directory.

`--blame-hang-timeout` of VSTest does not prevent reuse, `--hangdump` of MTP does. To check that the tests stay within a time limit, run them with `NOTARO_FORCE=true`.

## Reports and coverage

`--report-trx` and `--crashdump` of MTP, and loggers and coverage of VSTest, do not prevent evidence. But a project that is not executed writes no TRX file and no coverage, and Notaro neither keeps nor restores them. If you need them, run everything with `notaro run --force -- dotnet test ...` or `NOTARO_FORCE=true dotnet test ...`. Ignore `TestResults/` or write the files outside the repository: otherwise they change the inputs, and the run gives no evidence.
