using System.Reflection;

using Notaro.Build;
using Notaro.Invocations;
using Notaro.Native;

using Proto = Notaro.Protocols.Invocation.V1;

namespace Notaro.VSTest.Tests;

public sealed class DotnetDiagnosticsTests
{
    private static Diagnostic[] About(TestCounts? counts, bool allowSkipped = false, Proto.DecisionReason reason = Proto.DecisionReason.NotVerified, NativeProcess process = NativeProcess.Succeeded)
        => [.. DotnetDiagnostics.AboutResult(new Proto.BeginResponse { Reason = reason }, counts, TestCounts.Conclude("e", counts, process, allowSkipped))];

    [Test]
    public void Skipped_tests_are_counted_when_they_are_the_reason()
    {
        Diagnostic several = About(new TestCounts(3, 0, 1200, false)).Single();
        Assert.That((several.Code, several.Severity), Is.EqualTo((DotnetDiagnostics.TestsSkipped, DiagnosticSeverity.Warning)));
        Assert.That(several.Message, Does.Contain("1200 tests were skipped").And.Contain("NotaroAllowSkippedTests=true").And.Contain("only if its inputs cover"));
        Assert.That(About(new TestCounts(1, 0, 1, false), reason: Proto.DecisionReason.Forced).Single().Message, Does.Contain("1 test was skipped"));
        Assert.That(About(new TestCounts(0, 0, 2, false), allowSkipped: true).Single().Message, Does.Contain("2 tests were skipped and none passed").And.Not.Contain("NotaroAllowSkippedTests"));
    }

    [Test]
    public void Skipped_tests_are_not_mentioned_when_something_else_is_the_reason()
    {
        var skipped = new TestCounts(3, 0, 1, false);
        Assert.That(About(skipped, allowSkipped: true), Is.Empty);
        Assert.That(About(new TestCounts(3, 1, 1, false), process: NativeProcess.Failed), Is.Empty);
        Assert.That(About(null), Is.Empty);
        foreach (Proto.DecisionReason reason in new[] { Proto.DecisionReason.AttestationDisabled, Proto.DecisionReason.Partial, Proto.DecisionReason.NotEligible })
        {
            Assert.That(About(skipped, reason: reason), Is.Empty);
        }
    }

    [TestCase(0, DotnetDiagnostics.ResultUnavailable)]
    [TestCase(2, DotnetDiagnostics.ResultUnavailable)]
    [TestCase(7, DotnetDiagnostics.RunAborted)]
    public void A_missing_result_is_not_called_an_abort_unless_it_was_one(int exitCode, string code)
    {
        NativeProcess process = exitCode switch { 0 => NativeProcess.Succeeded, 2 => NativeProcess.Failed, _ => NativeProcess.Unexplained };
        Diagnostic told = DotnetDiagnostics.AboutMissingResult(new Proto.BeginResponse { Reason = Proto.DecisionReason.NotVerified }, null, exitCode, process).Single();
        Assert.That(told.Code, Is.EqualTo(code));
        Assert.That(told.Message, Does.Contain($"exit code {exitCode}"));
        Assert.That(DotnetDiagnostics.AboutMissingResult(new Proto.BeginResponse { Reason = Proto.DecisionReason.Partial }, null, exitCode, process), Is.Empty);
        Assert.That(DotnetDiagnostics.AboutMissingResult(new Proto.BeginResponse(), new TestCounts(1, 0, 0, false), 0, NativeProcess.Succeeded), Is.Empty);
    }

    [TestCase("--filter", "'--filter'")]
    [TestCase("@secret/path.rsp", "a response file")]
    [TestCase("a filter in the run settings", "a filter in the run settings")]
    public void A_partial_run_names_the_option(string reason, string expected) => Assert.That(DotnetDiagnostics.Partial(reason).Message, Does.Contain($"because {expected} can"));

    [Test]
    public void Codes_are_in_the_namespace_of_the_integrations_and_survive_the_transport()
    {
        string[] codes = [.. typeof(DotnetDiagnostics).GetFields(BindingFlags.Public | BindingFlags.Static).Where(static f => f.IsLiteral).Select(static f => (string)f.GetRawConstantValue()!)];
        Assert.That(codes, Is.Not.Empty.And.Unique.And.All.StartsWith("dotnet."));
        foreach (string code in codes)
        {
            var sent = new Diagnostic(code, DiagnosticSeverity.Warning, "x");
            Assert.That(IntegrationDiagnostics.Read(IntegrationDiagnostics.Write(sent), null), Is.EqualTo(sent with { FromIntegration = true }));
        }
    }
}