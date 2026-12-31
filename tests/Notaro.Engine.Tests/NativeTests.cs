using Notaro.Native;

using Proto = Notaro.Protocols.Invocation.V1;

namespace Notaro.Engine.Tests;

public sealed class NativeTests
{
    [TestCase(2, 0, 0, NativeProcess.Succeeded, Proto.ExecutionOutcome.Succeeded, true)]
    [TestCase(2, 0, 1, NativeProcess.Succeeded, Proto.ExecutionOutcome.Succeeded, false)]
    [TestCase(0, 0, 2, NativeProcess.Succeeded, Proto.ExecutionOutcome.Succeeded, false)]
    [TestCase(0, 0, 0, NativeProcess.Succeeded, Proto.ExecutionOutcome.NoTests, false)]
    [TestCase(0, 0, 0, NativeProcess.Failed, Proto.ExecutionOutcome.NoTests, false)]
    [TestCase(1, 1, 1, NativeProcess.Failed, Proto.ExecutionOutcome.Failed, false)]
    [TestCase(1, 1, 0, NativeProcess.Succeeded, Proto.ExecutionOutcome.Failed, false)]
    [TestCase(2, 0, 0, NativeProcess.Failed, Proto.ExecutionOutcome.Aborted, true)]
    [TestCase(1, 1, 0, NativeProcess.Unexplained, Proto.ExecutionOutcome.Aborted, false)]
    public void Counts_and_process_result_decide_together(int passed, int failed, int skipped, object process, object outcome, bool allowed)
    {
        Proto.CompleteRequest request = TestCounts.Conclude("e", new TestCounts(passed, failed, skipped, false), (NativeProcess)process, allowSkipped: false);
        Assert.That((request.Outcome, request.SuccessAttestationAllowed), Is.EqualTo(((Proto.ExecutionOutcome)outcome, allowed)));
    }

    [Test]
    public void Accepted_skipped_tests_still_need_one_that_passed()
    {
        static bool Allowed(int passed) => TestCounts.Conclude("e", new TestCounts(passed, 0, 2, false), NativeProcess.Succeeded, allowSkipped: true).SuccessAttestationAllowed;
        Assert.That((Allowed(1), Allowed(0)), Is.EqualTo((true, false)));
    }

    [Test]
    public void Without_final_counts_nothing_is_definitive()
    {
        Assert.That(TestCounts.Conclude("e", null, NativeProcess.Succeeded, false).Outcome, Is.EqualTo(Proto.ExecutionOutcome.Aborted));
        Assert.That(TestCounts.Conclude("e", new TestCounts(1, 1, 0, Aborted: true), NativeProcess.Failed, false).Outcome, Is.EqualTo(Proto.ExecutionOutcome.Aborted));
    }
}