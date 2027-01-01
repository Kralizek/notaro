namespace Notaro;

/// <summary>An operational error. It is never a validator outcome and never a cache miss.</summary>
/// <param name="code">Stable, machine-readable diagnostic code.</param>
public sealed class NotaroException(string code, string message, Exception? innerException = null) : Exception(message, innerException)
{
    public string Code { get; } = code;
}

/// <summary>Stable diagnostic codes shared by reports, events and integrations.</summary>
public static class DiagnosticCodes
{
    public const string InvalidJson = "json.invalid";
    public const string InvalidRecord = "record.invalid";
    public const string RecordCycle = "record.cycle";
    public const string InvalidIdentity = "identity.invalid";
    public const string InvalidPath = "path.invalid";
    public const string ConfigurationInvalid = "configuration.invalid";
    public const string UsageInvalid = "usage.invalid";
    public const string EnvironmentUnsupported = "environment.unsupported";
    public const string AliasMismatch = "alias.mismatch";
    public const string InputFailed = "input.failed";
    public const string InputUnsupported = "input.unsupported-entry";
    public const string ProviderFailed = "provider.failed";
    public const string ProviderProtocol = "provider.protocol";
    public const string GitFailed = "git.failed";
    public const string ProcessFailed = "process.start-failed";
    public const string StoreCorrupt = "store.corrupt";
    public const string StoreRevisionInvalid = "store.revision-invalid";
    public const string StoreUnavailable = "store.unavailable";
    public const string StoreRecoveryRequired = "store.recovery-required";
    public const string SyncNoRemote = "sync.no-remote";
    public const string SyncRemoteUnavailable = "sync.remote-unavailable";
    public const string SyncBranchCollision = "sync.branch-collision";
    public const string SyncHistoryRewritten = "sync.history-rewritten";
    public const string SyncRemoteCorrupt = "sync.remote-corrupt";
    public const string SyncPushRejected = "sync.push-rejected";
    public const string SyncContention = "sync.contention";
    public const string SyncWarning = "sync.warning";
    public const string SyncNotSupported = "sync.not-supported";
    public const string EventsUnavailable = "events.unavailable";
    public const string EventsDelivery = "events.delivery";
    public const string ChildAborted = "child.aborted";
    public const string Cancelled = "invocation.cancelled";
    public const string InternalError = "internal.error";
    public const string InputsChanged = "inputs.changed";
    public const string EvidenceSuperseded = "evidence.superseded";
    public const string EvidenceCleanupFailed = "evidence.cleanup-failed";
    public const string InvocationNested = "invocation.nested";
    public const string InvocationProtocol = "invocation.protocol";
    public const string IntegrationIncompatible = "integration.incompatible";
    public const string IntegrationIncomplete = "integration.incomplete";
    public const string CompositionIncomplete = "composition.incomplete";
    public const string IntegrationDiagnostic = "integration.diagnostic";
    public const string IntegrationDiagnosticsDropped = "integration.diagnostics-dropped";
    public const string IntegrationSilent = "integration.silent";
    public const string GenericEvidenceIgnored = "integration.generic-evidence-ignored";
}