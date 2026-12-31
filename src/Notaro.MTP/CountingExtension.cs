using System.Text.Json;

using Microsoft.Testing.Platform.Builder;
using Microsoft.Testing.Platform.Extensions;
using Microsoft.Testing.Platform.Extensions.Messages;
using Microsoft.Testing.Platform.Extensions.TestHost;
using Microsoft.Testing.Platform.Services;

namespace Notaro.MTP;

/// <summary>Called by the generated entry point of a test module. Not meant to be called by other code.</summary>
public static class TestingPlatformBuilderHook
{
    private const string Variable = "NOTARO_MTP_RESULT";

    public static void AddExtensions(ITestApplicationBuilder builder, string[] arguments)
    {
        if (Environment.GetEnvironmentVariable(Variable) is not { Length: > 0 } path)
        {
            return;
        }

        // A module that the tests start themselves is not this one.
        Environment.SetEnvironmentVariable(Variable, null);
        var extension = new CompositeExtensionFactory<CountingExtension>(() => new CountingExtension(path));
        builder.TestHost.AddDataConsumer(extension);
        builder.TestHost.AddTestSessionLifetimeHandler(extension);
    }
}

/// <summary>Counts final results and writes them to a private file. It never decides anything.</summary>
internal sealed class CountingExtension(string path) : IDataConsumer, ITestSessionLifetimeHandler
{
    private readonly Dictionary<string, TestNodeStateProperty> _final = [];

    public string Uid => "Notaro.Counts";

    public string Version => "1";

    public string DisplayName => "Notaro";

    public string Description => "Reports the number of passed, failed and skipped tests to Notaro.";

    public Type[] DataTypesConsumed => [typeof(TestNodeUpdateMessage)];

    public Task<bool> IsEnabledAsync() => Task.FromResult(true);

    public Task ConsumeAsync(IDataProducer dataProducer, IData value, CancellationToken cancellationToken)
    {
        if (value is TestNodeUpdateMessage { TestNode: var node } && node.Properties.SingleOrDefault<TestNodeStateProperty>() is { } state
            && state is not (InProgressTestNodeStateProperty or DiscoveredTestNodeStateProperty))
        {
            lock (_final)
            {
                // The rows of a data-driven test can share one ID, so a result never hides a worse one.
                if (!_final.TryGetValue(node.Uid.Value, out TestNodeStateProperty? known) || Severity(state) > Severity(known))
                {
                    _final[node.Uid.Value] = state;
                }
            }
        }

        return Task.CompletedTask;
    }

    private static int Severity(TestNodeStateProperty state) => state switch { PassedTestNodeStateProperty => 0, SkippedTestNodeStateProperty => 1, _ => 2 };

    public Task OnTestSessionStartingAsync(ITestSessionContext context) => Task.CompletedTask;

    public Task OnTestSessionFinishingAsync(ITestSessionContext context)
    {
        try
        {
            lock (_final)
            {
                int passed = _final.Values.Count(static s => s is PassedTestNodeStateProperty), skipped = _final.Values.Count(static s => s is SkippedTestNodeStateProperty);
                string text = JsonSerializer.Serialize(new { passed, failed = _final.Count - passed - skipped, skipped, aborted = context.CancellationToken.IsCancellationRequested });
                File.WriteAllText(path + ".tmp", text);
                File.Move(path + ".tmp", path, overwrite: true);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // A missing file means that nothing can be recorded.
        }

        return Task.CompletedTask;
    }
}