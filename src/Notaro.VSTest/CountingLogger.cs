using System.Security.Cryptography;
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

        // The command line is what VSTest really got, whatever the build has described before.
        object? started = DescribeStart(Environment.GetCommandLineArgs());
        string path = Encoding.UTF8.GetString(Convert.FromHexString(encoded));
        events.TestResult += (_, e) => Interlocked.Increment(ref e.Result.Outcome is TestOutcome.Passed ? ref _passed : ref e.Result.Outcome is TestOutcome.Failed ? ref _failed : ref _skipped);
        events.TestRunComplete += (_, e) =>
        {
            try
            {
                string text = JsonSerializer.Serialize(new { passed = _passed, failed = _failed, skipped = _skipped, started, aborted = e.IsAborted || e.IsCanceled || e.Error is not null });
                File.WriteAllText(path + ".tmp", text);
                File.Move(path + ".tmp", path, overwrite: true);
            }
            catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
            {
                // A missing file means that nothing can be recorded.
            }
        };
    }

    /// <summary>Notaro.Build reads it as StartedSettings. Null when the file cannot be read.</summary>
    internal static object? DescribeStart(string[] arguments)
    {
        int end = Array.IndexOf(arguments, "--");
        string[] options = end < 0 ? arguments : arguments[..end];
        string? file = options.LastOrDefault(static a => Is(a, "--settings:"))?["--settings:".Length..];
        try
        {
            return new
            {
                runSettings = file is null ? null : Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file))),
                inline = end < 0 ? "" : string.Join(';', arguments[(end + 1)..]),
                selects = options.Any(static a => Is(a, "--testCaseFilter:") || Is(a, "--tests:") || Is(a, "--listTests")),
            };
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }

        static bool Is(string argument, string option) => argument.StartsWith(option, StringComparison.OrdinalIgnoreCase);
    }
}