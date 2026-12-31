using Google.Protobuf;

using Grpc.Core;

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

using Notaro.Providers;
using Notaro.Storage;

using Proto = Notaro.Protocols.Provider.V1;

namespace Notaro.Engine.IntegrationTests;

/// <summary>A managed gRPC provider. The first extra argument is a folder where every process leaves a marker.</summary>
internal static class ServiceFixture
{
    public static async Task<int> RunAsync(string mode, string[] arguments)
    {
        string directory = arguments[0];
        await File.WriteAllTextAsync(Path.Combine(directory, $"started-{Environment.ProcessId}"), "");
        if (mode == "exit")
        {
            return 9;
        }

        await Task.Delay(mode == "slow" ? 1500 : 0);
        WebApplicationBuilder builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.Services.AddGrpc();
        builder.Services.AddSingleton(new Settings(mode, directory));
        builder.WebHost.ConfigureKestrel(k =>
        {
            // By default, Kestrel resets a request whose body pauses for 5 seconds, which happens on a busy machine.
            (k.Limits.MinRequestBodyDataRate, k.Limits.MinResponseDataRate) = (null, null);
            k.ListenUnixSocket(Environment.GetEnvironmentVariable(ServiceProcess.EndpointVariable)!["unix:".Length..], o => o.Protocols = HttpProtocols.Http2);
        });
        WebApplication app = builder.Build();
        app.MapGrpcService<Discovery>();
        app.MapGrpcService<Input>();
        if (mode != "no-store")
        {
            app.MapGrpcService<Store>();
        }

        await app.StartAsync();
        await Console.OpenStandardInput().CopyToAsync(Stream.Null);
        if (mode == "stubborn")
        {
            await Task.Delay(Timeout.Infinite);
        }

        await app.StopAsync();
        await File.WriteAllTextAsync(Path.Combine(directory, $"stopped-{Environment.ProcessId}"), "");
        return 0;
    }

    internal sealed record Settings(string Mode, string Directory);

    internal sealed class Discovery(Settings settings) : Proto.ProviderDiscovery.ProviderDiscoveryBase
    {
        public override Task<Proto.DescribeResponse> Describe(Proto.DescribeRequest request, ServerCallContext context)
            => Task.FromResult(new Proto.DescribeResponse { Role = settings.Mode.Contains("store", StringComparison.Ordinal) ? Proto.ProviderRole.Store : Proto.ProviderRole.Input });
    }

    internal sealed class Input(Settings settings) : Proto.InputProvider.InputProviderBase
    {
        public override async Task<Proto.ContributionResponse> GetContribution(Proto.ContributionRequest request, ServerCallContext context)
        {
            if (settings.Mode == "hang")
            {
                await Task.Delay(Timeout.Infinite, context.CancellationToken);
            }

            if (settings.Mode == "die")
            {
                Environment.Exit(3);
            }

            var response = new Proto.ContributionResponse
            {
                Value = ByteString.CopyFromUtf8(settings.Mode switch
                {
                    "empty" => "",
                    "null" => "null",
                    _ => $"{{\"hasTarget\":{(request.Validation.HasTarget ? "true" : "false")},\"pid\":{Environment.ProcessId}}}",
                }),
            };
            if (settings.Mode != "no-provenance")
            {
                response.Provenance = new Proto.ProviderProvenance { Identity = settings.Mode == "empty-identity" ? "" : "fixture", Version = settings.Mode == "empty-version" ? "" : "1.0.0" };
            }

            return response;
        }
    }

    internal sealed class Store(Settings settings) : Proto.ValidationStore.ValidationStoreBase
    {
        private readonly LocalStore _store = new(settings.Directory, "service");

        public override async Task<Proto.FindResponse> Find(Proto.FindRequest request, ServerCallContext context)
        {
            var response = new Proto.FindResponse();
            foreach ((ValidationFingerprint key, ValidationLookup lookup) in await _store.FindAsync([.. request.Fingerprints.Select(f => new ValidationFingerprint(f))], context.CancellationToken))
            {
                response.Lookups.Add(key.Value, new Proto.ValidationLookup { Revision = lookup.Revision.Value, Record = lookup.Record is { } record ? RecordProto.Write(record) : null });
            }

            return response;
        }

        public override async Task<Proto.MutationResponse> Put(Proto.PutRequest request, ServerCallContext context)
            => Response(await CheckedAsync(() => _store.PutAsync(RecordProto.Read(request.Record), new StoreRevision(request.ObservedRevision), context.CancellationToken)));

        public override async Task<Proto.MutationResponse> Remove(Proto.RemoveRequest request, ServerCallContext context)
            => Response(await CheckedAsync(() => _store.RemoveAsync(new ValidationFingerprint(request.Fingerprint), new StoreRevision(request.ObservedRevision), context.CancellationToken)));

        private static async Task<StoreMutationResult> CheckedAsync(Func<Task<StoreMutationResult>> mutation)
        {
            try
            {
                return await mutation();
            }
            catch (NotaroException e)
            {
                throw new RpcException(new Status(StatusCode.InvalidArgument, e.Message));
            }
        }

        private static Proto.MutationResponse Response(StoreMutationResult result) => new()
        {
            Result = result switch
            {
                StoreMutationResult.Applied => Proto.MutationResult.Applied,
                StoreMutationResult.Superseded => Proto.MutationResult.Superseded,
                _ => Proto.MutationResult.Unchanged,
            },
        };
    }
}