# Configuration

Without `notaro.yaml`, the inputs are the whole Git repository and the platform, and the store is `notaro/store` on `origin`. Outside a repository, all files of the current directory count and evidence stays in the user's local data.

A `notaro.yaml` **replaces all of these defaults**. Start from this equivalent and add to it:

```yaml
version: 1
root: true
inputs:
  source: { kind: git }
  platform: { kind: platform }
store:
  kind: git
```

The file is found from the current directory upwards, and its folder is the workspace root. There is one file: nothing is merged. The inputs apply to every validation in the workspace, so a changed variable for the linter also runs the tests again.

## Inputs

| Kind | Contributes |
| --- | --- |
| `git` | Every tracked file, even if `.gitignore` names it, and every other file that is not ignored, as it is on disk |
| `filesystem` | Every file below the root. Leave out folders with `settings.exclude: [bin, obj]` |
| `platform` | Operating system and architecture |
| `environment` | The values of the environment variables that you name |
| `executable` | The exact standard output of a command |
| `plugin`, `service` | Any value from a [provider](providers.md) |

An SDK version and an environment variable as inputs:

```yaml
inputs:
  source: { kind: git }
  platform: { kind: platform }
  sdk:
    kind: executable
    settings:
      command: [dotnet, --version]
      workingDirectory: root
  environment:
    kind: environment
    settings:
      variables: [REGION, Configuration]
      ignoreCase: true
```

- Unset and empty are different values. If the validator assumes `eu` without `REGION`, set it to `eu` everywhere, or print the effective value with an `executable` input: `[sh, -c, 'printf %s "${REGION-eu}"']`.
- `ignoreCase` is off by default. Turn it on for variables whose reader ignores the case of names, as MSBuild does: then `CONFIGURATION=Release` counts like `Configuration=Release`. Values are always compared exactly. Two spellings with different values are an error.

- `workingDirectory` is `config` (default, the folder of `notaro.yaml`), `root` or `current`. Use `root` for everything that depends on the checkout, such as an SDK selected by `global.json`.
- The output must be the same every time for the same situation. A timestamp prevents all reuse.
- An input that fails is an error with exit code 2, never a missing value.
- Leave out `platform` only if a success on one system really counts for every other.
- Values are not stored, only their digest. The digest of a guessable secret can be guessed.

## Store

| Kind | Settings |
| --- | --- |
| `git` | `remote` (default `origin`), `branch` (default `notaro/store`) |
| `filesystem` | `path`, outside the workspace. It cannot be shared with `publish` |
| `plugin`, `service` | A [provider](providers.md) |

Another remote name or branch is another store with separate evidence.

## Aliases

An alias gives a command a stable, readable identity:

```yaml
aliases:
  lint:
    command: [npm, run, lint]
    directory: web
    optionalPrefixes: [[npx, dotenv]]
```

`notaro run -- npm run lint` in `web` matches it automatically. `--alias lint` additionally fails if the command does not match. A change of the definition starts without evidence.

## Whole commands with .NET integrations

If the wrapped command contains instrumented tests, its projects are reused, but the command itself always starts. `compositionReuse: true`, for the workspace or one alias, lets Notaro skip the command if every project has evidence. `verify` for the whole command needs it as well. Enable it only when all relevant inputs are declared. Without starting the command, Notaro cannot see what it would build: the SDK, and variables that change the build, such as `Configuration`, must be [inputs](#inputs). Otherwise evidence for Debug also skips `Configuration=Release dotnet test`. Options in the command itself, such as `-c Release`, are always distinguished.

```yaml
compositionReuse: true          # Beside version and root: for every command
aliases:
  tests:
    command: [dotnet, test]
    compositionReuse: true      # Or only for this one
```

It has no effect on a command that contains an opted-out project (`NotaroAttestationEnabled=false`), or test projects of which only some have the package. Such a command always starts, `verify` for it always exits with 1, and its other projects are still reused.

A script that contains `dotnet test` always starts as well, because Notaro cannot know what else it does. Its projects are still reused.

A command without any instrumented project is reused as one unit, even without `compositionReuse`. The same warning applies: without the packages and without such an input, `Configuration=Release notaro run -- dotnet test` is reused after a success in Debug.

Variables are compared exactly, while MSBuild ignores the case of their names: an input that reads `Configuration` misses `CONFIGURATION`. Use one spelling.

`integration` (`optional`, `expected`, `required`; also `--integration`) says whether the command must contain instrumented tests. With `required`, a run without them exits with 2.
