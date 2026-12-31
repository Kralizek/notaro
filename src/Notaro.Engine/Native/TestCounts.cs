using System.Text.Json;
using System.Text.Json.Nodes;

using Google.Protobuf;

using Notaro.Json;

using Proto = Notaro.Protocols.Invocation.V1;

namespace Notaro.Native;

internal enum NativeProcess
{
    Succeeded,
    Failed,

    /// <summary>It ended in a way that says nothing about the tests.</summary>
    Unexplained,
}

/// <summary>What an observer inside the test platform counted. A missing file means that the run did not end normally.</summary>
internal sealed record TestCounts(int Passed, int Failed, int Skipped, bool Aborted)
{
    public static TestCounts? Read(string path)
    {
        if (!File.Exists(path))
        {
            return null;
        }

        JsonElement json = CanonicalJson.Parse(File.ReadAllBytes(path));
        int Count(string name) => json.Required(name, DiagnosticCodes.InvocationProtocol).GetInt32();
        return new TestCounts(Count("passed"), Count("failed"), Count("skipped"), json.RequiredBoolean("aborted", DiagnosticCodes.InvocationProtocol));
    }

    /// <param name="allowSkipped">The project accepts that some of its tests are skipped. At least one must still have passed.</param>
    public static Proto.CompleteRequest Conclude(string executionId, TestCounts? counts, NativeProcess process, bool allowSkipped)
    {
        var request = new Proto.CompleteRequest
        {
            ExecutionId = executionId,
            Outcome = counts is null or { Aborted: true } || process == NativeProcess.Unexplained ? Proto.ExecutionOutcome.Aborted
                : counts.Failed > 0 ? Proto.ExecutionOutcome.Failed
                : counts.Passed + counts.Skipped == 0 ? Proto.ExecutionOutcome.NoTests
                : process == NativeProcess.Succeeded ? Proto.ExecutionOutcome.Succeeded
                : Proto.ExecutionOutcome.Aborted,
            SuccessAttestationAllowed = counts is { Passed: > 0, Failed: 0 } && (counts.Skipped == 0 || allowSkipped),
        };
        if (counts is not null)
        {
            request.DataJson = ByteString.CopyFromUtf8(new JsonObject { ["passed"] = counts.Passed, ["failed"] = counts.Failed, ["skipped"] = counts.Skipped }.ToJsonString());
        }

        return request;
    }
}