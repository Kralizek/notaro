using System.Text.Json;
using System.Text.Json.Nodes;

using Notaro.Json;

namespace Notaro.Storage;

/// <summary>Version 1 envelope files. The bytes are canonical, so equal states are equal files and equal Git blobs.</summary>
internal static class EnvelopeJson
{
    private const string Code = DiagnosticCodes.StoreCorrupt;

    public static byte[] Write(StoreEnvelope envelope) =>
    [
        .. CanonicalJson.Serialize(new JsonObject
        {
            ["version"] = 1,
            ["fingerprint"] = envelope.Fingerprint.Value,
            ["events"] = new JsonArray([.. envelope.Events.Values.Select(WriteEvent)]),
            ["record"] = envelope.Current is { } current
                ? new JsonObject { ["selection"] = current.Selection, ["value"] = RecordJson.Write(current.Record) }
                : null,
        }),
        (byte)'\n',
    ];

    public static StoreEnvelope Read(ReadOnlySpan<byte> bytes, ValidationFingerprint expected)
    {
        try
        {
            return Read(CanonicalJson.Parse(bytes), expected);
        }
        catch (NotaroException e)
        {
            throw new NotaroException(Code, $"The stored envelope of {expected} is damaged: {e.Message}", e);
        }
    }

    private static StoreEnvelope Read(JsonElement json, ValidationFingerprint expected)
    {
        json.RequireVersion(1, Code);
        if (json.RequiredString("fingerprint", Code) != expected.Value)
        {
            throw new NotaroException(Code, "It belongs to another fingerprint.");
        }

        StoreEnvelope envelope = StoreEnvelope.Empty(expected);
        foreach (JsonElement item in json.RequiredArray("events", Code))
        {
            string kind = item.RequiredString("kind", Code);
            var stored = new StoreEvent(ReadId(item, "id"), kind switch
            {
                "invalidation" => null,
                "composition" => new ValidationFingerprint(item.RequiredString("structure", Code)).Value,
                _ => throw new NotaroException(Code, "It contains an unknown event kind."),
            });
            if (envelope.Events.ContainsKey(stored.Id))
            {
                throw new NotaroException(Code, "It contains an event twice.");
            }

            envelope = envelope with { Events = envelope.Events.Add(stored.Id, stored) };
        }

        JsonElement record = json.Required("record", Code);
        if (record.ValueKind == JsonValueKind.Null)
        {
            return envelope;
        }

        var current = new SelectedRecord(ReadId(record, "selection"), RecordJson.Read(record.Required("value", Code)));
        bool claimed = envelope.Events.TryGetValue(current.Selection, out StoreEvent? claim);
        if (current.Record.Fingerprint != expected || claim?.Structure != current.Structure || claimed != (current.Structure is not null))
        {
            throw new NotaroException(Code, "Its record does not match its key or its claim.");
        }

        return envelope with { Current = current };
    }

    private static JsonNode WriteEvent(StoreEvent e) => e.Structure is null
        ? new JsonObject { ["id"] = e.Id, ["kind"] = "invalidation" }
        : new JsonObject { ["id"] = e.Id, ["kind"] = "composition", ["structure"] = e.Structure };

    private static string ReadId(JsonElement json, string name)
    {
        string id = json.RequiredString(name, Code);
        return Guid.TryParseExact(id, "D", out Guid parsed) && parsed is { Version: 7, Variant: >= 8 and <= 11 } && parsed.ToString("D") == id ? id : throw new NotaroException(Code, "It contains an invalid ID.");
    }
}