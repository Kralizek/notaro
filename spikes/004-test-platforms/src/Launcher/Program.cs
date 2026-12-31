// Runs where the SDK would have started the test module (RunCommand override).
//   launcher [--ignore-exit-code N] <base64 envelope> <original RunCommand> <original RunArguments...> --notaro-end <arguments appended by dotnet test...>
// Miss: starts the original module untouched. Hit: answers the SDK as an MTP application with an empty session,
// built only on MTP's public API, so the user's assembly is never loaded.
using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Testing.Platform.Builder;
using Microsoft.Testing.Platform.Capabilities.TestFramework;
using Microsoft.Testing.Platform.Extensions.TestFramework;
using Notaro.Spike;

// An option addressed to the SDK only. It reads the first occurrence, hence the position; the module never sees it.
if (args[0] == "--ignore-exit-code") args = args[2..];
int end = Array.IndexOf(args, "--notaro-end");
JsonObject envelope = JsonNode.Parse(Encoding.UTF8.GetString(Convert.FromBase64String(args[0])))!.AsObject();
JsonObject part = envelope["part"]!.DeepClone().AsObject();
Route route = new((string?)envelope["route"]);
string command = args[1];
string[] projectArguments = args[2..end];
string[] appended = args[(end + 1)..];

// Allow-list: options known not to change which tests run or their verdict. Anything else is treated as partial.
var neutral = new Dictionary<string, int>
{
    ["--server"] = 1, ["--dotnet-test-pipe"] = 1, ["--results-directory"] = 1, ["--diagnostic"] = 0,
    ["--diagnostic-output-directory"] = 1, ["--report-trx"] = 0, ["--report-trx-filename"] = 1,
    // The SDK itself appends --no-banner when DOTNET_NOLOGO is set.
    ["--no-banner"] = 0, ["--no-ansi"] = 0, ["--no-progress"] = 0, ["--output"] = 1,
};
string? partial = (string?)envelope["cliPartial"] is { } foreign ? "command line option " + foreign : null;
bool mayReuse = (bool)envelope["mayReuse"]!;
var identity = new List<string>();
for (int i = 0; i < appended.Length; i++)
{
    if (neutral.TryGetValue(appended[i], out int values)) { i += values; continue; }
    identity.Add(appended[i]);
    partial ??= "unrecognised argument " + appended[i]; // includes @response files
}
part["settings"]!["arguments"] = string.Join(' ', identity);
part.Remove("settingsPending");

JsonObject? reply = route.Send(new JsonObject
{
    ["type"] = "begin", ["part"] = part, ["partial"] = partial, ["mayReuse"] = mayReuse, ["obstacle"] = (string?)envelope["obstacle"], ["force"] = (bool)envelope["force"]!,
});
string? id = (string?)reply?["id"];
string name = $"{Path.GetFileNameWithoutExtension((string)envelope["part"]!["project"]!)} [{envelope["part"]!["tfm"]}]";
if (reply is null && route.Error is { } unavailable) Note("warning", $"{name}: tests run without Notaro, no evidence is recorded ({unavailable})");

if ((string?)reply?["decision"] == "reuse")
{
    Note("reused", name);
    int pipe = Array.IndexOf(appended, "--dotnet-test-pipe");
    string[] host = pipe < 0 ? [] : ["--server", "dotnettestcli", "--dotnet-test-pipe", appended[pipe + 1]];
    // An empty session is exit code 8 by design; --ignore-exit-code is the documented way to accept it.
    ITestApplicationBuilder builder = await TestApplication.CreateBuilderAsync([.. host, "--ignore-exit-code", "8"]);
    builder.RegisterTestFramework(_ => new TestFrameworkCapabilities(), (_, _) => new EmptyFramework());
    using ITestApplication app = await builder.BuildAsync();
    return await app.RunAsync();
}

Console.CancelKeyPress += (_, e) => e.Cancel = true; // the module gets the same signal and decides how to stop
var start = new ProcessStartInfo(command) { UseShellExecute = false };
foreach (string a in projectArguments.Concat(appended)) start.ArgumentList.Add(a);
if (id is not null) start.Environment[Channel.PartVariable] = id;
if (id is not null && route.Standalone) start.Environment[Route.Variable] = route.Encode();
using Process module = Process.Start(start)!;
await module.WaitForExitAsync();
if (id is not null)
{
    JsonObject? concluded = route.Send(new JsonObject { ["type"] = "complete", ["id"] = id, ["processExitCode"] = module.ExitCode, ["processSucceeded"] = module.ExitCode == 0 });
    if (concluded is null) Note("warning", $"{name}: the outcome could not be recorded ({route.Error})");
}
// The run was planned on the evidence that this part executes tests. If it was run after all and is empty, that is an error,
// not something the ignored exit code may hide. Any other empty module keeps its own exit code.
return mayReuse && module.ExitCode == 8 ? 1 : module.ExitCode;

// The SDK swallows a successful module's output, so notes go to the CLI process, which prints them when it exits.
void Note(string kind, string text)
{
    if ((string?)envelope["notes"] is not { } folder || !Directory.Exists(folder)) return;
    File.WriteAllText(Path.Combine(folder, $"{kind}-{Guid.NewGuid():N}"), text);
}

internal sealed class EmptyFramework : ITestFramework
{
    public string Uid => "Notaro.Spike.Reused";
    public string Version => "0.0.1";
    public string DisplayName => "Notaro reused attestation";
    public string Description => "Runs nothing: existing evidence covers this module";
    public Task<bool> IsEnabledAsync() => Task.FromResult(true);
    public Task<CreateTestSessionResult> CreateTestSessionAsync(CreateTestSessionContext context) => Task.FromResult(new CreateTestSessionResult { IsSuccess = true });
    public Task ExecuteRequestAsync(ExecuteRequestContext context) { context.Complete(); return Task.CompletedTask; }
    public Task<CloseTestSessionResult> CloseTestSessionAsync(CloseTestSessionContext context) => Task.FromResult(new CloseTestSessionResult { IsSuccess = true });
}
