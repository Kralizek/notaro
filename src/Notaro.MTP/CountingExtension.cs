using System.Globalization;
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
    private const string HostControllerOption = "--internal-testhostcontroller-pid";

    internal const string Variable = "NOTARO_MTP_RESULT";

    public static void AddExtensions(ITestApplicationBuilder builder, string[] arguments)
    {
        if (Environment.GetEnvironmentVariable(Variable) is not { Length: > 0 } given)
        {
            return;
        }

        (string? path, bool keep) = Claim(given, arguments, Environment.ProcessId);
        Environment.SetEnvironmentVariable(Variable, keep ? path : null);
        if (path is null)
        {
            return;
        }

        var extension = new CompositeExtensionFactory<CountingExtension>(() => new CountingExtension(path));
        builder.TestHost.AddDataConsumer(extension);
        builder.TestHost.AddTestSessionLifetimeHandler(extension);
    }

    /// <summary>
    /// Decides whether this process may report the result of the module that the launcher started. Some options, such as
    /// '--report-trx', make the module start its test host as a child. It is not known yet whether that will happen, so the module
    /// binds the file to its own process ID and keeps the variable until its tests start. Only the host whose controller is that
    /// process accepts it. The attempts of '--retry-failed-tests' have no controller, so none of them reports for the module.
    /// </summary>
    /// <returns>The file, or null, and whether a child may still need it. The launcher reads only the file of the process it started.</returns>
    internal static (string? Path, bool Keep) Claim(string given, string[] arguments, int process)
    {
        bool isBound = !given.EndsWith(".json", StringComparison.Ordinal);
        int option = Array.IndexOf(arguments, HostControllerOption);
        return option < 0 ? isBound ? (null, false) : (string.Create(CultureInfo.InvariantCulture, $"{given}.{process}"), true)
            : isBound && option + 1 < arguments.Length && given.EndsWith($".json.{arguments[option + 1]}", StringComparison.Ordinal) ? (given, false)
            : (null, false);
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

    public Task OnTestSessionStartingAsync(ITestSessionContext context)
    {
        // The tests run in this process, and a module that they start themselves is not this one.
        Environment.SetEnvironmentVariable(TestingPlatformBuilderHook.Variable, null);
        return Task.CompletedTask;
    }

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