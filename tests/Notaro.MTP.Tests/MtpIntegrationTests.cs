using Notaro.MTP.Launcher;
using Notaro.Native.Tests;

namespace Notaro.MTP.Tests;

[Parallelizable(ParallelScope.Children)]
public sealed class MtpIntegrationTests
{
    [Test]
    public async Task Evidence_replaces_only_unchanged_successes([Values(10, 11)] int sdk)
    {
        using var sandbox = new NativeSandbox(sdk, mtp: true);
        await NativeContract.AssertEvidenceReplacesOnlyUnchangedSuccesses(sandbox);
    }

    [TestCase("--server dotnettestcli --dotnet-test-pipe p --no-banner --results-directory x", false)]
    [TestCase("--dotnet-test-pipe p --filter-method A", true)]
    [TestCase("--minimum-expected-tests 2", true)]
    [TestCase("@more.rsp", true)]
    [TestCase("--report-trx --report-trx-filename x --crashdump --crashdump-type Mini --crashdump-filename y", false)]
    [TestCase("--report-trx --report-trx-filename=x --results-directory:y --crashdump", false)]
    [TestCase("--report-trx-filename=x --filter-method A", true)]
    [TestCase("--report-trx=x", true)]
    [TestCase("--hangdump", true)]
    [TestCase("--retry-failed-tests 2", true)]
    public void Only_known_arguments_of_the_sdk_are_harmless(string line, bool foreign) => Assert.That(SdkArguments.FindForeign(line.Split(' ')) is not null, Is.EqualTo(foreign));

    [Test]
    public void The_pipe_of_the_sdk_is_found() => Assert.That((SdkArguments.GetPipe(["--dotnet-test-pipe", "p"]), SdkArguments.GetPipe([])), Is.EqualTo(("p", (string?)null)));
}