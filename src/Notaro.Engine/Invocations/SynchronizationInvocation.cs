using System.Text.Json.Nodes;

using Notaro.Storage;

namespace Notaro.Invocations;

/// <summary>Explicit <c>refresh</c> and <c>publish</c>: the only operations that may use the network.</summary>
internal static class SynchronizationInvocation
{
    public static Task<InvocationReport> RefreshAsync(InvocationOptions options, CancellationToken cancellationToken)
        => RunAsync("refresh", "store.refreshed", static (s, t) => s.RefreshAsync(t), options, cancellationToken);

    public static Task<InvocationReport> PublishAsync(InvocationOptions options, CancellationToken cancellationToken)
        => RunAsync("publish", "store.published", static (s, t) => s.PublishAsync(t), options, cancellationToken);

    private static Task<InvocationReport> RunAsync(string operation, string eventType, Func<IValidationStoreSynchronization, CancellationToken, Task<SynchronizationResult>> synchronize,
        InvocationOptions options, CancellationToken cancellationToken)
    {
        var session = new InvocationSession(operation, options);
        return session.RunAsync(async (configuration, scope, report) =>
        {
            IValidationStore store = await StoreFactory.CreateAsync(configuration, scope, cancellationToken).ConfigureAwait(false);
            SynchronizationResult result = store is IValidationStoreSynchronization synchronization
                ? await synchronize(synchronization, cancellationToken).ConfigureAwait(false)
                : SynchronizationResult.NotSupported;
            foreach (string warning in (store as ISynchronizationWarnings)?.Warnings ?? [])
            {
                session.Diagnostics.Add(DiagnosticCodes.SyncWarning, DiagnosticSeverity.Warning, warning);
            }

            if (result == SynchronizationResult.NotSupported)
            {
                session.Diagnostics.Add(DiagnosticCodes.SyncNotSupported, DiagnosticSeverity.Info, $"The '{configuration.Store.Kind}' store does not support synchronization. Nothing was done.");
                return report with { Outcome = InvocationOutcome.NotSupported };
            }

            session.Events.Emit(eventType, "store", configuration.Store.Kind, []);
            return report with { Outcome = InvocationOutcome.Completed };
        }, cancellationToken);
    }
}