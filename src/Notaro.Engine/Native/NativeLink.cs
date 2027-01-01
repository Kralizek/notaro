using System.Collections.Immutable;
using System.Text;
using System.Text.Json;

using Grpc.Core;

using Notaro.Configuration;
using Notaro.Inputs;
using Notaro.Invocations;
using Notaro.Json;
using Notaro.Providers;
using Notaro.Storage;

using Proto = Notaro.Protocols.Invocation.V1;

namespace Notaro.Native;

/// <summary>
/// Where a native integration declares, begins and completes its parts: the coordinator of the explicit invocation around it,
/// or the same rules in this process when there is none. An invocation that exists always wins, even when it does not answer.
/// </summary>
internal sealed class NativeLink : IAsyncDisposable
{
    public const string ForceVariable = "NOTARO_FORCE";
    private static readonly TimeSpan s_timeout = TimeSpan.FromMinutes(10);
    private readonly DiagnosticBag _diagnostics = new();
    private readonly InvocationClient? _client;
    private readonly InvocationCoordinator? _coordinator;
    private readonly ProviderScope? _scope;

    private NativeLink(InvocationDescriptor invocation) => (Invocation, Root, _client) = (invocation, invocation.Root, new InvocationClient(invocation.Endpoint));

    private NativeLink(WorkspaceConfiguration configuration, ProviderScope scope, InputSet inputs, IValidationStore store, string attester, EventStream events)
    {
        (Root, _scope) = (configuration.Root, scope);
        _coordinator = new InvocationCoordinator(new NotaroEngine(inputs, store, attester), inputs, null, IsForced(), events, _diagnostics);
    }

    /// <summary>Null when the native command runs on its own.</summary>
    public InvocationDescriptor? Invocation { get; }

    /// <summary>True inside an explicit invocation, whatever its state.</summary>
    public static bool HasInvocation => Environment.GetEnvironmentVariable(InvocationDescriptor.Variable) is { Length: > 0 };

    public string Root { get; }

    /// <summary>Everything worth telling the user of a standalone run. An explicit invocation reports for itself.</summary>
    public ImmutableArray<string> Notes => [.. _diagnostics.ToImmutable().Where(static d => d.FromIntegration || d.Severity != DiagnosticSeverity.Info).Select(static d => d.Message).Distinct()];

    /// <summary>
    /// A value of <see cref="ForceVariable"/> that the explicit invocation overrules, in words that do not repeat an unexpected
    /// value. Null without such a conflict. Only whoever started the invocation decides about force.
    /// </summary>
    public static string? GetOverruledForce(InvocationDescriptor? invocation) => invocation is null ? null : Environment.GetEnvironmentVariable(ForceVariable) switch
    {
        null or "" => null,
        "true" => invocation.Force ? null : $"{ForceVariable}=true",
        "false" => invocation.Force ? $"{ForceVariable}=false" : null,
        _ => $"the value of {ForceVariable}",
    };

    /// <param name="directory">Where the native command was started. The configuration is found from here, as the CLI does.</param>
    public static async Task<NativeLink> OpenAsync(string directory)
    {
        if (HasInvocation)
        {
            string text = Environment.GetEnvironmentVariable(InvocationDescriptor.Variable)!;
            try
            {
                return new NativeLink(InvocationDescriptor.Read(text));
            }
            catch (NotaroException)
            {
                await AnnounceIncompatibleAsync(text).ConfigureAwait(false);
                throw;
            }
        }

        WorkspaceConfiguration configuration = ConfigurationResolver.Resolve(directory);
        var scope = new ProviderScope(new ProviderPaths(configuration.Root, configuration.ConfigurationDirectory, null));
        try
        {
            InputSet inputs = InputFactory.Create(configuration, scope);
            IValidationStore store = await StoreFactory.CreateAsync(configuration, scope, default).ConfigureAwait(false);
            string attester = await Attester.ResolveAsync(configuration.Root, default).ConfigureAwait(false);
            EventStream events = await EventStream.OpenAsync(null, "", new DiagnosticBag(), default).ConfigureAwait(false);
            return new NativeLink(configuration, scope, inputs, store, attester, events);
        }
        catch
        {
            await scope.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>
    /// Announces the parts and observes the inputs of those with a descriptor. Give a descriptor only while nothing has been built.
    /// </summary>
    /// <param name="diagnostics">About the invocation as a whole.</param>
    public async Task<IReadOnlyDictionary<string, (bool Reuse, CaptureResult? Captured)>> DeclareAsync(bool complete, IEnumerable<(string Id, ValidationPart? Part)> parts, params IEnumerable<Diagnostic> diagnostics)
    {
        var request = new Proto.DeclareRequest { Complete = complete, Diagnostics = { diagnostics.Select(IntegrationDiagnostics.Write) } };
        request.Parts.AddRange(parts.Select(static p =>
        {
            var declared = new Proto.DeclaredPart { PartId = p.Id };
            if (p.Part is { } part)
            {
                declared.Part = RecordProto.WritePart(part);
            }

            return declared;
        }));
        Proto.DeclareResponse response = await CallAsync(c => c.DeclareAsync(request, Timeout()), c => c.DeclareAsync(request)).ConfigureAwait(false);
        IReadOnlyDictionary<string, CaptureResult> captured = _coordinator?.GetCaptured() ?? ImmutableDictionary<string, CaptureResult>.Empty;
        return response.Planned.ToDictionary(static p => p.PartId, p => (p.Decision == Proto.ExecutionDecision.Reuse, captured.GetValueOrDefault(p.PartId)), StringComparer.Ordinal);
    }

    /// <summary>Continues a standalone run with what its entry observed before the build.</summary>
    public void Restore(SessionPart part)
    {
        if (part.Captured is { } captured)
        {
            _coordinator?.Restore(part.PartId, part.Part, captured);
        }
    }

    /// <param name="diagnostics">About this part. They explain the other arguments and change nothing.</param>
    public Task<Proto.BeginResponse> BeginAsync(string partId, ValidationPart part, bool partial, bool reuseAllowed, bool evidenceEligible, params IEnumerable<Diagnostic> diagnostics)
    {
        var request = new Proto.BeginRequest
        {
            PartId = partId,
            Part = RecordProto.WritePart(part),
            Partial = partial,
            ReuseAllowed = reuseAllowed,
            EvidenceEligible = evidenceEligible,
            Diagnostics = { diagnostics.Select(IntegrationDiagnostics.Write) },
        };
        return CallAsync(c => c.BeginAsync(request, Timeout()), c => c.BeginAsync(request));
    }

    /// <param name="diagnostics">About the part of this execution.</param>
    public Task<Proto.CompleteResponse> CompleteAsync(Proto.CompleteRequest request, params IEnumerable<Diagnostic> diagnostics)
    {
        request.Diagnostics.AddRange(diagnostics.Select(IntegrationDiagnostics.Write));
        return CallAsync(c => c.CompleteAsync(request, Timeout()), c => c.CompleteAsync(request));
    }

    public async ValueTask DisposeAsync()
    {
        _client?.Dispose();
        if (_scope is not null)
        {
            await _scope.DisposeAsync().ConfigureAwait(false);
        }
    }

    private static CancellationToken Timeout() => new CancellationTokenSource(s_timeout).Token;

    private static bool IsForced() => Environment.GetEnvironmentVariable(ForceVariable) switch
    {
        null or "" or "false" => false,
        "true" => true,
        _ => throw new NotaroException(DiagnosticCodes.UsageInvalid, $"{ForceVariable} must be 'true' or 'false'."),
    };

    private async Task<T> CallAsync<T>(Func<InvocationClient, Task<T>> remote, Func<InvocationCoordinator, Task<T>> local)
    {
        try
        {
            return await (_client is not null ? remote(_client) : local(_coordinator!)).ConfigureAwait(false);
        }
        catch (RpcException e)
        {
            throw new NotaroException(DiagnosticCodes.InvocationProtocol, $"'notaro run' did not accept a call: {e.Status.Detail}", e);
        }
    }

    /// <summary>An invocation that this version cannot take part in must not mistake it for silence.</summary>
    private static async Task AnnounceIncompatibleAsync(string descriptor)
    {
        try
        {
            using var client = new InvocationClient(CanonicalJson.Parse(Encoding.UTF8.GetBytes(descriptor)).RequiredString("endpoint", DiagnosticCodes.InvocationProtocol));
            _ = await client.DeclareAsync(new Proto.DeclareRequest { Complete = false }, Timeout()).ConfigureAwait(false);
        }
        catch (Exception e) when (e is RpcException or NotaroException or JsonException)
        {
            // The call itself is the announcement.
        }
    }
}