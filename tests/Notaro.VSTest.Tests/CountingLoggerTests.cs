using System.Text;

using Microsoft.VisualStudio.TestPlatform.ObjectModel;
using Microsoft.VisualStudio.TestPlatform.ObjectModel.Client;
using Microsoft.VisualStudio.TestPlatform.ObjectModel.Logging;

using Notaro.Native;

namespace Notaro.VSTest.Tests;

public sealed class CountingLoggerTests
{
    [TestCase(false, false)]
    [TestCase(true, true)]
    public void Final_results_are_counted(bool aborted, bool expected)
    {
        string path = Path.Combine(TestContext.CurrentContext.WorkDirectory, $"{Guid.NewGuid():N}.json");
        var events = new Events();
        new CountingLogger().Initialize(events, new Dictionary<string, string?> { ["Result"] = Convert.ToHexString(Encoding.UTF8.GetBytes(path)) });
        foreach (TestOutcome outcome in new[] { TestOutcome.Passed, TestOutcome.Passed, TestOutcome.Failed, TestOutcome.Skipped, TestOutcome.None })
        {
            events.Raise(new TestResultEventArgs(new TestResult(new TestCase("a", new Uri("executor://x"), "x.dll")) { Outcome = outcome }));
        }

        Assert.That(File.Exists(path), Is.False, "nothing is final before the end");
        events.Raise(new TestRunCompleteEventArgs(null, false, aborted, null, null, TimeSpan.Zero));
        Assert.That(TestCounts.Read(path), Is.EqualTo(new TestCounts(2, 1, 2, expected)));
        File.Delete(path);
    }

    private sealed class Events : TestLoggerEvents
    {
#pragma warning disable CS0067 // The contract has more events than the logger uses.
        public override event EventHandler<TestRunMessageEventArgs>? TestRunMessage;
        public override event EventHandler<TestRunStartEventArgs>? TestRunStart;
        public override event EventHandler<TestResultEventArgs>? TestResult;
        public override event EventHandler<TestRunCompleteEventArgs>? TestRunComplete;
        public override event EventHandler<DiscoveryStartEventArgs>? DiscoveryStart;
        public override event EventHandler<TestRunMessageEventArgs>? DiscoveryMessage;
        public override event EventHandler<DiscoveredTestsEventArgs>? DiscoveredTests;
        public override event EventHandler<DiscoveryCompleteEventArgs>? DiscoveryComplete;
#pragma warning restore CS0067

        public void Raise(TestResultEventArgs e) => TestResult?.Invoke(this, e);

        public void Raise(TestRunCompleteEventArgs e) => TestRunComplete?.Invoke(this, e);
    }
}