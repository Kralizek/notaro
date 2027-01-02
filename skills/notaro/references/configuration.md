<!-- Generated from docs/guide/configuration.md by .github/workflows/scripts/skill-references.py. Do not edit. -->

# Configuration

Without `notaro.yaml`, the only input is the whole Git repository, and the store is `notaro/store` on `origin`. Outside a repository, all files of the current directory count and evidence stays in the user's local data.

A `notaro.yaml` **replaces all of these defaults**. Start from this equivalent and add to it:

```yaml
version: 1
root: true
inputs:
  source: { kind: git }
store:
  kind: git
```

Nothing else counts unless you add it: not the operating system, not an environment variable, not the version of a tool. A success on one machine can then be reused on another with the same files. You are responsible for ensuring that the validation is equivalent: explicitly declare every relevant input or run without reuse. No preset or integration can guarantee that your application's dependencies are all declared.

The file is found from the current directory upwards, and its folder is the workspace root. There is one file: nothing is merged. The inputs apply to every validation in the workspace, so a changed variable for the linter also runs the tests again.

## Inputs

| Kind | Contributes |
| --- | --- |
| `git` | Every tracked file, even if `.gitignore` names it, and every other file that is not ignored, as it is on disk |
| `filesystem` | Every file below the root, also those that `.gitignore` names, but not Git metadata. [Leave out more](#files-of-the-filesystem-input) with `ignore` |
| `platform` | Operating system and architecture |
| `environment` | The values of the environment variables that you name |
| `executable` | The exact standard output of a command |
| `plugin`, `service` | Any value from a [provider](providers.md) |

The platform, an SDK version and environment variables as inputs:

```yaml
inputs:
  source: { kind: git }
  platform: { kind: platform }      # Only if the result depends on it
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
- **Platform:** add `platform` if the result can depend on the operating system or architecture: native code, paths, file systems, tests that are skipped on one system. Leave it out if a success on one system really counts for every other, for example for most linters. Equal files alone do not prove that.
- **Variables:** declare those that change the result, such as `Configuration`, a region or a feature flag. Do not include machine or job metadata merely because it exists, since it can prevent reuse across machines. Include it if it actually changes the validation: `CI`, `HOME` or a build number may be relevant to some workloads.
- The variables are those of `notaro run` itself, or of a plain `dotnet test`. Notaro does not see one that a wrapped script sets for its own commands. Names that start with `NOTARO_` are not allowed.
- Values are not stored, only their digest. The digest of a guessable secret can be guessed.

### Files of the filesystem input

```yaml
inputs:
  source:
    kind: filesystem
    settings:
      includeGitMetadata: false
      ignore:
        - "**/bin/"
        - "*.log"
        - "!important.log"
        - "/TestResults/"
```

Both settings are optional. The example shows the default of `includeGitMetadata`; without `ignore`, nothing more is left out.

- **`ignore`** has the rules of a `.gitignore` file in the workspace root, in order: `bin/` is a folder in any place, `/bin/` only the one in the root, `!` includes again. As in Git, nothing can be included again below a folder that is left out: write `logs/*` and `!logs/keep`. Quote the patterns, because `*`, `!`, `#` and `[` have a meaning in YAML.
- `.gitignore` files are not read. Repeat the rules that you need.
- Case always counts, on every system. A pattern that Git would ignore or that is ambiguous, such as `bin\Debug`, `a**` or a comment, is an [error](https://github.com/Kralizek/notaro/blob/master/docs/design/input-providers.md#patterns).
- **`includeGitMetadata: true`** adds `.git`, for a validation that reads it, such as one that checks commit messages. Commits, fetches and also `notaro refresh` and `notaro publish` can then cause a fresh run, as can the maintenance that Git starts in the background after them, and evidence normally does not count in another clone. Without it, Notaro does not notice a change there. To depend on one fact only, such as the current commit, an `executable` input with `[git, rev-parse, HEAD]` is more precise.
- What Notaro itself stores never counts.
- Leave out only what the validation does not read. Otherwise a change there is not noticed.

**Before 1.0.0-alpha.3**, the setting was `exclude`. It is an error now, because its patterns had another meaning. Rename it to `ignore`, remove `.git`, and put `/` in front of every other pattern to keep what it did:

| `exclude` | `ignore` |
| --- | --- |
| `.git` | Remove it |
| `bin` | `/bin` |
| `"**/bin"` | `"/**/bin"`, or simply `bin` |
| `"*.log"` | `"/*.log"`. Without the slash, it now counts in every folder |
| `"a**"`, `"**.log"` | `"/a*"`, `"/*.log"`: `**` next to other characters meant `*`, and is an error now |
| `"[x]"`, `'a\b'` | `'/\[x]'`, `'/a\\b'`: brackets and backslashes were ordinary characters |

If you had included `.git` on purpose, set `includeGitMetadata: true`. The changed `notaro.yaml` is a file that counts, so everything runs once more.

**Validations with different inputs:** the inputs of a file apply to everything validated with it. If, for example, lint is portable and the tests are not, describe the tests in `notaro.yaml` and use a second file for the other: `notaro run --config notaro.lint.yaml --root . -- npm run lint`. Use the same options everywhere, also for `verify`.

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

## Reuse of whole commands

A command that succeeded is skipped as a whole when all inputs are equal. If it contains projects with the [.NET packages](dotnet.md), every one of them must have evidence as well. Nothing has to be enabled for that.

| Situation with the packages | `notaro run -- dotnet test` | Plain `dotnet test` |
| --- | --- | --- |
| Every project has evidence, and the command succeeded before | Starts nothing and builds nothing | Builds, reuses every project |
| Some projects have evidence | Starts, builds, runs only the others | The same |
| The command never ran through `notaro run` with these inputs | Starts and builds, and reuses projects with evidence | Builds, reuses projects with evidence |

**A skipped command evaluates nothing.** Only inputs and the arguments count, so declare what the build reads from elsewhere. After a success in Debug:

| Next command | `Configuration` not declared | Declared as an `environment` input |
| --- | --- | --- |
| `Configuration=Release notaro run -- dotnet test` | **Reused, although Release was never tested** | Runs |
| `CONFIGURATION=Release notaro run -- dotnet test` | **Reused** | Runs with `ignoreCase: true`. Without it, reused except on Windows |
| `notaro run -- dotnet test -c Release` | Runs | Runs |

"Runs" does not mean that Release is built: with MTP, the SDK can ignore the variable, test the Debug build and exit with 0. So pass it on the command line, or declare it. The same holds for every other variable that MSBuild reads, and for the **SDK**: a skipped command does not notice another version. Pin it in `global.json` with `"rollForward": "disable"`, or add the input `sdk` from above.

A command is never skipped as a whole, and `verify` for it always exits with 1, if it contains an opted-out project (`NotaroAttestationEnabled=false`), test projects of which only some have the package, or if it is a script around `dotnet test`: Notaro cannot know what else the script does. Its other projects are still reused.

`integration` (`optional`, `expected`, `required`; also `--integration`) says whether the command must contain instrumented tests. With `required`, a run without them exits with 2. It does not prevent the reuse of the whole command.

**From a release candidate:** remove `compositionReuse`. It is an unknown property now: until it is gone, `notaro` exits with 2 and a plain `dotnet test` records nothing. Everything then runs once more: the changed `notaro.yaml` is a file that counts, and without one, the platform is no longer an input.
