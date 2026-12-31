using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

using Notaro.Json;

namespace Notaro;

/// <summary>Portable JSON form (version 1) of validation records.</summary>
public static class RecordJson
{
    private const string Code = DiagnosticCodes.InvalidRecord;

    public static JsonObject Write(ValidationRecord record) => record switch
    {
        Attestation a => WriteAttestation(a),
        CompositeValidation c => new JsonObject
        {
            ["kind"] = "composite",
            ["version"] = 1,
            ["validation"] = c.Validation.Value,
            ["fingerprint"] = c.Fingerprint.Value,
            ["parts"] = WriteParts(c.Parts),
        },
    };

    public static ValidationRecord Read(JsonElement element)
    {
        string kind = element.RequiredString("kind", Code);
        element.RequireVersion(1, Code);
        var validation = new ValidationIdentity(element.RequiredString("validation", Code));
        var fingerprint = new ValidationFingerprint(element.RequiredString("fingerprint", Code));
        return kind switch
        {
            "attestation" => new Attestation
            {
                Validation = validation,
                Fingerprint = fingerprint,
                Attester = element.RequiredString("attester", Code),
                ExecutedAt = ParseTimestamp(element.RequiredString("executedAt", Code)),
                Providers = ReadProviders(element.Required("providers", Code)),
                Data = element.Optional("data")?.Clone(),
            },
            "composite" => new CompositeValidation
            {
                Validation = validation,
                Fingerprint = fingerprint,
                Parts = [.. element.RequiredArray("parts", Code).Select(ReadPart)],
            },
            _ => throw new NotaroException(Code, "Unknown validation record kind."),
        };
    }

    public static JsonArray WriteParts(ImmutableArray<ValidationPart> parts) => new([.. parts.Select(WritePart)]);

    public static string FormatTimestamp(DateTimeOffset value) => value.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.FFFFFFF'Z'", CultureInfo.InvariantCulture);

    private static JsonObject WriteAttestation(Attestation attestation)
    {
        var json = new JsonObject
        {
            ["kind"] = "attestation",
            ["version"] = 1,
            ["validation"] = attestation.Validation.Value,
            ["fingerprint"] = attestation.Fingerprint.Value,
            ["attester"] = attestation.Attester,
            ["executedAt"] = FormatTimestamp(attestation.ExecutedAt),
            ["providers"] = WriteProviders(attestation.Providers),
        };
        if (attestation.Data is { } data)
        {
            json["data"] = ToNode(data);
        }

        return json;
    }

    internal static JsonObject WriteProviders(ImmutableSortedDictionary<string, ProviderProvenance> providers) => new(providers.Select(static p =>
        KeyValuePair.Create<string, JsonNode?>(p.Key, new JsonObject { ["identity"] = p.Value.Identity, ["version"] = p.Value.Version })));

    internal static JsonNode? ToNode(JsonElement element) => JsonNode.Parse(element.GetRawText());

    private static JsonNode WritePart(ValidationPart part)
    {
        var json = new JsonObject
        {
            ["validation"] = part.Validation.Value,
            ["workingDirectory"] = part.WorkingDirectory.Value,
            ["attestationEnabled"] = part.AttestationEnabled,
        };
        if (part.Target is { } target)
        {
            json["target"] = target.Value;
        }

        return json;
    }

    internal static ValidationPart ReadPart(JsonElement element) => new(
        new ValidationIdentity(element.RequiredString("validation", Code)),
        element.OptionalString("target", Code) is { } target ? new PortablePath(target) : null,
        new PortablePath(element.RequiredString("workingDirectory", Code)),
        element.RequiredBoolean("attestationEnabled", Code));

    internal static ImmutableSortedDictionary<string, ProviderProvenance> ReadProviders(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            throw new NotaroException(Code, "Property 'providers' must be an object.");
        }

        return element.EnumerateObject().ToImmutableSortedDictionary(
            static p => p.Name,
            static p => new ProviderProvenance(p.Value.RequiredString("identity", Code), p.Value.RequiredString("version", Code)),
            StringComparer.Ordinal);
    }

    private static DateTimeOffset ParseTimestamp(string value)
        => value.EndsWith('Z') && DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out DateTimeOffset parsed)
            ? parsed
            : throw new NotaroException(Code, "Property 'executedAt' must be a UTC timestamp.");
}