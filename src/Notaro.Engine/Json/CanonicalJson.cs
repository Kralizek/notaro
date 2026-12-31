using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Notaro.Json;

/// <summary>
/// RFC 8785 (JCS) serialization over a strict input model: no duplicate properties, no invalid Unicode and no number that
/// another implementation could read differently.
/// </summary>
public static class CanonicalJson
{
    private const double MaxSafeInteger = 9007199254740991;
    private static readonly UTF8Encoding s_strictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>Parses one strict JSON document and validates all of its values.</summary>
    public static JsonElement Parse(ReadOnlySpan<byte> utf8)
    {
        try
        {
            JsonElement element = JsonElement.Parse(utf8, new JsonDocumentOptions { AllowDuplicateProperties = false });
            _ = Serialize(element);
            return element;
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or DecoderFallbackException)
        {
            throw Invalid(e.Message, e);
        }
    }

    public static JsonElement Parse(string json) => Parse(Encode(json));

    /// <summary>Converts a constructed document. Unlike the framework, it rejects invalid Unicode instead of replacing it.</summary>
    public static JsonElement ToElement(JsonNode? node)
    {
        CheckStrings(node);
        return JsonSerializer.SerializeToElement(node, NodeContext.Default.JsonNode!);
    }

    public static byte[] Serialize(JsonNode? node) => Serialize(ToElement(node));

    public static byte[] Serialize(JsonElement element)
    {
        var builder = new StringBuilder();
        Write(builder, element);
        return Encode(builder.ToString());
    }

    /// <summary>Lowercase hexadecimal SHA-256 of the canonical bytes.</summary>
    public static string Digest(JsonNode? node) => Digest(Serialize(node));

    public static string Digest(JsonElement element) => Digest(Serialize(element));

    public static string Digest(ReadOnlySpan<byte> bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    /// <summary>One canonical JSON string.</summary>
    internal static string Quote(string value)
    {
        _ = Encode(value);
        var builder = new StringBuilder(value.Length + 2);
        WriteString(builder, value);
        return builder.ToString();
    }

    private static void Write(StringBuilder builder, JsonElement element)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                char separator = '{';
                foreach (JsonProperty property in Sorted(element))
                {
                    builder.Append(separator);
                    WriteString(builder, property.Name);
                    builder.Append(':');
                    Write(builder, property.Value);
                    separator = ',';
                }

                builder.Append(separator == '{' ? "{}" : "}");
                break;
            case JsonValueKind.Array:
                builder.Append('[');
                bool first = true;
                foreach (JsonElement item in element.EnumerateArray())
                {
                    if (!first)
                    {
                        builder.Append(',');
                    }

                    Write(builder, item);
                    first = false;
                }

                builder.Append(']');
                break;
            case JsonValueKind.String:
                WriteString(builder, ReadString(element));
                break;
            case JsonValueKind.Number:
                builder.Append(FormatNumber(element.GetRawText()));
                break;
            case JsonValueKind.True:
                builder.Append("true");
                break;
            case JsonValueKind.False:
                builder.Append("false");
                break;
            case JsonValueKind.Null:
                builder.Append("null");
                break;
            default:
                throw Invalid("A required JSON value is missing.");
        }
    }

    private static JsonProperty[] Sorted(JsonElement element)
    {
        try
        {
            JsonProperty[] properties = [.. element.EnumerateObject()];
            // UTF-16 code unit order, as RFC 8785 requires.
            Array.Sort(properties, static (a, b) => string.CompareOrdinal(a.Name, b.Name));
            for (int i = 1; i < properties.Length; i++)
            {
                if (properties[i].Name == properties[i - 1].Name)
                {
                    throw Invalid("A JSON object contains a duplicate property.");
                }
            }

            return properties;
        }
        catch (InvalidOperationException e)
        {
            throw Invalid("A JSON property name contains invalid Unicode.", e);
        }
    }

    private static string ReadString(JsonElement element)
    {
        try
        {
            return element.GetString()!;
        }
        catch (InvalidOperationException e)
        {
            throw Invalid("A JSON string contains invalid Unicode.", e);
        }
    }

    private static void WriteString(StringBuilder builder, string value)
    {
        builder.Append('"');
        foreach (char c in value)
        {
            _ = c switch
            {
                '"' => builder.Append("\\\""),
                '\\' => builder.Append("\\\\"),
                '\b' => builder.Append("\\b"),
                '\t' => builder.Append("\\t"),
                '\n' => builder.Append("\\n"),
                '\f' => builder.Append("\\f"),
                '\r' => builder.Append("\\r"),
                < ' ' => builder.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture)),
                _ => builder.Append(c),
            };
        }

        builder.Append('"');
    }

    /// <summary>ECMAScript number formatting. Rejects values that a double cannot hold exactly as written.</summary>
    private static string FormatNumber(string raw)
    {
        double value = double.Parse(raw, NumberStyles.Float, CultureInfo.InvariantCulture);
        if (!double.IsFinite(value) || (double.IsInteger(value) && Math.Abs(value) > MaxSafeInteger))
        {
            throw Invalid("A JSON number is outside the interoperable range. Encode it as a string.");
        }

        // "R" yields the shortest digits that identify this double.
        (string digits, int exponent) = Decompose(value.ToString("R", CultureInfo.InvariantCulture));
        if (Decompose(raw) != (digits, exponent))
        {
            throw Invalid("A JSON number has more precision than a double. Encode it as a string.");
        }

        if (digits.Length == 0)
        {
            return "0";
        }

        // digits × 10^(point - digits.Length), the notation of ECMA-262 Number::toString.
        int point = exponent + digits.Length;
        string text = point switch
        {
            > 21 => Exponential(digits, point - 1),
            > 0 when digits.Length <= point => digits.PadRight(point, '0'),
            > 0 => $"{digits[..point]}.{digits[point..]}",
            > -6 => $"0.{new string('0', -point)}{digits}",
            _ => Exponential(digits, point - 1),
        };
        return value < 0 ? "-" + text : text;
    }

    private static string Exponential(string digits, int exponent)
    {
        string mantissa = digits.Length == 1 ? digits : $"{digits[0]}.{digits[1..]}";
        return string.Create(CultureInfo.InvariantCulture, $"{mantissa}e{(exponent < 0 ? "-" : "+")}{Math.Abs(exponent)}");
    }

    /// <summary>Significant digits without leading or trailing zeros, and the power of ten of the last one.</summary>
    private static (string Digits, int Exponent) Decompose(string number)
    {
        int e = number.AsSpan().IndexOfAny('e', 'E');
        ReadOnlySpan<char> mantissa = number.AsSpan(0, e < 0 ? number.Length : e).TrimStart('-');
        if (e >= 0 && !int.TryParse(number.AsSpan(e + 1), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out _))
        {
            throw Invalid("A JSON number has an unsupported exponent.");
        }

        int exponent = e < 0 ? 0 : int.Parse(number.AsSpan(e + 1), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
        int dot = mantissa.IndexOf('.');
        string digits = dot < 0 ? mantissa.ToString() : string.Concat(mantissa[..dot], mantissa[(dot + 1)..]);
        exponent -= dot < 0 ? 0 : mantissa.Length - dot - 1;
        string trimmed = digits.TrimEnd('0');
        exponent += digits.Length - trimmed.Length;
        trimmed = trimmed.TrimStart('0');
        return trimmed.Length == 0 ? ("", 0) : (trimmed, exponent);
    }

    private static void CheckStrings(JsonNode? node)
    {
        switch (node)
        {
            case JsonObject properties:
                foreach ((string name, JsonNode? value) in properties)
                {
                    _ = Encode(name);
                    CheckStrings(value);
                }

                break;
            case JsonArray items:
                foreach (JsonNode? item in items)
                {
                    CheckStrings(item);
                }

                break;
            case JsonValue value when value.TryGetValue(out string? text):
                _ = Encode(text);
                break;
        }
    }

    private static byte[] Encode(string text)
    {
        try
        {
            return s_strictUtf8.GetBytes(text);
        }
        catch (EncoderFallbackException e)
        {
            throw Invalid("A string contains invalid Unicode.", e);
        }
    }

    private static NotaroException Invalid(string message, Exception? inner = null) => new(DiagnosticCodes.InvalidJson, message, inner);
}