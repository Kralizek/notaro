# Notaro (notaro)

Installs the `notaro` command in a Dev Container, from a GitHub release and after checking its SHA-256.

```json
"features": {
  "ghcr.io/kralizek/notaro/notaro:1.0.0-alpha.1": {}
}
```

| Option | Default | Description |
| --- | --- | --- |
| `version` | The version of the feature | An exact released version, without `v` |
| `sha256` | Checksums of the release | Expected SHA-256 of the archive for this architecture |

It supports x64 and arm64 images with glibc 2.34 or later, such as Ubuntu 22.04 and Debian 12. In Debian and Ubuntu images it also installs `curl`, `ca-certificates` and `openssl` if they are missing; other images must provide them. It adds no configuration, hooks or credentials, and never runs or publishes anything.

See [installation](https://github.com/Kralizek/notaro/blob/master/docs/installation.md) and [CI and sharing](https://github.com/Kralizek/notaro/blob/master/docs/guide/ci.md).
