using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Nodes;

using Notaro.Inputs;
using Notaro.Json;
using Notaro.Processes;

namespace Notaro.Providers;

/// <summary>JSON over standard input and output: one process per operation. See docs/design/plugin-protocol.md.</summary>
internal sealed class PluginProcess(string name, ImmutableArray<string> command, ProviderDirectory mode, ProviderPaths paths)
{
    public const string Code = DiagnosticCodes.ProviderProtocol;

    public string WorkspaceRoot => paths.Root;

    public async Task<JsonElement> CallAsync(string operation, JsonObject request, ValidationContext? context, CancellationToken cancellationToken)
    {
        request["version"] = 1;
        request["operation"] = operation;
        string directory = paths.Resolve(mode, context ?? new ValidationContext(PortablePath.Root));
        ProcessResult result = await ProcessRunner.RunAsync(ProcessRunner.CreateStartInfo(command, directory), CanonicalJson.Serialize(request), cancellationToken).ConfigureAwait(false);
        paths.Diagnostics?.Invoke(result.Error);
        if (result.ExitCode != 0)
        {
            // Never retried: a mutation may already have happened.
            throw new NotaroException(DiagnosticCodes.ProviderFailed, $"Plugin '{name}' failed '{operation}' with exit code {result.ExitCode}.");
        }

        return Read(name, operation, () =>
        {
            JsonElement response = CanonicalJson.Parse(result.Output);
            response.RequireVersion(1, Code);
            return response;
        });
    }

    /// <summary>Reads a response, so that every violation is reported as a protocol error of this plugin.</summary>
    public T Read<T>(string operation, Func<T> read) => Read(name, operation, read);

    private static T Read<T>(string name, string operation, Func<T> read)
    {
        try
        {
            return read();
        }
        catch (NotaroException e)
        {
            throw new NotaroException(Code, $"Plugin '{name}' returned an invalid response to '{operation}': {e.Message}", e);
        }
    }
}

internal sealed class PluginInput(PluginProcess plugin) : IInputProvider
{
    public async Task<FingerprintContribution> GetContributionAsync(Validation validation, ValidationContext context, CancellationToken cancellationToken)
    {
        var described = new JsonObject { ["identity"] = validation.Identity.Value };
        if (validation.Target is { } target)
        {
            described["target"] = target.Value;
        }

        JsonElement response = await plugin.CallAsync("getContribution", new JsonObject
        {
            ["validation"] = described,
            ["context"] = new JsonObject { ["workingDirectory"] = context.WorkingDirectory.ToPhysical(plugin.WorkspaceRoot) },
        }, context, cancellationToken).ConfigureAwait(false);
        return plugin.Read("getContribution", () =>
        {
            JsonElement provenance = response.Required("provenance", PluginProcess.Code);
            string identity = provenance.RequiredString("identity", PluginProcess.Code), version = provenance.RequiredString("version", PluginProcess.Code);
            // Protobuf cannot tell an empty string from a missing one, so neither protocol accepts it.
            return identity.Length > 0 && version.Length > 0
                ? new FingerprintContribution(response.Required("value", PluginProcess.Code), new ProviderProvenance(identity, version))
                : throw new NotaroException(PluginProcess.Code, "The provenance needs an identity and a version that are not empty.");
        });
    }
}

internal sealed class PluginStore(PluginProcess plugin) : IValidationStore, IValidationStoreSynchronization
{
    private const string Code = PluginProcess.Code;

    public async Task<IReadOnlyDictionary<ValidationFingerprint, ValidationLookup>> FindAsync(IReadOnlyCollection<ValidationFingerprint> fingerprints, CancellationToken cancellationToken)
    {
        ValidationFingerprint[] requested = [.. fingerprints.Distinct()];
        JsonElement response = await plugin.CallAsync("find", new JsonObject
        {
            ["fingerprints"] = new JsonArray([.. requested.Select(static f => JsonValue.Create(f.Value))]),
        }, null, cancellationToken).ConfigureAwait(false);
        return plugin.Read("find", () =>
        {
            JsonElement lookups = response.Required("lookups", Code);
            return StoreResponses.Check(requested, requested.ToDictionary(static f => f, f =>
            {
                JsonElement lookup = lookups.Required(f.Value, Code), record = lookup.Required("record", Code);
                return new ValidationLookup(record.ValueKind == JsonValueKind.Null ? (ValidationRecord?)null : RecordJson.Read(record), new StoreRevision(lookup.RequiredString("revision", Code)));
            }), lookups.EnumerateObject().Count());
        });
    }

    public Task<StoreMutationResult> PutAsync(ValidationRecord record, StoreRevision observedRevision, CancellationToken cancellationToken)
        => MutateAsync("put", new JsonObject { ["record"] = RecordJson.Write(record), ["observedRevision"] = observedRevision.Value }, cancellationToken);

    public Task<StoreMutationResult> RemoveAsync(ValidationFingerprint fingerprint, StoreRevision observedRevision, CancellationToken cancellationToken)
        => MutateAsync("remove", new JsonObject { ["fingerprint"] = fingerprint.Value, ["observedRevision"] = observedRevision.Value }, cancellationToken);

    public Task<SynchronizationResult> RefreshAsync(CancellationToken cancellationToken) => SynchronizeAsync("refresh", cancellationToken);

    public Task<SynchronizationResult> PublishAsync(CancellationToken cancellationToken) => SynchronizeAsync("publish", cancellationToken);

    private async Task<StoreMutationResult> MutateAsync(string operation, JsonObject request, CancellationToken cancellationToken)
    {
        JsonElement response = await plugin.CallAsync(operation, request, null, cancellationToken).ConfigureAwait(false);
        return plugin.Read(operation, () => response.RequiredString("result", Code) switch
        {
            "applied" => StoreMutationResult.Applied,
            "superseded" => StoreMutationResult.Superseded,
            "unchanged" => StoreMutationResult.Unchanged,
            _ => throw new NotaroException(Code, "Unknown mutation result."),
        });
    }

    private async Task<SynchronizationResult> SynchronizeAsync(string operation, CancellationToken cancellationToken)
    {
        JsonElement response = await plugin.CallAsync(operation, [], null, cancellationToken).ConfigureAwait(false);
        return plugin.Read(operation, () => response.RequiredString("result", Code) switch
        {
            "completed" => SynchronizationResult.Completed,
            "notSupported" => SynchronizationResult.NotSupported,
            _ => throw new NotaroException(Code, "Unknown synchronization result."),
        });
    }
}

internal static class StoreResponses
{
    /// <summary>A store that answers for the wrong key could turn a miss into evidence.</summary>
    public static IReadOnlyDictionary<ValidationFingerprint, ValidationLookup> Check(
        ValidationFingerprint[] requested, Dictionary<ValidationFingerprint, ValidationLookup> lookups, int returned)
    {
        if (returned != requested.Length || lookups.Any(static l => l.Value.Revision.Value.Length == 0 || (l.Value.Record is { } record && record.Fingerprint != l.Key)))
        {
            throw new NotaroException(DiagnosticCodes.ProviderProtocol, "The lookups do not match the requested fingerprints.");
        }

        return lookups;
    }
}