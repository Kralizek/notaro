using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Text.Json.Nodes;

using Notaro.Configuration;

namespace Notaro.Invocations;

internal enum InvocationOutcome
{
    /// <summary>The validation has evidence, whether reused or fresh, or succeeded without creating any.</summary>
    Passed,
    Failed,
    Missing,
    InputsChanged,
    Completed,
    NotSupported,
    Error,
}

internal enum VerificationStatus { NotEvaluated, Verified, Missing, Disabled, Error }

internal enum ExecutionStatus { NotStarted, Reused, Succeeded, Failed, Aborted, NoTests, Incomplete }

internal enum EvidenceStatus { NotAttempted, Unchanged, Created, Invalidated, Superseded, InputsChanged, NotEligible, Error }

internal enum CompositionStatus { Registered, Unchanged, Superseded, InputsChanged, Incomplete, NotAttempted, Error }

internal enum DiagnosticSeverity { Info, Warning, Error }

internal enum Participation { None, Observed }

internal sealed record Diagnostic(string Code, DiagnosticSeverity Severity, string Message, string? PartId = null)
{
    /// <summary>Told by an integration. Then it only explains, whatever its severity, and no outcome depends on it.</summary>
    public bool FromIntegration { get; init; }
}

/// <summary>What happened to one validation. Verification, execution and evidence are independent facts.</summary>
internal sealed record ValidationNode(ValidationIdentity Identity, PortablePath WorkingDirectory, PortablePath? Target = null)
{
    /// <summary>Distinguishes real repeated executions of the same validation.</summary>
    public string? OccurrenceId { get; init; }
    public ValidationFingerprint? Fingerprint { get; init; }
    public VerificationStatus Verification { get; init; }
    public ExecutionStatus Execution { get; init; }
    public EvidenceStatus Evidence { get; init; }
    public CompositionStatus? Composition { get; init; }
    public Attestation? Attestation { get; init; }
    public ImmutableArray<ValidationNode> Parts { get; init; } = [];

    public static ValidationNode From(VerificationResult result, ValidationPart? part = null) => new(result.Validation.Identity, result.Context.WorkingDirectory, part?.Target ?? result.Validation.Target)
    {
        Fingerprint = result.Fingerprint,
        Verification = result.IsVerified ? VerificationStatus.Verified : VerificationStatus.Missing,
        Attestation = result.Outcome is AttestationFound found ? found.Attestation : null,
        Parts = result.Outcome is CompositeVerification composite
            ? [.. composite.Parts.Select(static p => p switch
            {
                EvaluatedPart e => From(e.Result, e.Part),
                DisabledPart d => new ValidationNode(d.Part.Validation, d.Part.WorkingDirectory, d.Part.Target) { Verification = VerificationStatus.Disabled },
            })]
            : [],
    };
}

/// <summary>The one result of an explicit invocation. The text and JSON output both come from it.</summary>
internal sealed record InvocationReport(string Operation, string InvocationId)
{
    public InvocationOutcome Outcome { get; init; }
    public int ExitCode { get; init; }
    public int? ChildExitCode { get; init; }
    public TimeSpan Duration { get; init; }
    public IntegrationPolicy Policy { get; init; }
    public Participation Participation { get; init; }
    public ValidationNode? Validation { get; init; }
    public ImmutableArray<Diagnostic> Diagnostics { get; init; } = [];

    public JsonObject ToJson()
    {
        var json = new JsonObject
        {
            ["version"] = 1,
            ["operation"] = Operation,
            ["invocationId"] = InvocationId,
            ["outcome"] = Name(Outcome),
            ["exitCode"] = ExitCode,
        };
        if (ChildExitCode is { } child)
        {
            json["childExitCode"] = child;
        }

        json["durationMs"] = Math.Max(0, (long)Duration.TotalMilliseconds);
        json["integration"] = new JsonObject { ["policy"] = Name(Policy), ["participation"] = Name(Participation) };
        if (Validation is { } validation)
        {
            json["validation"] = Write(validation);
        }

        json["diagnostics"] = new JsonArray([.. Diagnostics.Select(static d =>
        {
            var diagnostic = new JsonObject { ["code"] = d.Code, ["severity"] = Name(d.Severity), ["message"] = d.Message };
            if (d.PartId is { } part)
            {
                diagnostic["partId"] = part;
            }

            return (JsonNode)diagnostic;
        })]);
        return json;
    }

    /// <summary>Enum members are part of the machine contract, in camel case.</summary>
    public static string Name<T>(T value)
        where T : struct, Enum
    {
        string name = value.ToString();
        return char.ToLowerInvariant(name[0]) + name[1..];
    }

    private static JsonObject Write(ValidationNode node)
    {
        var json = new JsonObject { ["identity"] = node.Identity.Value, ["workingDirectory"] = node.WorkingDirectory.Value };
        if (node.Target is { } target)
        {
            json["target"] = target.Value;
        }

        if (node.OccurrenceId is { } occurrence)
        {
            json["partId"] = occurrence;
        }

        if (node.Fingerprint is { } fingerprint)
        {
            json["fingerprint"] = fingerprint.Value;
        }

        json["verification"] = Name(node.Verification);
        json["execution"] = Name(node.Execution);
        json["evidence"] = Name(node.Evidence);
        if (node.Composition is { } composition)
        {
            json["composition"] = Name(composition);
        }

        if (node.Attestation is { } attestation)
        {
            json["attestation"] = RecordJson.Write(attestation);
        }

        json["parts"] = new JsonArray([.. node.Parts
            .OrderBy(static p => p.Identity.Value, StringComparer.Ordinal).ThenBy(static p => p.Target?.Value, StringComparer.Ordinal).ThenBy(static p => p.OccurrenceId, StringComparer.Ordinal)
            .Select(static p => (JsonNode)Write(p))]);
        return json;
    }
}

/// <summary>Collects diagnostics from every part of an invocation, in order of arrival.</summary>
internal sealed class DiagnosticBag
{
    private readonly ConcurrentQueue<Diagnostic> _items = new();

    /// <summary>True when something failed in Notaro itself.</summary>
    public bool HasErrors => _items.Any(static d => d is { Severity: DiagnosticSeverity.Error, FromIntegration: false });

    public void Add(string code, DiagnosticSeverity severity, string message, string? partId = null) => Add(new Diagnostic(code, severity, message, partId));

    public void Add(Diagnostic diagnostic) => _items.Enqueue(diagnostic);

    public void Error(Exception exception, string? partId = null) => Add(
        exception is NotaroException known ? known.Code : DiagnosticCodes.InternalError, DiagnosticSeverity.Error, exception.Message, partId);

    public ImmutableArray<Diagnostic> ToImmutable() => [.. _items];
}