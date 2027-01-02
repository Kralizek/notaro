# Notaro (notaro)

Installs the `notaro` command in a Dev Container, from a GitHub release and after checking its SHA-256.

```json
"features": {
  "ghcr.io/kralizek/notaro/notaro:1": { "version": "1.0.0-alpha.1" }
}
```

The feature has its own version: `:1` is the installer, and the option `version` is the Notaro that it installs.

| Option | Default | Description |
| --- | --- | --- |
| `version` | None, it is required | An exact [released version](https://github.com/Kralizek/notaro/releases) of Notaro, without `v` |
| `sha256` | Downloaded from the same release | Expected SHA-256 of the archive for this architecture |

It supports x64 and arm64 images with glibc 2.34 or later, such as Ubuntu 22.04 and Debian 12. In Debian and Ubuntu images it also installs `curl`, `ca-certificates` and `openssl` if they are missing; other images must provide them. It adds no configuration, hooks or credentials, and never runs or publishes anything.

See [installation](https://github.com/Kralizek/notaro/blob/master/docs/installation.md) and [CI and sharing](https://github.com/Kralizek/notaro/blob/master/docs/guide/ci.md).
