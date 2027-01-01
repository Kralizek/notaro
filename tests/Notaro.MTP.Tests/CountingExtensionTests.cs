using Microsoft.Testing.Platform.Extensions.Messages;
using Microsoft.Testing.Platform.Services;
using Microsoft.Testing.Platform.TestHost;

using Notaro.Native;

namespace Notaro.MTP.Tests;

public class CountingExtensionTests
{
    [Test]
    public async Task A_result_never_hides_a_worse_one_with_the_same_ID()
    {
        string path = Path.Combine(Directory.CreateTempSubdirectory("notaro-counts-").FullName, "result.json");
        var extension = new CountingExtension(path);
        await Report(extension, "rows", new FailedTestNodeStateProperty("no"), PassedTestNodeStateProperty.CachedInstance);
        await Report(extension, "partly skipped", new SkippedTestNodeStateProperty("no"), PassedTestNodeStateProperty.CachedInstance);
        await Report(extension, "plain", InProgressTestNodeStateProperty.CachedInstance, PassedTestNodeStateProperty.CachedInstance);

        await extension.OnTestSessionFinishingAsync(new Session());

        Assert.That(TestCounts.Read(path), Is.EqualTo(new TestCounts(1, 1, 1, false)));
    }

    [TestCase("/s/result-1.json", "", "/s/result-1.json.70", true, TestName = "The module binds the file to itself")]
    [TestCase("/s/result-1.json.50", "--report-trx --internal-testhostcontroller-pid 50", "/s/result-1.json.50", false, TestName = "The host of the module accepts it")]
    [TestCase("/s/result-1.json.50", "--report-trx --internal-testhostcontroller-pid 5", null, false, TestName = "The host of another controller does not")]
    [TestCase("/s/result-1.json.150", "--internal-testhostcontroller-pid 50", null, false, TestName = "The whole process ID counts")]
    [TestCase("/s/result-1.json", "--internal-testhostcontroller-pid 50", null, false, TestName = "A host never binds it")]
    [TestCase("/s/result-1.json.50", "--internal-testhostcontroller-pid", null, false, TestName = "A controller without a process")]
    [TestCase("/s/result-1.json.50", "--internal-retry-pipename p", null, false, TestName = "An attempt of a retry does not")]
    public void Only_the_module_and_its_own_host_report(string given, string arguments, string? path, bool keep)
        => Assert.That(TestingPlatformBuilderHook.Claim(given, arguments.Split(' ', StringSplitOptions.RemoveEmptyEntries), 70), Is.EqualTo((path, keep)));

    [Test]
    public async Task The_tests_cannot_see_where_the_result_belongs()
    {
        Environment.SetEnvironmentVariable(TestingPlatformBuilderHook.Variable, "x");
        await new CountingExtension("x").OnTestSessionStartingAsync(new Session());
        Assert.That(Environment.GetEnvironmentVariable(TestingPlatformBuilderHook.Variable), Is.Null);
    }

    private static async Task Report(CountingExtension extension, string id, params TestNodeStateProperty[] states)
    {
        foreach (TestNodeStateProperty state in states)
        {
            var node = new TestNode { Uid = id, DisplayName = id, Properties = new PropertyBag(state) };
            await extension.ConsumeAsync(null!, new TestNodeUpdateMessage(new SessionUid("s"), node), default);
        }
    }

    private sealed class Session : ITestSessionContext
    {
        public SessionUid SessionUid => new("s");

        public CancellationToken CancellationToken => default;
    }
}