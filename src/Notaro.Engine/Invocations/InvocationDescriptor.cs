using System.Collections.Immutable;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

using Grpc.Core;
using Grpc.Net.Client;

using Notaro.Json;
using Notaro.Processes;

using Proto = Notaro.Protocols.Invocation.V1;

namespace Notaro.Invocations;

/// <summary>How an explicit invocation announces itself to the processes below it. It exists only in their environment.</summary>
internal sealed record InvocationDescriptor(string Endpoint, string Root, string? ConfigurationPath, string WorkingDirectory, ImmutableArray<string> Arguments, bool Force, string Attester)
{
    public const string Variable = "NOTARO_INVOCATION";
    public const int Version = 1;
    private const string Code = DiagnosticCodes.InvocationProtocol;

    public string Write() => new JsonObject
    {
        ["version"] = Version,
        ["endpoint"] = Endpoint,
        ["root"] = Root,
        ["config"] = ConfigurationPath,
        ["workingDirectory"] = WorkingDirectory,
        ["arguments"] = new JsonArray([.. Arguments.Select(static a => JsonValue.Create(a))]),
        ["force"] = Force,
        ["attester"] = Attester,
    }.ToJsonString();

    /// <summary>Null when there is no explicit invocation.</summary>
    public static InvocationDescriptor? FromEnvironment() => Environment.GetEnvironmentVariable(Variable) is { Length: > 0 } text ? Read(text) : null;

    public static InvocationDescriptor Read(string text)
    {
        JsonElement json = CanonicalJson.Parse(Encoding.UTF8.GetBytes(text));
        json.RequireVersion(Version, Code);
        return new InvocationDescriptor(json.RequiredString("endpoint", Code), json.RequiredString("root", Code), json.NullableString("config", Code), json.RequiredString("workingDirectory", Code),
            [.. json.RequiredArray("arguments", Code).Select(static a => a.GetString()!)], json.RequiredBoolean("force", Code), json.RequiredString("attester", Code));
    }
}

/// <summary>An integration's connection to the coordinator of its explicit invocation.</summary>
internal sealed class InvocationClient(string endpoint, int version = InvocationDescriptor.Version) : IDisposable
{
    public const string VersionHeader = "notaro-protocol";
    private readonly GrpcChannel _channel = LocalSocket.Connect(endpoint);
    private readonly Metadata _headers = new() { { VersionHeader, version.ToString(System.Globalization.CultureInfo.InvariantCulture) } };

    private Proto.InvocationCoordinator.InvocationCoordinatorClient Client => new(_channel);

    public Task<Proto.DeclareResponse> DeclareAsync(Proto.DeclareRequest request, CancellationToken cancellationToken)
        => Client.DeclareAsync(request, _headers, cancellationToken: cancellationToken).ResponseAsync;

    public Task<Proto.BeginResponse> BeginAsync(Proto.BeginRequest request, CancellationToken cancellationToken)
        => Client.BeginAsync(request, _headers, cancellationToken: cancellationToken).ResponseAsync;

    public Task<Proto.CompleteResponse> CompleteAsync(Proto.CompleteRequest request, CancellationToken cancellationToken)
        => Client.CompleteAsync(request, _headers, cancellationToken: cancellationToken).ResponseAsync;

    public void Dispose() => _channel.Dispose();
}