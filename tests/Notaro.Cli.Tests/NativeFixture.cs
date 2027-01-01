using Grpc.Core;

using Notaro.Invocations;

using Proto = Notaro.Protocols.Invocation.V1;
using Provider = Notaro.Protocols.Provider.V1;

namespace Notaro.Cli.Tests;

/// <summary>
/// An integration that follows a script of space-separated steps. A part is written as <c>name</c>, <c>name!</c> when it
/// opted out, or <c>name#2</c> for another occurrence. <c>tell=CODE/SEVERITY/MESSAGE</c> adds a diagnostic to a call, with an
/// escaped message.
/// </summary>
internal static class NativeFixture
{
    public static async Task<int> RunAsync(string script)
    {
        var executions = new Dictionary<string, Proto.BeginResponse>();
        int version = 1;
        foreach (string step in script.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            string[] fields = step.Split(':');
            using var client = new InvocationClient(InvocationDescriptor.FromEnvironment()!.Endpoint, version);
            try
            {
                switch (fields)
                {
                    case ["version", var number]:
                        version = int.Parse(number, System.Globalization.CultureInfo.InvariantCulture);
                        break;
                    case ["declare", var scope, var parts, .. var told]:
                        var declaration = new Proto.DeclareRequest { Complete = scope == "all" };
                        declaration.Diagnostics.AddRange(Diagnostics(told));
                        declaration.Parts.AddRange(parts.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(static p => new Proto.DeclaredPart { PartId = p, Part = Describe(p) }));
                        Proto.DeclareResponse response = await client.DeclareAsync(declaration, default);
                        Log($"plan {string.Join(',', response.Planned.Select(static p => $"{p.PartId}={p.Reason}"))}");
                        break;
                    case ["begin", var part, .. var flags]:
                        Proto.BeginResponse begun = executions[part] = await client.BeginAsync(new Proto.BeginRequest
                        {
                            PartId = part,
                            Part = Describe(part),
                            Partial = flags.Contains("partial"),
                            ReuseAllowed = !flags.Contains("noreuse"),
                            EvidenceEligible = !flags.Contains("ineligible"),
                            Diagnostics = { Diagnostics(flags) },
                        }, default);
                        Log($"begin {part} {begun.Reason}");
                        break;
                    case ["end", var part, var outcome, .. var told]:
                        bool reuse = outcome == "auto" && executions[part].Decision == Proto.ExecutionDecision.Reuse;
                        Proto.CompleteResponse completed = await client.CompleteAsync(new Proto.CompleteRequest
                        {
                            ExecutionId = executions[part].ExecutionId,
                            Outcome = reuse ? Proto.ExecutionOutcome.Reused : outcome is "auto" or "skipped" ? Proto.ExecutionOutcome.Succeeded : Enum.Parse<Proto.ExecutionOutcome>(outcome),
                            SuccessAttestationAllowed = outcome != "skipped",
                            Diagnostics = { Diagnostics(told) },
                        }, default);
                        Log($"end {part} {completed.Evidence}");
                        break;
                    case ["stall", var seconds]:
                        Log($"stall {await StallAsync(TimeSpan.FromSeconds(int.Parse(seconds, System.Globalization.CultureInfo.InvariantCulture)))}");
                        break;
                    case ["touch", var path]:
                        await File.AppendAllTextAsync(path, "changed");
                        break;
                    case ["break"]:
                        await File.WriteAllTextAsync(Environment.GetEnvironmentVariable("MARKER") + ".broken", "");
                        break;
                    case ["mode"] when !OperatingSystem.IsWindows():
                        Log($"mode {File.GetUnixFileMode(Path.GetDirectoryName(InvocationDescriptor.FromEnvironment()!.Endpoint["unix:".Length..])!)}");
                        break;
                    case ["nested"]:
                        using (System.Diagnostics.Process nested = new CliProcess(Environment.CurrentDirectory).Start(["run", "--", .. CliSandbox.Validator("exit", "0")]))
                        {
                            Log($"nested {(await CliSandbox.Complete(nested)).ExitCode}");
                        }

                        break;
                    case ["exit", var code]:
                        return int.Parse(code, System.Globalization.CultureInfo.InvariantCulture);
                    case ["wait"]:
                        await Task.Delay(60_000);
                        break;
                    default:
                        throw new ArgumentException(step);
                }
            }
            catch (RpcException e)
            {
                Log($"error {step} {e.StatusCode}");
            }
        }

        return 0;
    }

    private static IEnumerable<Proto.Diagnostic> Diagnostics(string[] flags) => flags.Where(static f => f.StartsWith("tell=", StringComparison.Ordinal)).Select(static f =>
    {
        string[] fields = f["tell=".Length..].Split('/', 3);
        return new Proto.Diagnostic { Code = fields[0], Severity = (Proto.DiagnosticSeverity)int.Parse(fields[1], System.Globalization.CultureInfo.InvariantCulture), Message = Uri.UnescapeDataString(fields[2]) };
    });

    /// <summary>Declares an incomplete scope with a request whose body pauses, like that of a process that gets no processor time.</summary>
    private static async Task<string> StallAsync(TimeSpan pause)
    {
        var endpoint = new System.Net.Sockets.UnixDomainSocketEndPoint(InvocationDescriptor.FromEnvironment()!.Endpoint["unix:".Length..]);
        using var http = new HttpClient(new SocketsHttpHandler
        {
            ConnectCallback = async (_, cancellationToken) =>
            {
                var socket = new System.Net.Sockets.Socket(System.Net.Sockets.AddressFamily.Unix, System.Net.Sockets.SocketType.Stream, System.Net.Sockets.ProtocolType.Unspecified);
                await socket.ConnectAsync(endpoint, cancellationToken);
                return new System.Net.Sockets.NetworkStream(socket, ownsSocket: true);
            },
        });
        var pipe = new System.IO.Pipelines.Pipe();
        using var request = new HttpRequestMessage(HttpMethod.Post, "http://localhost/notaro.invocation.v1.InvocationCoordinator/Declare")
        {
            Version = System.Net.HttpVersion.Version20,
            VersionPolicy = HttpVersionPolicy.RequestVersionExact,
            Content = new StreamContent(pipe.Reader.AsStream()) { Headers = { ContentType = new("application/grpc") } },
            Headers = { { InvocationClient.VersionHeader, "1" }, { "TE", "trailers" } },
        };
        Task<HttpResponseMessage> sending = http.SendAsync(request);
        await pipe.Writer.WriteAsync(new byte[] { 0 });
        await Task.Delay(pause);
        await pipe.Writer.WriteAsync(new byte[] { 0, 0, 0, 2, 8, 0 });
        await pipe.Writer.CompleteAsync();
        try
        {
            using HttpResponseMessage response = await sending;
            await response.Content.ReadAsByteArrayAsync();
            return response.TrailingHeaders.GetValues("grpc-status").Single();
        }
        catch (HttpRequestException e)
        {
            return e.InnerException?.Message ?? e.Message;
        }
    }

    private static void Log(string line) => File.AppendAllText(Environment.GetEnvironmentVariable("MARKER") + ".log", line + "\n");

    private static Provider.ValidationPart Describe(string part)
    {
        string name = part.Split('#')[0].TrimEnd('!');
        return new Provider.ValidationPart { Validation = $"test:{name}", Target = $"tests/{name}.csproj", WorkingDirectory = "tests", AttestationEnabled = !part.Contains('!', StringComparison.Ordinal) };
    }
}