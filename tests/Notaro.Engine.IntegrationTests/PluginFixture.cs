using System.Text.Json;
using System.Text.Json.Nodes;

using Notaro.Json;
using Notaro.Storage;

namespace Notaro.Engine.IntegrationTests;

/// <summary>A JSON/stdio provider that behaves well or breaks one rule of the protocol.</summary>
internal static class PluginFixture
{
    public static async Task<int> RunAsync(string mode, string[] arguments)
    {
        using var input = new MemoryStream();
        await Console.OpenStandardInput().CopyToAsync(input);
        JsonElement request = JsonElement.Parse(input.ToArray());
        string operation = request.GetProperty("operation").GetString()!;
        Console.Error.WriteLine($"plugin diagnostics for {operation}");
        if (mode == "store")
        {
            return await StoreAsync(new LocalStore(arguments[0], "plugin"), operation, request);
        }

        const string provenance = "\"provenance\":{\"identity\":\"fixture\",\"version\":\"1.0.0\"}";
        Console.Write(mode switch
        {
            "echo" => new JsonObject
            {
                ["version"] = 1,
                ["value"] = JsonNode.Parse(request.GetRawText()),
                ["provenance"] = new JsonObject { ["identity"] = "fixture", ["version"] = "1.0.0" },
                ["future"] = "ignored",
            }.ToJsonString(),
            "null" => $"{{\"version\":1,\"value\":null,{provenance}}}",
            "missing" => $"{{\"version\":1,{provenance}}}",
            "no-provenance" => "{\"version\":1,\"value\":1}",
            "empty-identity" => "{\"version\":1,\"value\":1,\"provenance\":{\"identity\":\"\",\"version\":\"1\"}}",
            "empty-version" => "{\"version\":1,\"value\":1,\"provenance\":{\"identity\":\"fixture\",\"version\":\"\"}}",
            "version" => $"{{\"version\":2,\"value\":1,{provenance}}}",
            "duplicate" => $"{{\"version\":1,\"value\":1,\"value\":2,{provenance}}}",
            "garbage" => "not json",
            "two" => $"{{\"version\":1,\"value\":1,{provenance}}}{{}}",
            "unknown-result" => "{\"version\":1,\"result\":\"maybe\"}",
            "not-supported" => "{\"version\":1,\"result\":\"notSupported\"}",
            "wrong-key" => $"{{\"version\":1,\"lookups\":{{\"{new string('0', 64)}\":{{\"revision\":\"r\",\"record\":null}}}}}}",
            "no-revision" => $"{{\"version\":1,\"lookups\":{{\"{request.GetProperty("fingerprints")[0].GetString()}\":{{\"record\":null}}}}}}",
            _ => "",
        });
        return mode == "fail" ? 7 : 0;
    }

    private static async Task<int> StoreAsync(LocalStore store, string operation, JsonElement request)
    {
        StoreRevision Observed() => new(request.GetProperty("observedRevision").GetString()!);
        var response = new JsonObject { ["version"] = 1 };
        switch (operation)
        {
            case "find":
                var lookups = await store.FindAsync([.. request.GetProperty("fingerprints").EnumerateArray().Select(f => new ValidationFingerprint(f.GetString()!))], default);
                response["lookups"] = new JsonObject(lookups.Select(l => KeyValuePair.Create<string, JsonNode?>(l.Key.Value, new JsonObject
                {
                    ["revision"] = l.Value.Revision.Value,
                    ["record"] = l.Value.Record is { } record ? RecordJson.Write(record) : null,
                })));
                break;
            case "put":
                response["result"] = Name(await store.PutAsync(RecordJson.Read(CanonicalJson.Parse(request.GetProperty("record").GetRawText())), Observed(), default));
                break;
            case "remove":
                response["result"] = Name(await store.RemoveAsync(new ValidationFingerprint(request.GetProperty("fingerprint").GetString()!), Observed(), default));
                break;
            default:
                response["result"] = "notSupported";
                break;
        }

        Console.Write(response.ToJsonString());
        return 0;

        static string Name(StoreMutationResult result) => result.ToString().ToLowerInvariant();
    }
}