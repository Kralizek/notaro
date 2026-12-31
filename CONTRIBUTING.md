# Contributing

Contributions are welcome. Please open an issue first for anything beyond a small fix, so that we can agree on the approach.

- [Local development](docs/development.md) describes the dev container and its tools.
- The [design](docs/design.md) defines behavior, and the [acceptance scenarios](docs/acceptance.md) show it. Change them together with the code.
- Run the checks below before opening a pull request. Keep each pull request to one logical change.

```sh
dotnet format --verify-no-changes
dotnet build --warnaserror
dotnet test
python3 protocols/tools/verify-vectors.py
python3 regression/run.py            # acceptance scenarios, see regression/README.md
```

Describe consumer-visible changes in `CHANGELOG.md` under `## Unreleased`. Automated coding agents also follow [AGENTS.md](AGENTS.md).
