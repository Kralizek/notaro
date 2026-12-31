using System.Text.Json;
using System.Text.Json.Nodes;

using Notaro.Json;

namespace Notaro;

public static class Fingerprinting
{
    /// <summary>SHA-256 of the canonical fingerprint document.</summary>
    public static ValidationFingerprint Compute(ValidationIdentity validation, IEnumerable<KeyValuePair<string, JsonElement>> inputs)
    {
        var contributions = new JsonObject();
        foreach ((string name, JsonElement value) in inputs)
        {
            if (string.IsNullOrEmpty(name) || value.ValueKind == JsonValueKind.Undefined || !contributions.TryAdd(name, RecordJson.ToNode(value)))
            {
                throw new NotaroException(DiagnosticCodes.InvalidJson, "Every input needs a unique, nonempty name and a value.");
            }
        }

        if (contributions.Count == 0)
        {
            throw new NotaroException(DiagnosticCodes.InvalidJson, "A fingerprint needs at least one input.");
        }

        return new ValidationFingerprint(CanonicalJson.Digest(new JsonObject
        {
            ["version"] = 1,
            ["validation"] = validation.Value,
            ["inputs"] = contributions,
        }));
    }

    /// <summary>Identity of a generic command. The arguments themselves are never persisted.</summary>
    public static ValidationIdentity CommandIdentity(IEnumerable<string> arguments, PortablePath directory)
        => new("command:sha256:" + CanonicalJson.Digest(new JsonObject
        {
            ["args"] = new JsonArray([.. arguments.Select(static a => JsonValue.Create(a))]),
            ["directory"] = directory.Value,
        }));
}