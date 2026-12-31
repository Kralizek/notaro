using Notaro.Native.Tests;

namespace Notaro.VSTest.Tests;

[Parallelizable(ParallelScope.Children)]
public sealed class VSTestIntegrationTests
{
    [Test]
    public async Task Evidence_replaces_only_unchanged_successes([Values(10, 11)] int sdk)
    {
        using var sandbox = new NativeSandbox(sdk, mtp: false);
        await NativeContract.AssertEvidenceReplacesOnlyUnchangedSuccesses(sandbox);
    }
}