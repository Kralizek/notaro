using System.Text;
using System.Text.Json;

using Microsoft.VisualStudio.TestPlatform.ObjectModel;
using Microsoft.VisualStudio.TestPlatform.ObjectModel.Client;

namespace Notaro.VSTest;

/// <summary>
/// Counts what VSTest considers final and writes it to a private file. It runs inside vstest.console, so it has no
/// dependencies and never decides anything.
/// </summary>
[FriendlyName("notaro"), ExtensionUri("logger://notaro/counts/v1")]
public sealed class CountingLogger : ITestLoggerWithParameters
{
    private int _passed, _failed, _skipped;

    public void Initialize(TestLoggerEvents events, string testRunDirectory)
    {
        // Without the parameter of the integration there is nobody to report to.
    }

    public void Initialize(TestLoggerEvents events, Dictionary<string, string?> parameters)
    {
        if (!parameters.TryGetValue("Result", out string? encoded) || encoded is null)
        {
            return;
        }

        string path = Encoding.UTF8.GetString(Convert.FromHexString(encoded));
        events.TestResult += (_, e) => Interlocked.Increment(ref e.Result.Outcome is TestOutcome.Passed ? ref _passed : ref e.Result.Outcome is TestOutcome.Failed ? ref _failed : ref _skipped);
        events.TestRunComplete += (_, e) =>
        {
            try
            {
                string text = JsonSerializer.Serialize(new { passed = _passed, failed = _failed, skipped = _skipped, aborted = e.IsAborted || e.IsCanceled || e.Error is not null });
                File.WriteAllText(path + ".tmp", text);
                File.Move(path + ".tmp", path, overwrite: true);
            }
            catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
            {
                // A missing file means that nothing can be recorded.
            }
        };
    }
}