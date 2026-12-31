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