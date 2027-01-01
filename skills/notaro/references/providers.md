# Own inputs and stores

First check whether a built-in input is enough: `environment` for variables, or `executable` for a command that prints the relevant value.

| Kind | Process | Use for |
| --- | --- | --- |
| `plugin` | One per request: JSON on standard input, JSON on standard output | Most cases |
| `service` | One per invocation: gRPC over a Unix socket | Slow starts, connections |

```yaml
inputs:
  source: { kind: git }
  schema:
    kind: plugin
    settings:
      command: [python3, tools/schema-version.py]
```

A complete input plugin:

```python
import hashlib, json, pathlib, sys

request = json.load(sys.stdin)  # {"version":1,"operation":"getContribution","validation":{...},"context":{...}}
digest = hashlib.sha256(pathlib.Path("schema.sql").read_bytes()).hexdigest()
json.dump({"version": 1, "value": digest, "provenance": {"identity": "schema-version", "version": "1"}}, sys.stdout)
```

- Print exactly one JSON document. Everything else goes to standard error.
- Exit with a code other than 0 if the value cannot be determined. Never invent one. `null` is a value like any other.
- The value must depend on the situation only, not on time or order. The provenance is recorded, but does not count.
- Numbers must be exact in IEEE 754 double precision. Use strings for large integers.
- The default working directory is the folder of `notaro.yaml`.

## Stores

A store keeps at most one record per fingerprint and answers `find`, `put` and `remove`. The difficult part is `observedRevision`: a success that has not seen a failure must not replace it. A `put` with an outdated revision answers `superseded`; a `remove` always takes effect. `refresh` and `publish` may answer `notSupported`.

Contracts, which are normative: [plugin.schema.json](https://github.com/Kralizek/notaro/blob/master/protocols/json/plugin.schema.json), [record.schema.json](https://github.com/Kralizek/notaro/blob/master/protocols/json/record.schema.json), [provider.proto](https://github.com/Kralizek/notaro/blob/master/protocols/proto/notaro/provider/v1/provider.proto), with the [plugin](https://github.com/Kralizek/notaro/blob/master/docs/design/plugin-protocol.md) and [service](https://github.com/Kralizek/notaro/blob/master/docs/design/service-protocol.md) rules. Working examples in Python and TypeScript are in [regression/providers](https://github.com/Kralizek/notaro/tree/master/regression/providers).
