# Notaro guide

A successful validation leaves an **attestation** for a **fingerprint**: a digest of its identity and all configured inputs. Equal fingerprint means reuse, anything else means a fresh run. If the validator later fails with the same fingerprint, the evidence is removed.

Notaro is a platform, not a build system. You are responsible for configuring all relevant inputs, ensuring the validator does the intended work, and producing required artifacts. A match proves equivalence of the **declared** inputs, not that every dependency was declared.

To install the `notaro` command, see [installation](../installation.md). If it is installed as a [.NET tool](../installation.md#net-tool) of the repository, write `dotnet notaro` instead of `notaro`.

| Page | Content |
| --- | --- |
| [Adopting Notaro](adoption.md) | Choose where to reuse evidence and where to require fresh validation |
| [Commands and results](commands.md) | Commands, options, exit codes, reports |
| [Configuration](configuration.md) | Inputs, variables, aliases, reuse of whole commands |
| [.NET tests](dotnet.md) | Packages, solution hook, opt-outs |
| [CI and sharing](ci.md) | Publishing, read-only jobs, trust |
| [Providers](providers.md) | Own inputs and stores |
| [Measuring the impact](measuring.md) | Decide whether to adopt Notaro |
| [Troubleshooting](troubleshooting.md) | Unexpected runs, diagnostics, recovery |
