# Protocol contracts

Language-independent contracts of Notaro 1.0.0. The [design specifications](../docs/design.md) define their semantics.

| Path | Content |
| --- | --- |
| `json/` | JSON Schemas (draft 2020-12) |
| `opencli/` | Command line of `notaro` |
| `proto/` | Protocol Buffers of the managed services |
| `vectors/` | Golden vectors every implementation must reproduce |
| `tools/verify-vectors.py` | Independent check of the vectors, using only the Python standard library |

Schemas describe shape. Rules a schema cannot express, such as unique part identities, duplicate properties or
numeric precision, are in the design documents and covered by the vectors.
