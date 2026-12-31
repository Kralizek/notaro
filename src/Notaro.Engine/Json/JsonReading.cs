using System.Text.Json;

namespace Notaro.Json;

/// <summary>Strict access to required and optional properties. Unknown properties are additive and ignored.</summary>
internal static class JsonReading
{
    public static JsonElement Required(this JsonElement element, string name, string code)
        => element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out JsonElement value)
            ? value
            : throw new NotaroException(code, $"Required property '{name}' is missing.");

    public static JsonElement? Optional(this JsonElement element, string name)
        => element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out JsonElement value) ? value : null;

    public static string RequiredString(this JsonElement element, string name, string code)
    {
        JsonElement value = element.Required(name, code);
        return value.ValueKind == JsonValueKind.String
            ? value.GetString()!
            : throw new NotaroException(code, $"Property '{name}' must be a string.");
    }

    public static string? OptionalString(this JsonElement element, string name, string code)
        => element.Optional(name) is { ValueKind: not JsonValueKind.Null } ? element.RequiredString(name, code) : null;

    public static bool RequiredBoolean(this JsonElement element, string name, string code)
        => element.Required(name, code).ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => throw new NotaroException(code, $"Property '{name}' must be a boolean."),
        };

    public static JsonElement.ArrayEnumerator RequiredArray(this JsonElement element, string name, string code)
    {
        JsonElement value = element.Required(name, code);
        return value.ValueKind == JsonValueKind.Array
            ? value.EnumerateArray()
            : throw new NotaroException(code, $"Property '{name}' must be an array.");
    }

    public static void RequireVersion(this JsonElement element, int supported, string code)
    {
        JsonElement value = element.Required("version", code);
        if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out int version) || version != supported)
        {
            throw new NotaroException(code, $"Unsupported version {value.GetRawText()}, expected {supported}.");
        }
    }
}