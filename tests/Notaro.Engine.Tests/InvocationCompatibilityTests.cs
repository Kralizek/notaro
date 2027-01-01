using Google.Protobuf;

using Notaro.Invocations;
using Notaro.Json;
using Notaro.Native;
using Notaro.Protocols.Provider.V1;

using Old = Notaro.Engine.Tests.BeforeDiagnostics;
using Proto = Notaro.Protocols.Invocation.V1;

namespace Notaro.Engine.Tests;

/// <summary>Integrations and executables from before the diagnostics speak the same protocol version.</summary>
public sealed class InvocationCompatibilityTests
{
    private static readonly Protocols.Provider.V1.ValidationPart s_part = new() { Validation = "test:a", WorkingDirectory = "a", AttestationEnabled = true };
    private static readonly Proto.Diagnostic s_diagnostic = new() { Code = "x.why", Severity = Proto.DiagnosticSeverity.Warning, Message = "Because" };

    [Test]
    public void An_older_coordinator_reads_everything_except_the_diagnostics()
    {
        var declare = Old.DeclareRequest.Parser.ParseFrom(new Proto.DeclareRequest { Complete = true, Parts = { new Proto.DeclaredPart { PartId = "1", Part = s_part } }, Diagnostics = { s_diagnostic } }.ToByteArray());
        Assert.That((declare.Complete, declare.Parts.Single().PartId, declare.Parts.Single().Part), Is.EqualTo((true, "1", s_part)));

        var begin = Old.BeginRequest.Parser.ParseFrom(new Proto.BeginRequest { PartId = "1", Part = s_part, Partial = false, ReuseAllowed = true, EvidenceEligible = true, Diagnostics = { s_diagnostic } }.ToByteArray());
        Assert.That((begin.PartId, begin.Part, begin.HasPartial, begin.Partial, begin.ReuseAllowed, begin.EvidenceEligible), Is.EqualTo(("1", s_part, true, false, true, true)));

        var complete = Old.CompleteRequest.Parser.ParseFrom(new Proto.CompleteRequest { ExecutionId = "e", Outcome = Proto.ExecutionOutcome.Succeeded, SuccessAttestationAllowed = false, Diagnostics = { s_diagnostic } }.ToByteArray());
        Assert.That((complete.ExecutionId, complete.Outcome, complete.HasSuccessAttestationAllowed, complete.SuccessAttestationAllowed), Is.EqualTo(("e", 1, true, false)));
    }

    [Test]
    public void Requests_of_an_older_integration_have_no_diagnostics()
    {
        Assert.That(Proto.DeclareRequest.Parser.ParseFrom(new Old.DeclareRequest { Complete = true }.ToByteArray()), Is.EqualTo(new Proto.DeclareRequest { Complete = true }));
        Assert.That(Proto.BeginRequest.Parser.ParseFrom(new Old.BeginRequest { PartId = "1", Part = s_part, Partial = true, ReuseAllowed = false, EvidenceEligible = false }.ToByteArray()),
            Is.EqualTo(new Proto.BeginRequest { PartId = "1", Part = s_part, Partial = true, ReuseAllowed = false, EvidenceEligible = false }));
        Assert.That(Proto.CompleteRequest.Parser.ParseFrom(new Old.CompleteRequest { ExecutionId = "e", Outcome = 1, SuccessAttestationAllowed = true }.ToByteArray()),
            Is.EqualTo(new Proto.CompleteRequest { ExecutionId = "e", Outcome = Proto.ExecutionOutcome.Succeeded, SuccessAttestationAllowed = true }));
    }

    [Test]
    public void A_session_of_another_version_names_the_cause()
    {
        string directory = Directory.CreateTempSubdirectory("notaro-session-").FullName;
        try
        {
            File.WriteAllText(Path.Combine(directory, "session-old.json"), """{"version":1,"entry":"/a","startupDirectory":"/","obstacle":null,"planObstacle":null,"parts":[]}""");
            Assert.That(() => NativeSession.ReadAll(directory), Throws.InstanceOf<NotaroException>().With.Message.Contains("Use the same version for all"));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Test]
    public void A_session_keeps_why_an_observation_failed()
    {
        var part = new ValidationPart(new ValidationIdentity("test:a"), null, new PortablePath("a"), true);
        SessionPart read = NativeSession.ReadPart(CanonicalJson.Parse(ByteString.CopyFromUtf8(NativeSession.WritePart(
            new SessionPart("k", "1", part, new CaptureResult(null, new NotaroException(DiagnosticCodes.ProviderFailed, "It broke.")), false)).ToJsonString()).Span));
        Assert.That((read.Part, read.Captured?.Observation, read.Captured?.Failure?.Code, read.Captured?.Failure?.Message), Is.EqualTo((part, (object?)null, DiagnosticCodes.ProviderFailed, "It broke.")));
    }
}