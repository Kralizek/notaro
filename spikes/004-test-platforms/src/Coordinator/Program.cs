// Stub coordinator for spike #4. It knows nothing about VSTest, MTP, MSBuild or solutions: it starts an
// arbitrary command, offers an endpoint, answers begin/scope/complete messages and draws conclusions.
// "Evidence" is keyed by part identity only. There is NO fingerprint engine and NO real store.
//
//   notaro-spike run    --state DIR --summary FILE [--force] -- command args...
//   notaro-spike verify --state DIR
//   notaro-spike serve  --state DIR --root DIR --endpoint PATH     (started by an integration, never by a person)
using System.Diagnostics;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Notaro.Spike;

string verb = args[0];
string Option(string name) => Path.GetFullPath(args[Array.IndexOf(args, name) + 1]);
string state = Option("--state");
Directory.CreateDirectory(state);
var evidence = new EvidenceFolder(state);
string compositionPath = Path.Combine(state, "composition.json");

if (verb == "verify")
{
    if (!File.Exists(compositionPath)) { Console.WriteLine("verify: no composition recorded -> miss"); return 1; }
    bool verified = true;
    foreach (JsonNode? p in JsonNode.Parse(File.ReadAllText(compositionPath))!["parts"]!.AsArray())
    {
        string status = !(bool)p!["attest"]! ? "disabled" : !(bool)p["instrumented"]! ? "uninstrumented"
            : evidence.Contains((string)p["id"]!) ? "attested" : "missing";
        verified &= status == "attested";
        Console.WriteLine($"  {status,-15}{p["project"]} [{p["tfm"]}]");
    }
    Console.WriteLine(verified ? "verify: OK" : "verify: miss");
    return verified ? 0 : 1;
}

if (verb == "serve") return Local.Serve(Option("--root"), state, Option("--endpoint"));

int separator = Array.IndexOf(args, "--");
bool force = args.Take(separator).Contains("--force");
string root = Directory.GetCurrentDirectory();
var coordinator = new Coordinator(root, force, evidence);

string endpoint = Path.Combine(Path.GetTempPath(), $"notaro-spike-{Guid.NewGuid():N}"[..28] + ".sock");
using var listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
listener.Bind(new UnixDomainSocketEndPoint(endpoint));
listener.Listen(128);
_ = Task.Run(async () =>
{
    while (true)
    {
        Socket client = await listener.AcceptAsync();
        _ = Task.Run(() =>
        {
            using var stream = new NetworkStream(client, ownsSocket: true);
            using var reader = new StreamReader(stream);
            if (reader.ReadLine() is not { } line) return;
            JsonObject reply = coordinator.Handle(JsonNode.Parse(line)!.AsObject());
            stream.Write(Encoding.UTF8.GetBytes(reply.ToJsonString() + "\n"));
        });
    }
});

// The child belongs to the same process group and receives Ctrl+C itself; stay alive to draw conclusions.
bool cancelled = false;
Console.CancelKeyPress += (_, e) => { e.Cancel = true; cancelled = true; };

var start = new ProcessStartInfo(args[separator + 1]) { UseShellExecute = false };
foreach (string a in args.Skip(separator + 2)) start.ArgumentList.Add(a);
start.Environment[Channel.EndpointVariable] = endpoint;
using Process child = Process.Start(start)!;
await child.WaitForExitAsync();
File.Delete(endpoint);

JsonObject summary = coordinator.Conclude(child.ExitCode, cancelled);
var indented = new JsonSerializerOptions { WriteIndented = true };
if (summary["composition"]!["registered"]!.GetValue<bool>())
    File.WriteAllText(compositionPath, summary["composition"]!.ToJsonString(indented));
File.WriteAllText(Option("--summary"), summary.ToJsonString(indented));
return child.ExitCode;

/// <summary>The standalone alternative to in-process hosting: one coordinator per workspace, gone once idle.</summary>
internal static class Local
{
    public static int Serve(string root, string state, string endpoint)
    {
        Console.CancelKeyPress += (_, e) => e.Cancel = true; // Ctrl+C in the terminal is meant for the test run
        File.Delete(endpoint); // the caller holds the start lock and nobody answers here
        using var listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        listener.Bind(new UnixDomainSocketEndPoint(endpoint));
        listener.Listen(128);
        var engine = new LocalEngine(root, state, "local coordinator", []);
        long idleSince = Environment.TickCount64;
        while (true)
        {
            if (!listener.Poll(500_000, SelectMode.SelectRead))
            {
                if (engine.Unfinished > 0) idleSince = Environment.TickCount64;
                if (Environment.TickCount64 - idleSince < 3_000) continue;
                File.Delete(endpoint);
                return 0;
            }
            idleSince = Environment.TickCount64;
            using Socket client = listener.Accept();
            client.ReceiveTimeout = 1_000;
            try
            {
                using var stream = new NetworkStream(client);
                using var reader = new StreamReader(stream);
                if (reader.ReadLine() is not { } line) continue; // a connection test
                JsonObject reply = engine.Handle(JsonNode.Parse(line)!.AsObject());
                stream.Write(Encoding.UTF8.GetBytes(reply.ToJsonString() + "\n"));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { } // no reply: the caller fails open
        }
    }
}

internal sealed class Coordinator(string root, bool force, EvidenceFolder evidence)
{
    private readonly Lock _lock = new();
    private readonly SortedDictionary<string, JsonObject> _parts = new(StringComparer.Ordinal);
    private readonly List<JsonObject> _scopes = [];
    private readonly JsonArray _events = [];

    public JsonObject Handle(JsonObject m)
    {
        lock (_lock)
        {
            _events.Add(m.DeepClone());
            switch ((string)m["type"]!)
            {
                case "scope":
                    _scopes.Add(m);
                    return new JsonObject { ["ok"] = true };

                case "peek": // what "begin" would answer if nothing else were learned at launch
                {
                    JsonObject part = Identify(m["part"]!.AsObject());
                    bool reuse = (bool)part["attest"]! && !force && evidence.Contains((string)part["id"]!);
                    return new JsonObject { ["decision"] = reuse ? "reuse" : "execute" };
                }

                case "begin":
                {
                    JsonObject part = Identify(m["part"]!.AsObject());
                    string id = (string)part["id"]!;
                    bool duplicate = _parts.ContainsKey(id);
                    string? partial = (string?)m["partial"];
                    bool attest = (bool)part["attest"]!;
                    (string decision, string reason) =
                        !attest ? ("execute", "opted-out")
                        : partial is not null ? ("execute", "partial: " + partial)
                        : force ? ("execute", "force")
                        : !evidence.Contains(id) ? ("execute", "miss")
                        // The integration knows when its platform cannot represent reuse in this run.
                        : (bool?)m["mayReuse"] == false ? ("execute", (string?)m["obstacle"] ?? "evidence appeared after planning")
                        : ("reuse", "hit");
                    part["decision"] = decision;
                    part["reason"] = reason;
                    part["partial"] = partial is not null;
                    if (duplicate) part["duplicate"] = true;
                    _parts[id] = part;
                    return new JsonObject { ["id"] = id, ["decision"] = decision, ["reason"] = reason };
                }

                case "complete":
                {
                    // Several observers may report on one part (e.g. in-process extension and launcher); merge them.
                    if ((string?)m["id"] is { } id && _parts.TryGetValue(id, out JsonObject? part))
                    {
                        foreach ((string key, JsonNode? value) in m)
                            if (key is not ("type" or "id")) part[key] = value?.DeepClone();
                    }
                    return new JsonObject { ["ok"] = true };
                }

                default:
                    return new JsonObject { ["error"] = "unknown message" };
            }
        }
    }

    public JsonObject Conclude(int exitCode, bool cancelled)
    {
        lock (_lock)
        {
            foreach ((string id, JsonObject part) in _parts)
            {
                string outcome = Engine.Outcome(part);
                part["outcome"] = outcome;
                bool attestable = (bool)part["attest"]! && !(bool)part["partial"]!;
                part["evidence"] = "none";
                if (attestable && outcome == "succeeded")
                {
                    evidence.Record(part, "parent coordinator");
                    part["evidence"] = "recorded";
                }
                else if (attestable && outcome == "failed")
                {
                    part["evidence"] = evidence.Remove(id) ? "invalidated" : "none";
                }
            }

            return new JsonObject
            {
                ["exitCode"] = exitCode,
                ["cancelled"] = cancelled,
                ["parts"] = new JsonArray([.. _parts.Values.Select(p => p.DeepClone())]),
                ["composition"] = Compose(),
                ["events"] = _events.DeepClone(),
            };
        }
    }

    private JsonObject Compose()
    {
        JsonObject Refuse(string why) => new() { ["registered"] = false, ["reason"] = why };

        if (_scopes.Count == 0) return Refuse("no scope declared");
        if (_scopes.Any(s => !(bool)s["complete"]!)) return Refuse("a scope reported incomplete discovery");

        // Each level (solution, project, TFM) declares what it contains; only a scope containing all others is the root.
        var scopes = _scopes.Select(s => (Scope: s, Parts: s["parts"]!.AsArray().Select(p => Identify(p!.AsObject())).ToDictionary(p => (string)p["key"]!))).ToList();
        var rootScope = scopes.MaxBy(s => s.Parts.Count);
        if (scopes.Any(s => !s.Parts.Keys.All(rootScope.Parts.ContainsKey))) return Refuse("several disjoint scopes");
        if (rootScope.Parts.Count == 0) return Refuse("no validation parts");

        foreach (JsonObject begun in _parts.Values)
            if (!rootScope.Parts.ContainsKey((string)begun["key"]!)) return Refuse($"undeclared part participated: {begun["key"]}");
        if (_parts.Values.Any(p => (bool)p["partial"]!)) return Refuse("partial (filtered) invocation");

        // Settings that only become visible at launch (MTP application arguments) must have been observed at least once.
        if (rootScope.Parts.Values.Any(p => (bool?)p["settingsPending"] == true))
        {
            if (_parts.Count == 0) return Refuse("effective arguments never observed");
            string arguments = (string)_parts.Values.First()["settings"]!["arguments"]!;
            foreach (JsonObject p in rootScope.Parts.Values)
            {
                p["settings"]!["arguments"] = arguments;
                Identify(p);
            }
        }

        var parts = new JsonArray();
        foreach ((string key, JsonObject p) in rootScope.Parts.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            JsonObject? begun = _parts.Values.FirstOrDefault(b => (string)b["key"]! == key);
            if (begun is not null) p["id"] = (string)begun["id"]!;
            p["started"] = begun is not null;
            parts.Add(p.DeepClone());
        }
        return new JsonObject
        {
            ["registered"] = true,
            ["scope"] = (string)rootScope.Scope["kind"]!,
            ["parts"] = parts,
            ["excluded"] = rootScope.Scope["excluded"]?.DeepClone(),
        };
    }

    private JsonObject Identify(JsonObject source) => Engine.Identify(source, root);
}
