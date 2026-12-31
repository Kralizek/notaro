using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Nodes;

using Notaro.Json;

namespace Notaro.Configuration;

/// <summary>Reads <c>notaro.yaml</c>, version 1. Unknown properties are errors, because a typo could silently weaken a fingerprint.</summary>
internal static class ConfigurationReader
{
    private const string Code = DiagnosticCodes.ConfigurationInvalid;

    public static WorkspaceConfiguration Read(string yaml, string path, string? explicitRoot)
    {
        try
        {
            JsonElement json = CanonicalJson.ToElement(YamlJson.Parse(yaml));
            Allow(json, "", "version", "root", "inputs", "store", "integration", "compositionReuse", "aliases");
            json.RequireVersion(1, Code);
            if (!json.RequiredBoolean("root", Code))
            {
                throw Invalid("'root' must be true. Nested configurations are not supported.");
            }

            JsonElement inputs = json.Required("inputs", Code);
            if (inputs.ValueKind != JsonValueKind.Object || !inputs.EnumerateObject().Any() || inputs.EnumerateObject().Any(static p => p.Name.Length == 0))
            {
                throw Invalid("'inputs' must declare at least one named input.");
            }

            string directory = Path.GetDirectoryName(path)!;
            return new WorkspaceConfiguration(
                explicitRoot ?? directory,
                directory,
                path,
                inputs.EnumerateObject().ToImmutableSortedDictionary(static p => p.Name, static p => ReadProvider(p.Value, $"inputs.{p.Name}"), StringComparer.Ordinal),
                ReadProvider(json.Required("store", Code), "store"),
                ReadPolicy(json),
                json.Optional("compositionReuse") is not null && json.RequiredBoolean("compositionReuse", Code),
                json.Optional("aliases") is { } aliases ? ReadAliases(aliases) : []);
        }
        catch (NotaroException e) when (e.Code is Code or DiagnosticCodes.InvalidJson or DiagnosticCodes.InvalidPath)
        {
            throw new NotaroException(Code, $"{path}: {e.Message}", e);
        }
    }

    public static IntegrationPolicy ParsePolicy(string value) => value switch
    {
        "optional" => IntegrationPolicy.Optional,
        "expected" => IntegrationPolicy.Expected,
        "required" => IntegrationPolicy.Required,
        _ => throw Invalid("An integration policy must be optional, expected or required."),
    };

    private static ProviderDeclaration ReadProvider(JsonElement json, string where)
    {
        Allow(json, where + ".", "kind", "settings");
        JsonElement settings = json.Optional("settings") is { ValueKind: not JsonValueKind.Null } declared ? declared : CanonicalJson.ToElement(new JsonObject());
        return settings.ValueKind == JsonValueKind.Object
            ? new ProviderDeclaration(json.RequiredString("kind", Code), settings)
            : throw Invalid($"'{where}.settings' must be a mapping.");
    }

    private static ImmutableArray<AliasDeclaration> ReadAliases(JsonElement json)
    {
        if (json.ValueKind != JsonValueKind.Object)
        {
            throw Invalid("'aliases' must be a mapping.");
        }

        return [.. json.EnumerateObject().Select(static p =>
        {
            Allow(p.Value, $"aliases.{p.Name}.", "command", "directory", "optionalPrefixes", "integration", "compositionReuse");
            return p.Name.Length == 0 ? throw Invalid("An alias needs a name.") : new AliasDeclaration(
                p.Name,
                ReadCommand(p.Value.Required("command", Code), $"aliases.{p.Name}.command"),
                p.Value.OptionalString("directory", Code) is { } directory ? new PortablePath(directory) : PortablePath.Root,
                p.Value.Optional("optionalPrefixes") is null ? []
                    : [.. p.Value.RequiredArray("optionalPrefixes", Code).Select(prefix => ReadCommand(prefix, $"aliases.{p.Name}.optionalPrefixes"))],
                ReadPolicy(p.Value),
                p.Value.Optional("compositionReuse") is null ? null : p.Value.RequiredBoolean("compositionReuse", Code));
        })];
    }

    public static ImmutableArray<string> ReadCommand(JsonElement json, string where)
        => json.ValueKind == JsonValueKind.Array && json.GetArrayLength() > 0 && json.EnumerateArray().All(static a => a.ValueKind == JsonValueKind.String) && json[0].GetString() != ""
            ? [.. json.EnumerateArray().Select(static a => a.GetString()!)]
            : throw Invalid($"'{where}' must be a nonempty list of strings.");

    private static IntegrationPolicy? ReadPolicy(JsonElement json) => json.OptionalString("integration", Code) is { } value ? ParsePolicy(value) : null;

    public static void Allow(JsonElement json, string where, params ReadOnlySpan<string> names)
    {
        if (json.ValueKind != JsonValueKind.Object)
        {
            throw Invalid($"'{where.TrimEnd('.')}' must be a mapping.");
        }

        foreach (JsonProperty property in json.EnumerateObject())
        {
            if (!names.Contains(property.Name))
            {
                throw Invalid($"Unknown property '{where}{property.Name}'.");
            }
        }
    }

    private static NotaroException Invalid(string message) => new(Code, message);
}