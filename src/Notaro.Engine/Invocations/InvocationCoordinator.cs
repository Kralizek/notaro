using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Nodes;

using Notaro.Inputs;
using Notaro.Json;
using Notaro.Providers;

using Proto = Notaro.Protocols.Invocation.V1;

namespace Notaro.Invocations;

/// <summary>
/// Decides and records for the native parts of one explicit invocation. It never executes anything and knows nothing about
/// its transport. See docs/design/invocation-protocol.md.
/// </summary>
/// <param name="shared">Inputs observed before the child was started. Null when an input depends on the validation.</param>
internal sealed class InvocationCoordinator(NotaroEngine engine, InputSet inputs, InputSet.SharedInputs? shared, bool force, EventStream events, DiagnosticBag diagnostics)
{
    private const string Code = DiagnosticCodes.InvocationProtocol;
    private readonly Lock _lock = new();
    private readonly Dictionary<string, Part> _parts = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Part> _executions = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Declared> _declared = new(StringComparer.Ordinal);
    private Proto.DeclareRequest? _manifest;
    private readonly List<(Proto.DeclareRequest Request, Task<Proto.DeclareResponse> Response)> _declarations = [];
    private readonly HashSet<Diagnostic> _told = [];
    private bool _scopeIsUnknown;
    private bool _closed;

    /// <summary>True as soon as any integration has made any call, even an invalid one.</summary>
    public bool HasParticipants { get; private set; }

    private sealed record Declared(ValidationPart Part, Task<InputObservation> Capture);

    private sealed class Part(Proto.BeginRequest request)
    {
        public Proto.BeginRequest Request => request;
        public string ExecutionId { get; } = Guid.CreateVersion7().ToString("D");
        public Task<Proto.BeginResponse> Begin { get; set; } = null!;
        public Proto.CompleteRequest? Completion { get; set; }
        public Task<Proto.CompleteResponse>? Complete { get; set; }
        public ValidationPart Descriptor { get; set; } = null!;
        public VerificationResult? Verification { get; set; }
        public bool Eligible { get; set; }
        public ValidationNode Node { get; set; } = null!;
    }

    public void Announce() => HasParticipants = true;

    /// <summary>Records a violation. The caller gets an error, and the explicit invocation fails.</summary>
    public NotaroException Reject(string code, string message, string? partId = null)
    {
        HasParticipants = true;
        diagnostics.Add(code, DiagnosticSeverity.Error, message, partId);
        return new NotaroException(code, message);
    }

    public Task<Proto.DeclareResponse> DeclareAsync(Proto.DeclareRequest request)
    {
        lock (_lock)
        {
            EnsureOpen();
            if (!request.HasComplete || request.Parts.Any(static p => p.PartId.Length == 0) || request.Parts.Select(static p => p.PartId).Distinct().Count() != request.Parts.Count)
            {
                throw Reject(Code, "A declaration needs 'complete' and a unique ID for each part.");
            }

            IReadOnlyList<Proto.Diagnostic> told = request.Diagnostics;
            request = request.Clone();
            request.Diagnostics.Clear();

            // Every genuine declaration has part IDs of its own, so an identical one is a retry and gets the same answer.
            if (_declarations.FirstOrDefault(d => d.Request.Equals(request)).Response is { } answered)
            {
                Tell(told, null);
                return answered;
            }

            // Two manifests cannot both describe the whole command.
            _scopeIsUnknown |= _manifest is not null || !request.Complete;
            _manifest ??= request;
            var captured = new List<(string Id, Declared Declared)>();
            foreach (Proto.DeclaredPart declared in request.Parts)
            {
                if (declared.Part is null)
                {
                    continue;
                }

                ValidationPart part = Read(declared.Part, declared.PartId);
                if (_declared.TryGetValue(declared.PartId, out Declared? before))
                {
                    if (before.Part != part)
                    {
                        throw Reject(Code, "A part was declared again with a different descriptor.", declared.PartId);
                    }
                }
                else
                {
                    _declared[declared.PartId] = before = new Declared(part, CaptureAsync(part));
                }

                captured.Add((declared.PartId, before));
            }

            Task<Proto.DeclareResponse> response = PlanAsync(captured);
            _declarations.Add((request, response));
            Tell(told, null);
            return response;
        }
    }

    public Task<Proto.BeginResponse> BeginAsync(Proto.BeginRequest request)
    {
        lock (_lock)
        {
            EnsureOpen();
            if (request.PartId.Length == 0 || request.Part is null || !request.HasPartial || !request.HasReuseAllowed || !request.HasEvidenceEligible)
            {
                throw Reject(Code, "A begin request needs a part ID, a descriptor, 'partial', 'reuse_allowed' and 'evidence_eligible'.", request.PartId);
            }

            IReadOnlyList<Proto.Diagnostic> told = request.Diagnostics;
            request = request.Clone();
            request.Diagnostics.Clear();
            if (_parts.TryGetValue(request.PartId, out Part? existing))
            {
                if (!existing.Request.Equals(request))
                {
                    throw Reject(Code, "A part was begun again with a different request.", request.PartId);
                }

                Tell(told, request.PartId);
                return existing.Begin;
            }

            var part = new Part(request) { Descriptor = Read(request.Part, request.PartId) };
            part.Node = new ValidationNode(part.Descriptor.Validation, part.Descriptor.WorkingDirectory, part.Descriptor.Target) { OccurrenceId = request.PartId, Execution = ExecutionStatus.Incomplete };
            _parts.Add(request.PartId, part);
            _executions.Add(part.ExecutionId, part);
            Tell(told, request.PartId);
            return part.Begin = DecideAsync(part);
        }
    }

    public Task<Proto.CompleteResponse> CompleteAsync(Proto.CompleteRequest request)
    {
        lock (_lock)
        {
            EnsureOpen();
            if (!_executions.TryGetValue(request.ExecutionId, out Part? part) || !part.Begin.IsCompletedSuccessfully)
            {
                throw Reject(Code, "An unknown execution was completed.");
            }

            string id = part.Request.PartId;
            IReadOnlyList<Proto.Diagnostic> told = request.Diagnostics;
            request = request.Clone();
            request.Diagnostics.Clear();
            if (part.Completion is { } before)
            {
                if (!before.Equals(request))
                {
                    throw Reject(Code, "An execution was completed again with a different request.", id);
                }

                Tell(told, id);
                return part.Complete!;
            }

            if (request.Outcome == Proto.ExecutionOutcome.Unspecified || !Enum.IsDefined(request.Outcome) || !request.HasSuccessAttestationAllowed)
            {
                throw Reject(Code, "A completion needs an outcome and 'success_attestation_allowed'.", id);
            }

            if (request.Outcome == Proto.ExecutionOutcome.Reused && part.Begin.Result.Decision != Proto.ExecutionDecision.Reuse)
            {
                throw Reject(Code, "A part was reported as reused without permission.", id);
            }

            part.Completion = request;
            Tell(told, id);
            return part.Complete = RecordAsync(part, request);
        }
    }

    /// <summary>What was observed for the declared parts so far, or why that failed, for a process that begins them later.</summary>
    public IReadOnlyDictionary<string, CaptureResult> GetCaptured()
    {
        lock (_lock)
        {
            return _declared.Where(static d => d.Value is { Part.AttestationEnabled: true, Capture.IsCompleted: true })
                .ToDictionary(static d => d.Key, static d => CaptureResult.Of(d.Value.Capture), StringComparer.Ordinal);
        }
    }

    /// <summary>Accepts what another process of the same native run observed before the build. A failure is reported when the part begins.</summary>
    public void Restore(string partId, ValidationPart part, CaptureResult captured)
    {
        lock (_lock)
        {
            _declared[partId] = new Declared(part, captured.ToTask());
        }
    }

    /// <summary>Stops accepting calls and returns every part that was begun.</summary>
    public ImmutableArray<ValidationNode> Close(int? childExitCode)
    {
        lock (_lock)
        {
            _closed = true;
            foreach (Part part in _parts.Values.Where(static p => p.Complete is not { IsCompleted: true }))
            {
                // A failed command explains why a part did not finish. A successful one does not.
                diagnostics.Add(DiagnosticCodes.IntegrationIncomplete, childExitCode == 0 ? DiagnosticSeverity.Error : DiagnosticSeverity.Info,
                    "The part was begun, but no result was reported.", part.Request.PartId);
            }

            return [.. _parts.Values.Select(static p => p.Node)];
        }
    }

    /// <summary>The complete structure of the command, or null with the reason why it is not known or not certifiable.</summary>
    public (ImmutableArray<ValidationPart>? Parts, string? Reason) GetComposition()
    {
        lock (_lock)
        {
            if (_scopeIsUnknown || _manifest is not { Parts.Count: > 0 })
            {
                return (null, "no integration declared the complete scope of the command");
            }

            if (_parts.Keys.Any(id => _manifest.Parts.All(p => p.PartId != id)))
            {
                return (null, "a part took part that was not declared");
            }

            var parts = new List<ValidationPart>();
            foreach (Proto.DeclaredPart declared in _manifest.Parts)
            {
                if (!_parts.TryGetValue(declared.PartId, out Part? part))
                {
                    return (null, "a declared part did not start");
                }

                if (_declared.TryGetValue(declared.PartId, out Declared? early) && early.Part != part.Descriptor)
                {
                    return (null, "a part differs from its declaration");
                }

                ValidationNode node = part.Node;
                bool proven = node.Execution is ExecutionStatus.Succeeded or ExecutionStatus.Reused && node.Evidence is EvidenceStatus.Created or EvidenceStatus.Unchanged or EvidenceStatus.Superseded;
                if (part.Descriptor.AttestationEnabled && !proven)
                {
                    return (null, $"the part '{part.Descriptor.Target?.Value ?? part.Descriptor.Validation.Value}' has no eligible success");
                }

                parts.Add(part.Descriptor);
            }

            return parts.Select(static p => p.Validation).Distinct().Count() == parts.Count ? ([.. parts], null) : (null, "the same validation was executed more than once");
        }
    }

    /// <summary>
    /// Keeps what an integration tells about the invocation or one of its parts, each thing once, so that a retry repeats nothing.
    /// It is not compared with an earlier request and no decision looks at it.
    /// </summary>
    private void Tell(IReadOnlyList<Proto.Diagnostic> told, string? partId)
    {
        int known = _told.Count(d => d.PartId == partId);
        foreach (Proto.Diagnostic diagnostic in told)
        {
            Diagnostic read = IntegrationDiagnostics.Read(diagnostic, partId);
            if (_told.Contains(read))
            {
                continue;
            }

            if (known++ >= IntegrationDiagnostics.Limit)
            {
                read = new Diagnostic(DiagnosticCodes.IntegrationDiagnosticsDropped, DiagnosticSeverity.Info, $"An integration reported more than {IntegrationDiagnostics.Limit} diagnostics here. The others were left out.", partId);
                if (_told.Add(read))
                {
                    diagnostics.Add(read);
                }

                return;
            }

            _told.Add(read);
            diagnostics.Add(read);
        }
    }

    private static Proto.ExecutionDecision Decide(Proto.DecisionReason reason) => reason == Proto.DecisionReason.Verified ? Proto.ExecutionDecision.Reuse : Proto.ExecutionDecision.Execute;

    private Task<InputObservation> CaptureAsync(ValidationPart part)
    {
        var validation = new Validation(part.Validation, part.Target);
        return shared is not null ? Task.FromResult(shared.For(validation)) : !part.AttestationEnabled ? Task.FromException<InputObservation>(new InvalidOperationException())
            : inputs.ObserveAsync(validation, new ValidationContext(part.WorkingDirectory), CancellationToken.None);
    }

    private async Task<Proto.DeclareResponse> PlanAsync(List<(string Id, Declared Declared)> parts)
    {
        var response = new Proto.DeclareResponse();
        response.Planned.AddRange(await Task.WhenAll(parts.Select(async p =>
        {
            Proto.DecisionReason reason = !p.Declared.Part.AttestationEnabled ? Proto.DecisionReason.AttestationDisabled : force ? Proto.DecisionReason.Forced : Proto.DecisionReason.NotVerified;
            if (reason != Proto.DecisionReason.AttestationDisabled)
            {
                try
                {
                    // Also when forced: the build must not start before the inputs are captured.
                    InputObservation captured = await p.Declared.Capture.ConfigureAwait(false);
                    if (!force && (await VerifyAsync(p.Declared.Part, captured).ConfigureAwait(false)).IsVerified)
                    {
                        reason = Proto.DecisionReason.Verified;
                    }
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    // Begin reports it, for exactly the parts that really take part.
                    reason = Proto.DecisionReason.NotEligible;
                }
            }

            return new Proto.PlannedPart { PartId = p.Id, Reason = reason, Decision = Decide(reason) };
        })).ConfigureAwait(false));
        return response;
    }

    private Task<VerificationResult> VerifyAsync(ValidationPart part, InputObservation captured)
        => engine.VerifyAsync(new Validation(part.Validation, part.Target), new ValidationContext(part.WorkingDirectory), captured, recursive: !force, CancellationToken.None);

    private async Task<Proto.BeginResponse> DecideAsync(Part part)
    {
        await Task.Yield();
        Proto.BeginRequest request = part.Request;
        Proto.DecisionReason reason;
        VerificationStatus status = VerificationStatus.NotEvaluated;
        if (!part.Descriptor.AttestationEnabled)
        {
            (reason, status) = (Proto.DecisionReason.AttestationDisabled, VerificationStatus.Disabled);
        }
        else if (request.Partial)
        {
            reason = Proto.DecisionReason.Partial;
        }
        else if (!request.EvidenceEligible)
        {
            reason = Proto.DecisionReason.NotEligible;
        }
        else
        {
            (reason, status) = await VerifyAsync(part).ConfigureAwait(false);
        }

        part.Node = part.Node with { Verification = status };
        if (part.Eligible && !force)
        {
            events.Validation("validation.verified", part.Descriptor.Validation, Describe(part));
        }

        return new Proto.BeginResponse { ExecutionId = part.ExecutionId, Reason = reason, Decision = Decide(reason) };
    }

    private async Task<(Proto.DecisionReason, VerificationStatus)> VerifyAsync(Part part)
    {
        string id = part.Request.PartId;
        Declared? declared;
        lock (_lock)
        {
            _declared.TryGetValue(id, out declared);
        }

        if (shared is null && declared?.Part != part.Descriptor)
        {
            diagnostics.Add(DiagnosticCodes.InputFailed, DiagnosticSeverity.Warning, "The part was not known before the build, so its inputs were not observed in time. It gets no evidence.", id);
            return (Proto.DecisionReason.NotEligible, VerificationStatus.NotEvaluated);
        }

        try
        {
            VerificationResult verification = await VerifyAsync(part.Descriptor, await (declared?.Part == part.Descriptor ? declared.Capture : CaptureAsync(part.Descriptor)).ConfigureAwait(false)).ConfigureAwait(false);
            part.Verification = verification;
            part.Node = part.Node with { Fingerprint = verification.Fingerprint };
            if (!await engine.IsUnchangedAsync(verification, CancellationToken.None).ConfigureAwait(false))
            {
                part.Node = part.Node with { Evidence = EvidenceStatus.InputsChanged };
                diagnostics.Add(DiagnosticCodes.InputsChanged, DiagnosticSeverity.Warning, "The inputs changed before the part started. It gets no evidence.", id);
                return (Proto.DecisionReason.NotEligible, VerificationStatus.NotEvaluated);
            }

            part.Eligible = true;
            if (force)
            {
                return (Proto.DecisionReason.Forced, VerificationStatus.NotEvaluated);
            }

            VerificationStatus status = verification.IsVerified ? VerificationStatus.Verified : VerificationStatus.Missing;
            return (!part.Request.ReuseAllowed ? Proto.DecisionReason.ReuseNotSupported : verification.IsVerified ? Proto.DecisionReason.Verified : Proto.DecisionReason.NotVerified, status);
        }
        catch (Exception e)
        {
            // The part can still run. The explicit invocation fails because evidence was expected to work.
            diagnostics.Error(e, id);
            return (Proto.DecisionReason.NotEligible, VerificationStatus.Error);
        }
    }

    private async Task<Proto.CompleteResponse> RecordAsync(Part part, Proto.CompleteRequest request)
    {
        await Task.Yield();
        part.Node = part.Node with
        {
            Execution = request.Outcome switch
            {
                Proto.ExecutionOutcome.Succeeded => ExecutionStatus.Succeeded,
                Proto.ExecutionOutcome.Failed => ExecutionStatus.Failed,
                Proto.ExecutionOutcome.Reused => ExecutionStatus.Reused,
                Proto.ExecutionOutcome.NoTests => ExecutionStatus.NoTests,
                _ => ExecutionStatus.Aborted,
            },
        };
        EvidenceStatus evidence;
        try
        {
            if (request.Outcome == Proto.ExecutionOutcome.Reused)
            {
                evidence = await engine.IsUnchangedAsync(part.Verification!, CancellationToken.None).ConfigureAwait(false) ? EvidenceStatus.Unchanged : EvidenceStatus.InputsChanged;
                part.Node = part.Node with { Attestation = part.Verification!.Outcome is AttestationFound found ? found.Attestation : null };
                events.Validation("validation.reused", part.Descriptor.Validation, Describe(part));
            }
            else
            {
                events.Validation("validation.executed", part.Descriptor.Validation, Describe(part));
                evidence = request.Outcome is not (Proto.ExecutionOutcome.Succeeded or Proto.ExecutionOutcome.Failed) ? EvidenceStatus.NotAttempted
                    : !part.Eligible ? part.Node.Evidence == EvidenceStatus.InputsChanged ? EvidenceStatus.InputsChanged : EvidenceStatus.NotEligible
                    : await ReportAsync(part, request).ConfigureAwait(false);
            }
        }
        catch (Exception e)
        {
            diagnostics.Error(e, part.Request.PartId);
            part.Node = part.Node with { Evidence = EvidenceStatus.Error };
            throw;
        }

        part.Node = part.Node with { Evidence = evidence };
        return new Proto.CompleteResponse
        {
            Evidence = evidence switch
            {
                EvidenceStatus.Created => Proto.EvidenceDisposition.Attested,
                EvidenceStatus.Invalidated => Proto.EvidenceDisposition.Invalidated,
                EvidenceStatus.Superseded => Proto.EvidenceDisposition.Superseded,
                EvidenceStatus.InputsChanged => Proto.EvidenceDisposition.InputsChanged,
                EvidenceStatus.NotEligible => Proto.EvidenceDisposition.EvidenceNotEligible,
                EvidenceStatus.Unchanged when request.Outcome != Proto.ExecutionOutcome.Reused => Proto.EvidenceDisposition.Unchanged,
                _ => Proto.EvidenceDisposition.NoMutation,
            },
        };
    }

    private async Task<EvidenceStatus> ReportAsync(Part part, Proto.CompleteRequest request)
    {
        JsonElement? data = request.HasDataJson ? CanonicalJson.Parse(request.DataJson.Span) : null;
        ExecutionResult execution = request.Outcome == Proto.ExecutionOutcome.Failed ? new Failed() : new Succeeded(data, request.SuccessAttestationAllowed);
        ReportingResult result = await engine.ReportAsync(part.Verification!, execution, CancellationToken.None).ConfigureAwait(false);
        return EvidenceReporting.Report(events, diagnostics, part.Descriptor.Validation, part.Verification!.Fingerprint, result, part.Request.PartId);
    }

    private ValidationPart Read(Protocols.Provider.V1.ValidationPart part, string partId)
    {
        try
        {
            return RecordProto.ReadPart(part);
        }
        catch (NotaroException e)
        {
            throw Reject(Code, $"The descriptor of a part is invalid: {e.Message}", partId);
        }
    }

    private void EnsureOpen()
    {
        HasParticipants = true;
        if (_closed)
        {
            throw new NotaroException(Code, "The invocation has ended.");
        }
    }

    private static JsonObject Describe(Part part) => EvidenceReporting.Describe(part.Node);
}

/// <summary>One of both is present.</summary>
internal sealed record CaptureResult(InputObservation? Observation, NotaroException? Failure)
{
    public static CaptureResult Of(Task<InputObservation> completed) => completed.IsCompletedSuccessfully ? new(completed.Result, null)
        : new(null, completed.Exception?.InnerException switch
        {
            NotaroException known => known,
            { } other => new NotaroException(DiagnosticCodes.InternalError, other.Message, other),
            null => new NotaroException(DiagnosticCodes.InputFailed, "The observation of the inputs was cancelled."),
        });

    public Task<InputObservation> ToTask() => Observation is not null ? Task.FromResult(Observation) : Task.FromException<InputObservation>(Failure!);
}

internal static class EvidenceReporting
{
    /// <summary>Maps one engine result to the report, and emits an event only when something was really changed.</summary>
    public static EvidenceStatus Report(EventStream events, DiagnosticBag diagnostics, ValidationIdentity validation, ValidationFingerprint fingerprint, ReportingResult result, string? partId = null)
    {
        var data = new JsonObject { ["fingerprint"] = fingerprint.Value };
        switch (result)
        {
            case ReportingResult.Attested:
                events.Validation("attestation.created", validation, data);
                return EvidenceStatus.Created;
            case ReportingResult.Invalidated:
                data["reason"] = "failed";
                events.Validation("attestation.invalidated", validation, data);
                return EvidenceStatus.Invalidated;
            case ReportingResult.InputsChanged:
                diagnostics.Add(DiagnosticCodes.InputsChanged, DiagnosticSeverity.Warning, "The inputs changed during the execution, so its result is not evidence for either version.", partId);
                return EvidenceStatus.InputsChanged;
            case ReportingResult.Superseded:
                diagnostics.Add(DiagnosticCodes.EvidenceSuperseded, DiagnosticSeverity.Info, "Other evidence for the same inputs takes precedence, so this result was not recorded.", partId);
                return EvidenceStatus.Superseded;
            case ReportingResult.NotEligible:
                return EvidenceStatus.NotEligible;
            default:
                return EvidenceStatus.Unchanged;
        }
    }

    public static JsonObject Describe(ValidationNode node) => new()
    {
        ["fingerprint"] = node.Fingerprint?.Value,
        ["verification"] = InvocationReport.Name(node.Verification),
        ["execution"] = InvocationReport.Name(node.Execution),
    };
}