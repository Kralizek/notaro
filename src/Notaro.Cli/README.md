# Notaro.Cli

The `notaro` command as a .NET tool. It skips a validation, such as tests, lint or an analysis, when evidence proves that it already
passed with the same inputs. It needs the .NET SDK 10 or later. Install it for a repository, with its version in the tool manifest:

```sh
dotnet new tool-manifest     # Only if the repository has none
dotnet tool install Notaro.Cli --version VERSION
dotnet notaro run -- npm run lint
```

Everybody else runs `dotnet tool restore` once after a checkout.

This package only names one package per platform, and .NET downloads the one that fits: `Notaro.Cli.linux-x64`,
`Notaro.Cli.linux-arm64`, `Notaro.Cli.win-x64` or `Notaro.Cli.osx-arm64`. Never install those directly. Each contains the same native
executable as the release on GitHub. Alpine Linux is not supported: the tool installs there, but does not start.

See [installation](https://github.com/Kralizek/notaro/blob/master/docs/installation.md#net-tool) for the limits of a global
installation on Windows, the [guide](https://github.com/Kralizek/notaro/blob/master/docs/guide/README.md) and
[the repository](https://github.com/Kralizek/notaro). Use the same version of all Notaro packages.
