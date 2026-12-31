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

/// <summary>What an executor provides: the process of the validator, and a private endpoint for the integrations below it.</summary>
internal interface IValidatorHost
{
    /// <summary>Waits for the validator. Throws <see cref="NotaroException"/> when it cannot be started.</summary>
    Task<ChildResult> RunAsync(ImmutableArray<string> arguments, string workingDirectory, IReadOnlyDictionary<string, string> environment, CancellationToken cancellationToken);

    Task<ICoordinatorEndpoint> ListenAsync(InvocationCoordinator coordinator, CancellationToken cancellationToken);
}

/// <summary>Disposing it finishes the calls in progress, within a limit, and closes the endpoint.</summary>
internal interface ICoordinatorEndpoint : IAsyncDisposable
{
    string Descriptor { get; }
}

/// <summary>Explicit <c>run</c> and <c>verify</c> of one command.</summary>
internal static class CommandInvocation
{
    private static readonly TimeSpan s_cleanup = TimeSpan.FromSeconds(5);

    private sealed record Opened(ResolvedCommand Command, NotaroEngine Engine, InputSet Inputs, string Attester);

    public static Task<InvocationReport> VerifyAsync(CommandOptions options, CancellationToken cancellationToken)
    {
        var session = new InvocationSession("verify", options.Invocation);
        return session.RunAsync(async (configuration, scope, report) =>
        {
            Opened opened = await OpenAsync(configuration, scope, options, cancellationToken).ConfigureAwait(false);
            (ResolvedCommand command, NotaroEngine engine) = (opened.Command, opened.Engine);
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

    public static Task<InvocationReport> RunAsync(CommandOptions options, IValidatorHost host, CancellationToken cancellationToken)
    {
        var session = new InvocationSession("run", options.Invocation);
        return session.RunAsync(async (configuration, scope, report) =>
        {
            await RejectNestedAsync(cancellationToken).ConfigureAwait(false);
            Opened opened = await OpenAsync(configuration, scope, options, cancellationToken).ConfigureAwait(false);
            (ResolvedCommand command, NotaroEngine engine) = (opened.Command, opened.Engine);
            var validation = new Validation(command.Identity);
            var context = new ValidationContext(command.Directory);

            // Started together, both usually share one observation of the workspace.
            Task<InputSet.SharedInputs>? sharing = opened.Inputs.IsShareable ? opened.Inputs.ObserveSharedAsync(cancellationToken) : null;
            VerificationResult verification = options.Force
                ? await engine.ObserveAsync(validation, context, cancellationToken).ConfigureAwait(false)
                : await engine.VerifyAsync(validation, context, cancellationToken).ConfigureAwait(false);
            InputSet.SharedInputs? shared = sharing is null ? null : await sharing.ConfigureAwait(false);
            (ValidationNode node, bool admissible) = Evaluate(session, command, verification, options.Force);
            report = report with { Policy = command.Integration, Validation = node };
            if (admissible)
            {
                node = node with { Execution = ExecutionStatus.Reused, Evidence = EvidenceStatus.Unchanged };
                session.Events.Validation("validation.reused", command.Identity, EvidenceReporting.Describe(node));
                return report with { Validation = node };
            }

            var coordinator = new InvocationCoordinator(engine, opened.Inputs, shared, options.Force, session.Events, session.Diagnostics);
            ChildResult? child = null;
            ICoordinatorEndpoint endpoint = await host.ListenAsync(coordinator, cancellationToken).ConfigureAwait(false);
            await using (endpoint.ConfigureAwait(false))
            {
                string directory = command.Directory.ToPhysical(configuration.Root);
                var descriptor = new InvocationDescriptor(endpoint.Descriptor, configuration.Root, configuration.ConfigurationPath, directory, options.Arguments, options.Force, opened.Attester);
                try
                {
                    child = await host.RunAsync(options.Arguments, directory, new Dictionary<string, string> { [InvocationDescriptor.Variable] = descriptor.Write() }, cancellationToken).ConfigureAwait(false);
                }
                catch (Exception e)
                {
                    session.Record(e, cancellationToken);
                }
            }

            return child is null ? report with { Outcome = InvocationOutcome.Error, ExitCode = ExitCodes.Error }
                : await CompleteAsync(session, options, command, engine, coordinator, verification, report, child, cancellationToken).ConfigureAwait(false);
        }, cancellationToken);
    }

    /// <summary>
    /// A second coordinator would hide the parts below it from the first one. The parent learns that it does not see the
    /// whole command, so neither of them records evidence for it.
    /// </summary>
    private static async Task RejectNestedAsync(CancellationToken cancellationToken)
    {
        if (InvocationDescriptor.FromEnvironment() is not { } parent)
        {
            return;
        }

        string notified = "";
        try
        {
            using var client = new InvocationClient(parent.Endpoint);
            _ = await client.DeclareAsync(new Protocols.Invocation.V1.DeclareRequest { Complete = false }, cancellationToken).ConfigureAwait(false);
        }
        catch (Grpc.Core.RpcException)
        {
            notified = $" The outer invocation could not be notified. If it has ended, remove {InvocationDescriptor.Variable} from the environment.";
        }

        throw new NotaroException(DiagnosticCodes.InvocationNested, "'notaro run' was started by a command that another 'notaro run' executes. Nothing was started. Use only one of them." + notified);
    }

    private static async Task<InvocationReport> CompleteAsync(InvocationSession session, CommandOptions options, ResolvedCommand command, NotaroEngine engine, InvocationCoordinator coordinator,
        VerificationResult verification, InvocationReport report, ChildResult child, CancellationToken cancellationToken)
    {
        bool observed = coordinator.HasParticipants;
        ValidationNode node = report.Validation! with
        {
            Execution = child.ExitCode switch { null => ExecutionStatus.Aborted, 0 => ExecutionStatus.Succeeded, _ => ExecutionStatus.Failed },
            // From here on the node describes the new execution, not the evidence that was found before.
            Attestation = null,
            Parts = coordinator.Close(child.ExitCode),
            Composition = observed ? CompositionStatus.NotAttempted : null,
        };
        JsonObject executed = EvidenceReporting.Describe(node);
        if (child.ExitCode is { } exitCode)
        {
            executed["childExitCode"] = exitCode;
        }

        session.Events.Validation("validation.executed", command.Identity, executed);
        if (child.ExitCode is null)
        {
            session.Diagnostics.Add(cancellationToken.IsCancellationRequested ? DiagnosticCodes.Cancelled : DiagnosticCodes.ChildAborted, DiagnosticSeverity.Error,
                $"The command has no definitive result: {child.Reason ?? "it was aborted"}.");
        }
        else if (!observed && command.Integration != IntegrationPolicy.Optional)
        {
            session.Diagnostics.Add(DiagnosticCodes.IntegrationSilent, command.Integration == IntegrationPolicy.Required ? DiagnosticSeverity.Error : DiagnosticSeverity.Warning,
                "No native integration reported to Notaro, so this execution created no evidence. Install the integration package, or use '--integration optional' to accept evidence for the whole command.");
        }

        try
        {
            // A definitive failure invalidates under every policy.
            if (child.ExitCode is not (null or 0))
            {
                node = node with { Evidence = Report(await engine.ReportAsync(verification, new Failed(), cancellationToken).ConfigureAwait(false)) };
            }
            else if (child.ExitCode == 0 && !observed && command.Integration == IntegrationPolicy.Optional)
            {
                node = node with { Evidence = Report(await engine.ReportAsync(verification, new Succeeded(null), cancellationToken).ConfigureAwait(false)) };
            }
            else if (child.ExitCode == 0 && observed && !session.Diagnostics.HasErrors)
            {
                node = node with { Composition = await ComposeAsync(session, command, engine, coordinator, verification, cancellationToken).ConfigureAwait(false) };
            }
        }
        catch (Exception e)
        {
            session.Record(e, cancellationToken);
            node = child.ExitCode == 0 && observed ? node with { Composition = CompositionStatus.Error } : node with { Evidence = EvidenceStatus.Error };
        }

        if (observed && verification.Lookup.Record is { } record && record is Attestation && node.Composition != CompositionStatus.Registered)
        {
            node = await RemoveDirectRecordAsync(session, command, engine, verification.Fingerprint, node).ConfigureAwait(false);
        }

        report = report with { Validation = node, ChildExitCode = child.ExitCode, Participation = observed ? Participation.Observed : Participation.None };
        bool changed = node.Evidence == EvidenceStatus.InputsChanged || node.Composition == CompositionStatus.InputsChanged || node.Parts.Any(static p => p.Evidence == EvidenceStatus.InputsChanged);
        return session.Diagnostics.HasErrors ? report with { Outcome = InvocationOutcome.Error, ExitCode = ExitCodes.Error }
            : node.Execution == ExecutionStatus.Failed ? report with { Outcome = InvocationOutcome.Failed, ExitCode = options.PreserveExitCode ? child.ExitCode!.Value : ExitCodes.Failure }
            : changed ? report with { Outcome = InvocationOutcome.InputsChanged, ExitCode = ExitCodes.InputsChanged }
            : report with { Outcome = InvocationOutcome.Passed };

        EvidenceStatus Report(ReportingResult result) => EvidenceReporting.Report(session.Events, session.Diagnostics, command.Identity, verification.Fingerprint, result);
    }

    private static async Task<CompositionStatus> ComposeAsync(InvocationSession session, ResolvedCommand command, NotaroEngine engine, InvocationCoordinator coordinator, VerificationResult verification, CancellationToken cancellationToken)
    {
        (ImmutableArray<ValidationPart>? parts, string? reason) = coordinator.GetComposition();
        if (parts is not { } complete)
        {
            session.Diagnostics.Add(DiagnosticCodes.CompositionIncomplete, DiagnosticSeverity.Info, $"The command as a whole was not recorded, because {reason}. Evidence of its parts is not affected.");
            return CompositionStatus.Incomplete;
        }

        switch (await engine.RegisterCompositionAsync(verification, complete, cancellationToken).ConfigureAwait(false))
        {
            case CompositionRegistrationResult.Registered:
                session.Events.Validation("composition.recorded", command.Identity, new JsonObject { ["fingerprint"] = verification.Fingerprint.Value, ["parts"] = complete.Length });
                return CompositionStatus.Registered;
            case CompositionRegistrationResult.InputsChanged:
                session.Diagnostics.Add(DiagnosticCodes.InputsChanged, DiagnosticSeverity.Warning, "The inputs changed during the execution, so the command as a whole was not recorded.");
                return CompositionStatus.InputsChanged;
            case CompositionRegistrationResult.Superseded:
                return CompositionStatus.Superseded;
            default:
                return CompositionStatus.Unchanged;
        }
    }

    /// <summary>
    /// Evidence for the command as one unit is obsolete once parts were seen. The caller's cancellation does not apply: this
    /// has its own limit, and an unfinished correction is reported as an error.
    /// </summary>
    private static async Task<ValidationNode> RemoveDirectRecordAsync(InvocationSession session, ResolvedCommand command, NotaroEngine engine, ValidationFingerprint fingerprint, ValidationNode node)
    {
        using var timeout = new CancellationTokenSource(s_cleanup);
        try
        {
            if (!await engine.RemoveDirectRecordAsync(fingerprint, timeout.Token).ConfigureAwait(false))
            {
                return node;
            }

            session.Events.Validation("attestation.invalidated", command.Identity, new JsonObject { ["fingerprint"] = fingerprint.Value, ["reason"] = "structural" });
            return node with { Evidence = EvidenceStatus.Invalidated };
        }
        catch (Exception e)
        {
            session.Diagnostics.Add(DiagnosticCodes.EvidenceCleanupFailed, DiagnosticSeverity.Error, $"Obsolete evidence for the whole command could not be removed: {e.Message}");
            return node with { Evidence = EvidenceStatus.Error };
        }
    }

    private static async Task<Opened> OpenAsync(WorkspaceConfiguration configuration, ProviderScope scope, CommandOptions options, CancellationToken cancellationToken)
    {
        PortablePath directory = PortablePath.FromPhysical(configuration.Root, PhysicalPath.Resolve(options.Invocation.WorkingDirectory));
        ResolvedCommand command = CommandResolver.Resolve(configuration, options.Arguments, directory, options.Alias, options.Integration);
        InputSet inputs = InputFactory.Create(configuration, scope);
        IValidationStore store = await StoreFactory.CreateAsync(configuration, scope, cancellationToken).ConfigureAwait(false);
        string attester = await Attester.ResolveAsync(configuration.Root, cancellationToken).ConfigureAwait(false);
        return new Opened(command, new NotaroEngine(inputs, store, attester), inputs, attester);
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
            session.Events.Validation("validation.verified", command.Identity, EvidenceReporting.Describe(node));
        }

        return (node, admissible);
    }
}