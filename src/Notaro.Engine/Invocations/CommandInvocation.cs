using System.Collections.Immutable;
using System.Text.Json.Nodes;

using Notaro.Configuration;
using Notaro.Inputs;
using Notaro.Providers;
using Notaro.Storage;

namespace Notaro.Invocations;

/// <param name="Arguments">The executable and its arguments, exactly as given.</param>
internal sealed record CommandOptions(InvocationOptions Invocation, ImmutableArray<string> Arguments, string? Alias = null, IntegrationPolicy? Integration = null, bool Force = false, bool PreserveExitCode = false);

/// <summary>What is known about a child process that was started.</summary>
/// <param name="ExitCode">Null when it did not end by itself, so its result says nothing about the validation.</param>
/// <param name="Reason">Why it has no definitive result.</param>
internal sealed record ChildResult(int? ExitCode, string? Reason = null);

/// <summary>Starts the validator and waits for it. Throws <see cref="NotaroException"/> when it cannot be started.</summary>
internal delegate Task<ChildResult> ChildRunner(ImmutableArray<string> arguments, string workingDirectory, CancellationToken cancellationToken);

/// <summary>Explicit <c>run</c> and <c>verify</c> of one command.</summary>
internal static class CommandInvocation
{
    public static Task<InvocationReport> VerifyAsync(CommandOptions options, CancellationToken cancellationToken)
    {
        var session = new InvocationSession("verify", options.Invocation);
        return session.RunAsync(async (configuration, scope, report) =>
        {
            (ResolvedCommand command, NotaroEngine engine) = await OpenAsync(configuration, scope, options, cancellationToken).ConfigureAwait(false);
            VerificationResult verification = await engine.VerifyAsync(new Validation(command.Identity), new ValidationContext(command.Directory), cancellationToken).ConfigureAwait(false);
            (ValidationNode node, bool admissible) = Evaluate(session, command, verification);
            return report with
            {
                Policy = command.Integration,
                Validation = node,
                Outcome = admissible ? InvocationOutcome.Passed : InvocationOutcome.Missing,
                ExitCode = admissible ? ExitCodes.Success : ExitCodes.Failure,
            };
        }, cancellationToken);
    }

    public static Task<InvocationReport> RunAsync(CommandOptions options, ChildRunner runner, CancellationToken cancellationToken)
    {
        var session = new InvocationSession("run", options.Invocation);
        return session.RunAsync(async (configuration, scope, report) =>
        {
            (ResolvedCommand command, NotaroEngine engine) = await OpenAsync(configuration, scope, options, cancellationToken).ConfigureAwait(false);
            var validation = new Validation(command.Identity);
            var context = new ValidationContext(command.Directory);
            VerificationResult verification = options.Force
                ? await engine.ObserveAsync(validation, context, cancellationToken).ConfigureAwait(false)
                : await engine.VerifyAsync(validation, context, cancellationToken).ConfigureAwait(false);
            (ValidationNode node, bool admissible) = Evaluate(session, command, verification, options.Force);
            report = report with { Policy = command.Integration, Validation = node };
            if (admissible)
            {
                session.Events.Validation("validation.reused", command.Identity, Describe(node with { Execution = ExecutionStatus.Reused }));
                return report with { Validation = node with { Execution = ExecutionStatus.Reused, Evidence = EvidenceStatus.Unchanged } };
            }

            ChildResult child;
            try
            {
                child = await runner(options.Arguments, command.Directory.ToPhysical(configuration.Root), cancellationToken).ConfigureAwait(false);
            }
            catch (Exception e)
            {
                session.Record(e, cancellationToken);
                return report with { Outcome = InvocationOutcome.Error, ExitCode = ExitCodes.Error };
            }

            return await CompleteAsync(session, options, command, engine, verification, report, child, cancellationToken).ConfigureAwait(false);
        }, cancellationToken);
    }

    private static async Task<InvocationReport> CompleteAsync(InvocationSession session, CommandOptions options, ResolvedCommand command, NotaroEngine engine,
        VerificationResult verification, InvocationReport report, ChildResult child, CancellationToken cancellationToken)
    {
        ValidationNode node = report.Validation! with
        {
            Execution = child.ExitCode switch { null => ExecutionStatus.Aborted, 0 => ExecutionStatus.Succeeded, _ => ExecutionStatus.Failed },
            // From here on the node describes the new execution, not the evidence that was found before.
            Attestation = null,
            Parts = [],
        };
        JsonObject executed = Describe(node);
        if (child.ExitCode is { } exitCode)
        {
            executed["childExitCode"] = exitCode;
        }

        session.Events.Validation("validation.executed", command.Identity, executed);
        if (child.ExitCode is null)
        {
            session.Diagnostics.Add(cancellationToken.IsCancellationRequested ? DiagnosticCodes.Cancelled : DiagnosticCodes.ChildAborted, DiagnosticSeverity.Error,
                $"The command has no definitive result: {child.Reason ?? "it was aborted"}. No evidence was changed.");
        }
        else if (command.Integration != IntegrationPolicy.Optional)
        {
            session.Diagnostics.Add(DiagnosticCodes.IntegrationSilent, command.Integration == IntegrationPolicy.Required ? DiagnosticSeverity.Error : DiagnosticSeverity.Warning,
                "No native integration reported to Notaro, so this execution created no evidence. Install the integration package, or use '--integration optional' to accept evidence for the whole command.");
        }

        // A definitive failure invalidates under every policy. Only an optional integration allows generic success evidence.
        if (child.ExitCode is { } code && (code != 0 || command.Integration == IntegrationPolicy.Optional))
        {
            try
            {
                ReportingResult result = await engine.ReportAsync(verification, code == 0 ? new Succeeded(null) : new Failed(), cancellationToken).ConfigureAwait(false);
                node = node with { Evidence = Report(session, command, verification, result) };
            }
            catch (Exception e)
            {
                session.Record(e, cancellationToken);
                node = node with { Evidence = EvidenceStatus.Error };
            }
        }

        report = report with { Validation = node, ChildExitCode = child.ExitCode };
        return session.Diagnostics.HasErrors ? report with { Outcome = InvocationOutcome.Error, ExitCode = ExitCodes.Error }
            : node.Execution == ExecutionStatus.Failed ? report with { Outcome = InvocationOutcome.Failed, ExitCode = options.PreserveExitCode ? child.ExitCode!.Value : ExitCodes.Failure }
            : node.Evidence == EvidenceStatus.InputsChanged ? report with { Outcome = InvocationOutcome.InputsChanged, ExitCode = ExitCodes.InputsChanged }
            : report with { Outcome = InvocationOutcome.Passed };
    }

    private static EvidenceStatus Report(InvocationSession session, ResolvedCommand command, VerificationResult verification, ReportingResult result)
    {
        var data = new JsonObject { ["fingerprint"] = verification.Fingerprint.Value };
        switch (result)
        {
            case ReportingResult.Attested:
                session.Events.Validation("attestation.created", command.Identity, data);
                return EvidenceStatus.Created;
            case ReportingResult.Invalidated:
                data["reason"] = "failed";
                session.Events.Validation("attestation.invalidated", command.Identity, data);
                return EvidenceStatus.Invalidated;
            case ReportingResult.InputsChanged:
                session.Diagnostics.Add(DiagnosticCodes.InputsChanged, DiagnosticSeverity.Warning, "The inputs changed during the execution, so its result is not evidence for either version.");
                return EvidenceStatus.InputsChanged;
            case ReportingResult.Superseded:
                session.Diagnostics.Add(DiagnosticCodes.EvidenceSuperseded, DiagnosticSeverity.Info, "Other evidence for the same inputs takes precedence, so this result was not recorded.");
                return EvidenceStatus.Superseded;
            case ReportingResult.NotEligible:
                return EvidenceStatus.NotEligible;
            default:
                return EvidenceStatus.Unchanged;
        }
    }

    private static async Task<(ResolvedCommand, NotaroEngine)> OpenAsync(WorkspaceConfiguration configuration, ProviderScope scope, CommandOptions options, CancellationToken cancellationToken)
    {
        PortablePath directory = PortablePath.FromPhysical(configuration.Root, PhysicalPath.Resolve(options.Invocation.WorkingDirectory));
        ResolvedCommand command = CommandResolver.Resolve(configuration, options.Arguments, directory, options.Alias, options.Integration);
        InputSet inputs = InputFactory.Create(configuration, scope);
        IValidationStore store = await StoreFactory.CreateAsync(configuration, scope, cancellationToken).ConfigureAwait(false);
        return (command, new NotaroEngine(inputs, store, await Attester.ResolveAsync(configuration.Root, cancellationToken).ConfigureAwait(false)));
    }

    /// <summary>Decides whether the evidence that was found may replace an execution.</summary>
    private static (ValidationNode Node, bool Admissible) Evaluate(InvocationSession session, ResolvedCommand command, VerificationResult verification, bool force = false)
    {
        var node = ValidationNode.From(verification);
        bool admissible = verification.IsVerified && !force;
        if (force)
        {
            node = node with { Verification = VerificationStatus.NotEvaluated, Attestation = null };
        }
        else if (verification.Outcome is AttestationFound && command.Integration != IntegrationPolicy.Optional)
        {
            admissible = false;
            session.Diagnostics.Add(DiagnosticCodes.GenericEvidenceIgnored, DiagnosticSeverity.Info,
                $"Evidence for the whole command exists, but the integration policy '{InvocationReport.Name(command.Integration)}' does not accept it.");
        }
        else if (verification.Outcome is CompositeVerification && admissible && !command.CompositionReuse)
        {
            admissible = false;
            session.Diagnostics.Add(DiagnosticCodes.CompositionReuseDisabled, DiagnosticSeverity.Info,
                "Every part has evidence, but this command is not configured to accept that for the whole command. See 'compositionReuse'.");
        }

        if (!admissible && node.Verification == VerificationStatus.Verified)
        {
            node = node with { Verification = VerificationStatus.Missing };
        }

        if (!force)
        {
            session.Events.Validation("validation.verified", command.Identity, Describe(node));
        }

        return (node, admissible);
    }

    private static JsonObject Describe(ValidationNode node) => new()
    {
        ["fingerprint"] = node.Fingerprint?.Value,
        ["verification"] = InvocationReport.Name(node.Verification),
        ["execution"] = InvocationReport.Name(node.Execution),
    };
}