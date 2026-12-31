using System.Reflection;
using System.Text.Json.Nodes;
using Microsoft.Testing.Platform.Builder;
using Microsoft.Testing.Platform.Extensions;
using Microsoft.Testing.Platform.Extensions.Messages;
using Microsoft.Testing.Platform.Extensions.TestHost;
using Microsoft.Testing.Platform.Services;

namespace Notaro.Spike;

/// <summary>Registered in generated entry points through the documented TestingPlatformBuilderHook item. Observational only.</summary>
public static class BuilderHook
{
    public static void AddExtensions(ITestApplicationBuilder builder, string[] _)
    {
        string? part = Environment.GetEnvironmentVariable(Channel.PartVariable);
        Route route = Route.Decode(Environment.GetEnvironmentVariable(Route.Variable));
        // Standalone, only a module started by the launcher reports. Processes the tests start must not inherit its part.
        if (!route.Delegated && !(route.Standalone && part is not null)) return;
        Environment.SetEnvironmentVariable(Channel.PartVariable, null);
        Environment.SetEnvironmentVariable(Route.Variable, null);
        // Naive shortcut probe: leave before the platform starts, claiming success.
        if (Environment.GetEnvironmentVariable("NOTARO_SPIKE_PROBE") == "exit0") Environment.Exit(0);
        var counter = new CompositeExtensionFactory<Counter>(() => new Counter(route, part));
        builder.TestHost.AddDataConsumer(counter);
        builder.TestHost.AddTestSessionLifetimeHandler(counter);
    }
}

internal sealed class Counter(Route route, string? part) : IDataConsumer, ITestSessionLifetimeHandler
{
    private readonly Dictionary<string, TestNodeStateProperty> _final = [];

    public string Uid => "Notaro.Spike.Counter";
    public string Version => "0.0.1";
    public string DisplayName => "Notaro spike observer";
    public string Description => "Reports final statistics to the Notaro stub coordinator";
    public Type[] DataTypesConsumed => [typeof(TestNodeUpdateMessage)];
    public Task<bool> IsEnabledAsync() => Task.FromResult(true);

    public Task ConsumeAsync(IDataProducer dataProducer, IData value, CancellationToken cancellationToken)
    {
        if (value is TestNodeUpdateMessage { TestNode: var node } && node.Properties.SingleOrDefault<TestNodeStateProperty>() is { } state
            && state is not (InProgressTestNodeStateProperty or DiscoveredTestNodeStateProperty))
            lock (_final) _final[node.Uid.Value] = state;
        return Task.CompletedTask;
    }

    public Task OnTestSessionStartingAsync(ITestSessionContext context) => Task.CompletedTask;

    public Task OnTestSessionFinishingAsync(ITestSessionContext context)
    {
        int passed = _final.Values.Count(s => s is PassedTestNodeStateProperty);
        int skipped = _final.Values.Count(s => s is SkippedTestNodeStateProperty);
        route.Send(new JsonObject
        {
            ["type"] = "complete", ["id"] = part,
            ["module"] = Assembly.GetEntryAssembly()?.GetName().Name,
            ["total"] = _final.Count, ["failed"] = _final.Count - passed - skipped, ["skipped"] = skipped,
            ["aborted"] = context.CancellationToken.IsCancellationRequested,
        });
        return Task.CompletedTask;
    }
}
