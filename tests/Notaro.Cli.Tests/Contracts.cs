using System.Text.Json;
using System.Text.RegularExpressions;

namespace Notaro.Cli.Tests;

/// <summary>Checks the subset of JSON Schema that the contracts in <c>protocols/json</c> use. Unknown properties fail, so nothing undocumented is emitted.</summary>
internal static class Contracts
{
    public static JsonElement Load(string path) => JsonElement.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "protocols", path)));

    public static void AssertMatches(string schema, JsonElement value)
    {
        JsonElement root = Load("json/" + schema);
        Check(root, root, value, "$");
    }

    private static void Check(JsonElement root, JsonElement schema, JsonElement value, string at)
    {
        if (schema.TryGetProperty("$ref", out JsonElement reference))
        {
            string target = reference.GetString()!;
            if (!target.StartsWith('#'))
            {
                // Records have their own golden vectors.
                return;
            }

            schema = target[2..].Split('/').Aggregate(root, static (e, name) => e.GetProperty(name));
        }

        if (schema.TryGetProperty("const", out JsonElement constant))
        {
            Assert.That(JsonElement.DeepEquals(constant, value), Is.True, at);
        }

        if (schema.TryGetProperty("enum", out JsonElement values))
        {
            Assert.That(values.EnumerateArray().Select(static v => v.GetString()), Does.Contain(value.GetString()), at);
        }

        if (schema.TryGetProperty("pattern", out JsonElement pattern))
        {
            Assert.That(Regex.IsMatch(value.GetString()!, pattern.GetString()!), Is.True, at);
        }

        if (schema.TryGetProperty("type", out JsonElement type))
        {
            Assert.That(value.ValueKind, Is.EqualTo(type.GetString() switch
            {
                "object" => JsonValueKind.Object,
                "array" => JsonValueKind.Array,
                "integer" => JsonValueKind.Number,
                _ => JsonValueKind.String,
            }), at);
        }

        foreach (JsonElement name in schema.TryGetProperty("required", out JsonElement required) ? required.EnumerateArray() : default)
        {
            Assert.That(value.TryGetProperty(name.GetString()!, out _), Is.True, $"{at}.{name}");
        }

        if (schema.TryGetProperty("properties", out JsonElement properties))
        {
            foreach (JsonProperty property in value.EnumerateObject())
            {
                Assert.That(properties.TryGetProperty(property.Name, out JsonElement child), Is.True, $"{at}.{property.Name} is not documented");
                Check(root, child, property.Value, $"{at}.{property.Name}");
            }
        }

        if (schema.TryGetProperty("items", out JsonElement items))
        {
            foreach (JsonElement item in value.EnumerateArray())
            {
                Check(root, items, item, at + "[]");
            }
        }
    }
}