using System.Diagnostics;
using System.Text.Json.Nodes;

using Notaro.Configuration;
using Notaro.Inputs;
using Notaro.Providers;
using Notaro.Storage;

namespace Notaro.Invocations;

/// <param name="WorkingDirectory">Physical directory the caller is in.</param>
/// <param name="ProviderOutput">Receives the diagnostic output of provider processes.</param>
internal sealed record InvocationOptions(string WorkingDirectory, string? ConfigurationPath = null, string? Root = null, string? EventsOutput = null, Action<string>? ProviderOutput = null);

/// <summary>What every explicit operation shares: identity, time, diagnostics, events and exactly one report.</summary>
internal sealed class InvocationSession(string operation, InvocationOptions options)
{
    private readonly long _started = Stopwatch.GetTimestamp();

    public string Id { get; } = Guid.CreateVersion7().ToString("D");

    public DiagnosticBag Diagnostics { get; } = new();

    public EventStream Events { get; private set; } = null!;

    /// <summary>Runs the operation. Every failure becomes a report, so callers never have to interpret an exception.</summary>
    public async Task<InvocationReport> RunAsync(Func<WorkspaceConfiguration, ProviderScope, InvocationReport, Task<InvocationReport>> action, CancellationToken cancellationToken)
    {
        var report = new InvocationReport(operation, Id);
        string subject = "";
        try
        {
            WorkspaceConfiguration configuration = ConfigurationResolver.Resolve(options.WorkingDirectory, options.ConfigurationPath, options.Root);
            report = report with { Policy = configuration.Integration ?? IntegrationPolicy.Optional };
            subject = configuration.Store.Kind;
            Events = await EventStream.OpenAsync(options.EventsOutput, Id, Diagnostics, cancellationToken).ConfigureAwait(false);
            await using (Events.ConfigureAwait(false))
            {
                var scope = new ProviderScope(new ProviderPaths(configuration.Root, configuration.ConfigurationDirectory, options.ProviderOutput));
                await using (scope.ConfigureAwait(false))
                {
                    report = await GuardAsync(() => action(configuration, scope, report), report, cancellationToken).ConfigureAwait(false);
                }

                report = report with { Duration = Stopwatch.GetElapsedTime(_started) };
                Events.Emit("invocation.completed", report.Validation is null ? "store" : "validation", report.Validation?.Identity.Value ?? subject, new JsonObject
                {
                    ["operation"] = operation,
                    ["outcome"] = InvocationReport.Name(report.Outcome),
                    ["exitCode"] = report.ExitCode,
                    ["durationMs"] = (long)report.Duration.TotalMilliseconds,
                });
            }
        }
        catch (Exception e)
        {
            Record(e, cancellationToken);
            report = report with { Outcome = InvocationOutcome.Error, ExitCode = ExitCodes.Error };
        }

        return report with { Duration = Stopwatch.GetElapsedTime(_started), Diagnostics = Diagnostics.ToImmutable() };
    }

    public void Record(Exception exception, CancellationToken cancellationToken)
    {
        if (exception is OperationCanceledException && cancellationToken.IsCancellationRequested)
        {
            Diagnostics.Add(DiagnosticCodes.Cancelled, DiagnosticSeverity.Error, "The invocation was cancelled.");
        }
        else
        {
            Diagnostics.Error(exception);
        }
    }

    private async Task<InvocationReport> GuardAsync(Func<Task<InvocationReport>> action, InvocationReport report, CancellationToken cancellationToken)
    {
        try
        {
            return await action().ConfigureAwait(false);
        }
        catch (Exception e)
        {
            Record(e, cancellationToken);
            return report with { Outcome = InvocationOutcome.Error, ExitCode = ExitCodes.Error };
        }
    }
}

internal static class ExitCodes
{
    public const int Success = 0, Failure = 1, Error = 2, InputsChanged = 3;
}