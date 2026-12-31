using System.Collections.Immutable;
using System.Diagnostics;

using Grpc.Core;
using Grpc.Net.Client;

using Notaro.Inputs;
using Notaro.Json;
using Notaro.Processes;

using Proto = Notaro.Protocols.Provider.V1;

namespace Notaro.Providers;

/// <summary>
/// A provider process that serves gRPC for the duration of one invocation. It starts with the first call, once, and ends
/// when its standard input closes. See docs/design/service-protocol.md.
/// </summary>
internal sealed class ServiceProcess : IAsyncDisposable
{
    public const string EndpointVariable = "NOTARO_SERVICE_ENDPOINT";
    private static readonly TimeSpan s_startup = TimeSpan.FromSeconds(30), s_shutdown = TimeSpan.FromSeconds(5);
    private readonly string _name;
    private readonly ImmutableArray<string> _command;
    private readonly ProviderDirectory _mode;
    private readonly ProviderPaths _paths;
    private readonly CancellationTokenSource _disposed = new();
    private readonly Lock _lock = new();
    private Task<GrpcChannel>? _channel;
    private Process? _process;
    private LocalSocket? _socket;

    public ServiceProcess(string name, ImmutableArray<string> command, ProviderDirectory mode, ProviderPaths paths)
        => (_name, _command, _mode, _paths) = (name, command, mode, paths);

    public string WorkspaceRoot => _paths.Root;

    public async Task<T> CallAsync<T>(Proto.ProviderRole role, Func<GrpcChannel, CallOptions, AsyncUnaryCall<T>> call, CancellationToken cancellationToken)
    {
        try
        {
            Task<GrpcChannel> started;
            lock (_lock)
            {
                // Not cancelled with the first caller: others may be waiting for the same process.
                ObjectDisposedException.ThrowIf(_disposed.IsCancellationRequested, this);
                started = _channel ??= StartAsync(role, _disposed.Token);
            }

            GrpcChannel channel = await started.WaitAsync(cancellationToken).ConfigureAwait(false);
            return await call(channel, new CallOptions(cancellationToken: cancellationToken)).ConfigureAwait(false);
        }
        catch (RpcException e) when (e.StatusCode == StatusCode.Cancelled && cancellationToken.IsCancellationRequested)
        {
            throw new OperationCanceledException(e.Message, e, cancellationToken);
        }
        catch (RpcException e) when (e.StatusCode != StatusCode.Unimplemented)
        {
            // Never retried: a mutation may already have happened.
            throw new NotaroException(DiagnosticCodes.ProviderFailed, $"Service '{_name}' failed with status {e.StatusCode}.", e);
        }
    }

    /// <summary>Reads a response, so that every violation is reported as a protocol error of this service.</summary>
    public T Read<T>(Func<T> read)
    {
        try
        {
            return read();
        }
        catch (NotaroException e)
        {
            throw new NotaroException(DiagnosticCodes.ProviderProtocol, $"Service '{_name}' returned an invalid response: {e.Message}", e);
        }
    }

    public NotaroException Unimplemented(RpcException e) => new(DiagnosticCodes.ProviderProtocol, $"Service '{_name}' does not implement a mandatory operation.", e);

    public async ValueTask DisposeAsync()
    {
        Task<GrpcChannel>? channel;
        lock (_lock)
        {
            if (_disposed.IsCancellationRequested)
            {
                return;
            }

            _disposed.Cancel();
            channel = _channel;
        }

        if (channel is not null)
        {
            await ((Task)channel).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            if (channel.IsCompletedSuccessfully)
            {
                (await channel.ConfigureAwait(false)).Dispose();
            }
        }

        if (_process is { } process)
        {
            try
            {
                process.StandardInput.Close();
                using var timeout = new CancellationTokenSource(s_shutdown);
                await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            }
            catch (Exception e) when (e is OperationCanceledException or IOException)
            {
                ProcessRunner.Kill(process);

                // Until it is gone, Windows does not let anybody delete its socket.
                await process.WaitForExitAsync(CancellationToken.None).WaitAsync(s_shutdown).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }

            process.Dispose();
        }

        _socket?.Dispose();
    }

    private async Task<GrpcChannel> StartAsync(Proto.ProviderRole role, CancellationToken cancellationToken)
    {
        await Task.Yield();
        _socket = new LocalSocket("service");
        ProcessStartInfo start = ProcessRunner.CreateStartInfo(_command, _paths.Resolve(_mode, new ValidationContext(PortablePath.Root)));
        start.RedirectStandardInput = start.RedirectStandardOutput = start.RedirectStandardError = true;
        start.CreateNoWindow = true;
        start.Environment[EndpointVariable] = _socket.Descriptor;
        Process process = _process = ProcessRunner.Start(start);
        process.OutputDataReceived += (_, e) => Report(e.Data);
        process.ErrorDataReceived += (_, e) => Report(e.Data);
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        GrpcChannel channel = LocalSocket.Connect(_socket.Descriptor);
        try
        {
            Proto.DescribeResponse description = await DescribeAsync(channel, process, cancellationToken).ConfigureAwait(false);
            return description.Role == role ? channel
                : throw new NotaroException(DiagnosticCodes.ProviderProtocol, $"Service '{_name}' has the role {description.Role}, but it is configured as {role}.");
        }
        catch
        {
            channel.Dispose();
            throw;
        }
    }

    private async Task<Proto.DescribeResponse> DescribeAsync(GrpcChannel channel, Process process, CancellationToken cancellationToken)
    {
        var client = new Proto.ProviderDiscovery.ProviderDiscoveryClient(channel);
        long deadline = Environment.TickCount64 + (long)s_startup.TotalMilliseconds;
        while (true)
        {
            try
            {
                // Bounds a service that accepts the connection but never answers.
                return await client.DescribeAsync(new Proto.DescribeRequest(), deadline: DateTime.UtcNow + s_startup, cancellationToken: cancellationToken).ConfigureAwait(false);
            }
            // Without an answer from the service, whatever the transport reports only means that it is not ready yet.
            catch (RpcException e) when ((e.StatusCode == StatusCode.Unavailable || e.Status.DebugException is HttpRequestException) && !process.HasExited && Environment.TickCount64 < deadline)
            {
                await Task.Delay(25, cancellationToken).ConfigureAwait(false);
            }
            catch (RpcException e) when (!cancellationToken.IsCancellationRequested)
            {
                throw new NotaroException(DiagnosticCodes.ProviderFailed, process.HasExited
                    ? $"Service '{_name}' exited with code {process.ExitCode} before it was ready."
                    : $"Service '{_name}' did not become ready ({e.StatusCode}).", e);
            }
        }
    }

    private void Report(string? line)
    {
        if (line is not null)
        {
            _paths.Diagnostics?.Invoke(line + Environment.NewLine);
        }
    }
}

internal sealed class ServiceInput(ServiceProcess service) : IInputProvider
{
    public async Task<FingerprintContribution> GetContributionAsync(Validation validation, ValidationContext context, CancellationToken cancellationToken)
    {
        var request = new Proto.ContributionRequest
        {
            Validation = new Proto.Validation { Identity = validation.Identity.Value },
            Context = new Proto.ValidationContext { WorkingDirectory = context.WorkingDirectory.ToPhysical(service.WorkspaceRoot) },
        };
        if (validation.Target is { } target)
        {
            request.Validation.Target = target.Value;
        }

        try
        {
            Proto.ContributionResponse response = await service.CallAsync(Proto.ProviderRole.Input,
                (channel, options) => new Proto.InputProvider.InputProviderClient(channel).GetContributionAsync(request, options), cancellationToken).ConfigureAwait(false);
            return service.Read(() => response.Provenance is { Identity.Length: > 0, Version.Length: > 0 } provenance
                ? new FingerprintContribution(CanonicalJson.Parse(response.Value.Span), new ProviderProvenance(provenance.Identity, provenance.Version))
                : throw new NotaroException(DiagnosticCodes.ProviderProtocol, "The provenance needs an identity and a version that are not empty."));
        }
        catch (RpcException e)
        {
            throw service.Unimplemented(e);
        }
    }
}

internal sealed class ServiceStore(ServiceProcess service) : IValidationStore, IValidationStoreSynchronization
{
    public async Task<IReadOnlyDictionary<ValidationFingerprint, ValidationLookup>> FindAsync(IReadOnlyCollection<ValidationFingerprint> fingerprints, CancellationToken cancellationToken)
    {
        ValidationFingerprint[] requested = [.. fingerprints.Distinct()];
        Proto.FindResponse response = await CallAsync((client, options) => client.FindAsync(new Proto.FindRequest { Fingerprints = { requested.Select(static f => f.Value) } }, options), cancellationToken).ConfigureAwait(false);
        return service.Read(() => StoreResponses.Check(requested, requested.ToDictionary(static f => f, f => response.Lookups.TryGetValue(f.Value, out Proto.ValidationLookup? lookup)
            ? new ValidationLookup(lookup.Record is null ? (ValidationRecord?)null : RecordProto.Read(lookup.Record), new StoreRevision(lookup.Revision))
            : throw new NotaroException(DiagnosticCodes.ProviderProtocol, "A lookup is missing.")), response.Lookups.Count));
    }

    public Task<StoreMutationResult> PutAsync(ValidationRecord record, StoreRevision observedRevision, CancellationToken cancellationToken)
        => MutateAsync((client, options) => client.PutAsync(new Proto.PutRequest { Record = RecordProto.Write(record), ObservedRevision = observedRevision.Value }, options), cancellationToken);

    public Task<StoreMutationResult> RemoveAsync(ValidationFingerprint fingerprint, StoreRevision observedRevision, CancellationToken cancellationToken)
        => MutateAsync((client, options) => client.RemoveAsync(new Proto.RemoveRequest { Fingerprint = fingerprint.Value, ObservedRevision = observedRevision.Value }, options), cancellationToken);

    public Task<SynchronizationResult> RefreshAsync(CancellationToken cancellationToken)
        => SynchronizeAsync((client, options) => client.RefreshAsync(new Proto.RefreshRequest(), options), cancellationToken);

    public Task<SynchronizationResult> PublishAsync(CancellationToken cancellationToken)
        => SynchronizeAsync((client, options) => client.PublishAsync(new Proto.PublishRequest(), options), cancellationToken);

    private async Task<StoreMutationResult> MutateAsync(Func<Proto.ValidationStore.ValidationStoreClient, CallOptions, AsyncUnaryCall<Proto.MutationResponse>> call, CancellationToken cancellationToken)
    {
        Proto.MutationResponse response = await CallAsync(call, cancellationToken).ConfigureAwait(false);
        return service.Read(() => response.Result switch
        {
            Proto.MutationResult.Applied => StoreMutationResult.Applied,
            Proto.MutationResult.Superseded => StoreMutationResult.Superseded,
            Proto.MutationResult.Unchanged => StoreMutationResult.Unchanged,
            _ => throw new NotaroException(DiagnosticCodes.ProviderProtocol, "Unknown mutation result."),
        });
    }

    private async Task<T> CallAsync<T>(Func<Proto.ValidationStore.ValidationStoreClient, CallOptions, AsyncUnaryCall<T>> call, CancellationToken cancellationToken)
    {
        try
        {
            return await service.CallAsync(Proto.ProviderRole.Store, (channel, options) => call(new Proto.ValidationStore.ValidationStoreClient(channel), options), cancellationToken).ConfigureAwait(false);
        }
        catch (RpcException e)
        {
            throw service.Unimplemented(e);
        }
    }

    private async Task<SynchronizationResult> SynchronizeAsync(Func<Proto.StoreSynchronization.StoreSynchronizationClient, CallOptions, AsyncUnaryCall<Proto.SynchronizationResponse>> call, CancellationToken cancellationToken)
    {
        Proto.SynchronizationResponse response;
        try
        {
            response = await service.CallAsync(Proto.ProviderRole.Store, (channel, options) => call(new Proto.StoreSynchronization.StoreSynchronizationClient(channel), options), cancellationToken).ConfigureAwait(false);
        }
        catch (RpcException)
        {
            // Synchronization is an optional capability.
            return SynchronizationResult.NotSupported;
        }

        return service.Read(() => response.Result switch
        {
            Proto.SynchronizationResult.Completed => SynchronizationResult.Completed,
            Proto.SynchronizationResult.NotSupported => SynchronizationResult.NotSupported,
            _ => throw new NotaroException(DiagnosticCodes.ProviderProtocol, "Unknown synchronization result."),
        });
    }
}