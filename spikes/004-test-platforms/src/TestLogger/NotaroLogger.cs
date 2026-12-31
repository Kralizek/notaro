using System.Text.Json.Nodes;
using Microsoft.VisualStudio.TestPlatform.ObjectModel;
using Microsoft.VisualStudio.TestPlatform.ObjectModel.Client;

namespace Notaro.Spike;

/// <summary>Purely observational: reports the statistics VSTest itself considers final.</summary>
[FriendlyName("notaro-spike"), ExtensionUri("logger://notaro/spike/v1")]
public sealed class NotaroLogger : ITestLoggerWithParameters
{
    private int _passed, _failed, _skipped;

    public void Initialize(TestLoggerEvents events, string testRunDirectory) => Initialize(events, new Dictionary<string, string?>());

    public void Initialize(TestLoggerEvents events, Dictionary<string, string?> parameters)
    {
        string? id = parameters.GetValueOrDefault("Part");
        Route route = Route.Decode(parameters.GetValueOrDefault("Route"));
        events.TestResult += (_, e) =>
        {
            switch (e.Result.Outcome)
            {
                case TestOutcome.Passed: Interlocked.Increment(ref _passed); break;
                case TestOutcome.Failed: Interlocked.Increment(ref _failed); break;
                default: Interlocked.Increment(ref _skipped); break;
            }
        };
        events.TestRunComplete += (_, e) =>
        {
            JsonObject? reply = route.Send(new JsonObject
            {
                ["type"] = "complete", ["id"] = id,
                ["total"] = _passed + _failed + _skipped, ["failed"] = _failed, ["skipped"] = _skipped,
                ["aborted"] = e.IsAborted || e.IsCanceled, ["error"] = e.Error?.Message,
            });
            if (reply is null && route.Error is { } why) Console.WriteLine($"Notaro: warning: the outcome could not be recorded ({why})");
        };
    }
}
