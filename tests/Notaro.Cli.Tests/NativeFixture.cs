using Grpc.Core;

using Notaro.Invocations;

using Proto = Notaro.Protocols.Invocation.V1;
using Provider = Notaro.Protocols.Provider.V1;

namespace Notaro.Cli.Tests;

/// <summary>
/// An integration that follows a script of space-separated steps. A part is written as <c>name</c>, <c>name!</c> when it
/// opted out, or <c>name#2</c> for another occurrence.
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
                    case ["declare", var scope, var parts]:
                        var declaration = new Proto.DeclareRequest { Complete = scope == "all" };
                        declaration.Parts.AddRange(parts.Split(',').Select(static p => new Proto.DeclaredPart { PartId = p, Part = Describe(p) }));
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
                        }, default);
                        Log($"begin {part} {begun.Reason}");
                        break;
                    case ["end", var part, var outcome]:
                        bool reuse = outcome == "auto" && executions[part].Decision == Proto.ExecutionDecision.Reuse;
                        Proto.CompleteResponse completed = await client.CompleteAsync(new Proto.CompleteRequest
                        {
                            ExecutionId = executions[part].ExecutionId,
                            Outcome = reuse ? Proto.ExecutionOutcome.Reused : outcome is "auto" or "skipped" ? Proto.ExecutionOutcome.Succeeded : Enum.Parse<Proto.ExecutionOutcome>(outcome),
                            SuccessAttestationAllowed = outcome != "skipped",
                        }, default);
                        Log($"end {part} {completed.Evidence}");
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

    private static void Log(string line) => File.AppendAllText(Environment.GetEnvironmentVariable("MARKER") + ".log", line + "\n");

    private static Provider.ValidationPart Describe(string part)
    {
        string name = part.Split('#')[0].TrimEnd('!');
        return new Provider.ValidationPart { Validation = $"test:{name}", Target = $"tests/{name}.csproj", WorkingDirectory = "tests", AttestationEnabled = !part.Contains('!', StringComparison.Ordinal) };
    }
}