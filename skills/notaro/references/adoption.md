<!-- Generated from docs/guide/adoption.md by .github/workflows/scripts/skill-references.py. Do not edit. -->

# Adopting Notaro

Notaro lets you choose where to reuse validation evidence and where to require a fresh execution. You do not have to accept local results in CI to benefit from it. Start with a policy that matches your trust boundary and the consequences of an incorrect reuse, then measure the benefit before expanding it.

## Choose an adoption model

| Model | Developer machines | Pull request CI | After merge | Release gate |
| --- | --- | --- | --- | --- |
| CI as producer | Reuse | Force | Force | Force |
| PR optimization | Reuse | Reuse | Force | Force |
| Release assurance | Reuse | Reuse | Reuse | Force |

These are examples, not built-in modes. Apply the policy to each validation you choose to manage with Notaro; the other checks continue to run as usual. Reuse means execute on a miss, not skip unconditionally. Force means execute even on a hit.

### CI as the producer of shared evidence

Keep the clean CI execution that you already rely on. CI always runs the validation with `notaro run --force -- COMMAND`. Trusted jobs publish the resulting evidence. Developers refresh the shared store and can reuse the results when their inputs match.

This also works if you do not want developers publishing evidence at all: restrict write access to the shared store to trusted CI jobs. Developers can still reuse their own local results. CI does not rely on evidence from their machines because it always forces execution.

This model saves developer time, not the execution time of those CI checks. It is a useful first step when the cost of a false green in CI is unacceptable.

### Optimize pull request validation

Allow PR jobs to reuse evidence from trusted producers (which can include developers, if your policy permits), and force a fresh execution on the merged revision. A PR can pass on earlier evidence, so this is not equivalent to requiring a fresh run before merging. A failure after merging can expose an incorrect reuse, but cannot undo the merge.

This is a way to reduce CI work during frequent pushes and PR iterations, while retaining fresh validation of the default branch. Keep untrusted PR jobs read-only and use trusted configuration.

### Require fresh execution before release

Allow reuse on PRs and on the default branch, but force the validations required for releasing on the exact revision to be released. This trades more reuse for a longer interval before a bad result might be detected. Do not release if the forced validation fails.

This is appropriate only where the risk of a false green during development is acceptable. A fresh release run does not retroactively validate every intermediate commit.

### Adopt selectively

You can combine these models for different validations. For example, reuse a deterministic lint check or selected unit tests on PRs, force environment-sensitive integration tests in CI, and run release qualification and checks against changing external data independently of reusable evidence.

The distinction is not the name of the test category: a unit test can depend on the machine, and an integration test can have fully controlled inputs. Consider determinism, the actual dependencies of the check, whether outputs are required and the cost of an incorrect result. See [checks that must run every time](ci.md#checks-that-must-run-every-time).

## Describe equivalent executions

There is a trade-off: the more context that affects the fingerprint, the fewer environments share evidence. Do not loosen a fingerprint merely to increase the hit rate.

- **Portable validation:** use the same command, working directory relative to the workspace root, source and all other relevant inputs across machines. The operating system need not be an input if the result genuinely does not depend on it.
- **Environment-sensitive validation:** include the platform, effective environment variables, installed tool versions, runner image identity or other relevant inputs as appropriate. For example, use the `platform` input for OS and architecture and an `executable` input for the actual tool version. Separate evidence for different environments is the correct outcome when their results are not interchangeable.
- **Unknown or changing dependencies:** if you cannot express the inputs reliably or control the execution environment, require fresh execution or leave the check outside Notaro.

By default, the Git input covers tracked and non-ignored files as they are on disk across the repository, not just the committed tree. It does not discover which files a validation actually reads, nor account for ignored files, platform, external services or tool versions. A code change elsewhere in the repository can therefore invalidate evidence even if it is unrelated to the test. Use [configuration](configuration.md#inputs) to declare additional inputs, or separate configurations for validations with different requirements.

An attestation is evidence of an earlier successful validation under declared inputs. It does not guarantee that the earlier producer ran in a clean environment, that the validator actually performed every intended check, or that its inputs were complete. Evidence is not signed. A match is not a security boundary: restrict who can publish and decide separately whether the validation itself must execute in CI.

## Apply the policy in your pipeline

For example, assuming Notaro and the validation tools are installed, use the same command on developer machines and in CI:

```sh
notaro refresh
notaro run -- npm run lint
```

In a trusted CI job that must execute regardless of any matching evidence, use these GitHub Actions steps after checkout and tool setup:

```yaml
- run: notaro refresh
- run: notaro run --force -- npm run lint
- run: notaro publish
  if: ${{ !cancelled() }}
```

For a trusted job that may reuse evidence, omit `--force`. For an untrusted job, grant only read access and omit the publish step. Publish in trusted jobs even after validation failures, so that invalidations of earlier successes reach the other consumers. Refer to [CI and sharing](ci.md) for the full setup and trust requirements.

With the native [.NET integration](dotnet.md), set `NOTARO_FORCE=true` when running a plain `dotnet test` in a lane that must execute. With the wrapped command, use `notaro run --force -- dotnet test`.

Neither a reused command nor its evidence restores any artifacts, builds or test reports. Force execution where these are required, or produce them separately.

## Start small and verify

1. Choose a validation with well-understood inputs and decide which producers and consumers you trust.
2. Run Notaro twice with unchanged inputs and confirm a reuse in the [report](commands.md#reports). Change a relevant input and confirm a fresh execution.
3. Start with the CI-as-producer model if you want to keep current CI execution guarantees. Only enable reuse in CI once the team has agreed which validations may be reused and at which gates.
4. Force fresh executions at the agreed gates and investigate failures on inputs that previously passed: they can indicate undeclared inputs, nondeterminism or unreliable evidence.
5. [Measure the impact](measuring.md) using your own workload before increasing the scope of reuse.

The goal is to eliminate redundant work without discarding the independent validation your project needs.
