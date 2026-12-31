using Grpc.Core;

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

using Notaro.Invocations;
using Notaro.Processes;

using Proto = Notaro.Protocols.Invocation.V1;

namespace Notaro.Cli;

/// <summary>Serves the coordinator of one invocation on a private Unix domain socket.</summary>
internal sealed class CoordinatorServer : ICoordinatorEndpoint
{
    private static readonly TimeSpan s_drain = TimeSpan.FromSeconds(5);
    private readonly WebApplication _application;
    private readonly LocalSocket _socket;

    private CoordinatorServer(WebApplication application, LocalSocket socket) => (_application, _socket) = (application, socket);

    public string Descriptor => _socket.Descriptor;

    public static async Task<ICoordinatorEndpoint> StartAsync(InvocationCoordinator coordinator, CancellationToken cancellationToken)
    {
        var socket = new LocalSocket("run");
        try
        {
            // The empty builder reads no settings from the workspace or the environment, and has no signal handling of its own.
            WebApplicationBuilder builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions());
            builder.WebHost.UseKestrelCore().ConfigureKestrel(k =>
            {
                // The peers are processes of the same user. A slow one is waiting for the processor and must not be disconnected.
                (k.Limits.MinRequestBodyDataRate, k.Limits.MinResponseDataRate) = (null, null);
                k.ListenUnixSocket(socket.SocketPath, static o => o.Protocols = HttpProtocols.Http2);
            });
            builder.Services.AddRoutingCore();
            builder.Services.AddGrpc();
            builder.Services.AddSingleton(coordinator);
            builder.Services.AddSingleton<IHostLifetime, NoLifetime>();
            builder.Services.Configure<HostOptions>(static o => o.ShutdownTimeout = s_drain);
            WebApplication application = builder.Build();
            application.UseRouting();
            application.MapGrpcService<Service>();
            await application.StartAsync(cancellationToken);
            return new CoordinatorServer(application, socket);
        }
        catch (Exception e) when (e is IOException or System.Net.Sockets.SocketException or InvalidOperationException)
        {
            socket.Dispose();
            throw new NotaroException(DiagnosticCodes.InvocationProtocol, $"The private endpoint for native integrations could not be opened: {e.Message}", e);
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _application.StopAsync();
        await _application.DisposeAsync();
        _socket.Dispose();
    }

    private sealed class NoLifetime : IHostLifetime
    {
        public Task WaitForStartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class Service(InvocationCoordinator coordinator) : Proto.InvocationCoordinator.InvocationCoordinatorBase
    {
        public override Task<Proto.DeclareResponse> Declare(Proto.DeclareRequest request, ServerCallContext context) => HandleAsync(context, () => coordinator.DeclareAsync(request));

        public override Task<Proto.BeginResponse> Begin(Proto.BeginRequest request, ServerCallContext context) => HandleAsync(context, () => coordinator.BeginAsync(request));

        public override Task<Proto.CompleteResponse> Complete(Proto.CompleteRequest request, ServerCallContext context) => HandleAsync(context, () => coordinator.CompleteAsync(request));

        private async Task<T> HandleAsync<T>(ServerCallContext context, Func<Task<T>> action)
        {
            coordinator.Announce();
            try
            {
                string? version = context.RequestHeaders.GetValue(InvocationClient.VersionHeader);
                return version == "1" ? await action() : throw coordinator.Reject(DiagnosticCodes.IntegrationIncompatible,
                    $"A native integration uses protocol version '{version ?? "none"}', but this version of notaro supports '1'. Use the same version of the integration package and the executable.");
            }
            catch (NotaroException e)
            {
                StatusCode status = e.Code == DiagnosticCodes.IntegrationIncompatible ? StatusCode.FailedPrecondition : e.Code == DiagnosticCodes.InvocationProtocol ? StatusCode.InvalidArgument : StatusCode.Internal;
                throw new RpcException(new Status(status, e.Message));
            }
        }
    }
}