# Security policy

## Supported versions

The latest release receives security fixes.

## Reporting a vulnerability

Please do not report vulnerabilities in public issues or pull requests. Use [private vulnerability reporting](https://github.com/Kralizek/notaro/security/advisories/new) and include the version, the configuration, steps to reproduce and the expected impact. Leave out live credentials and personal data. If the form is unavailable, contact the maintainer through their GitHub profile without details.

Notaro is maintained in spare time. Expect a first answer within a few business days.

## What Notaro does not protect against

Evidence is trusted, not authenticated: whoever can write to a store can claim any success, and the attester in a record is only a claim. This is a [documented design decision](docs/design/trust.md) and not a vulnerability. Never give publishing credentials to a job that runs untrusted code.
