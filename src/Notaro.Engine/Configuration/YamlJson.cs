using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;

namespace Notaro.Configuration;

/// <summary>Reads one YAML document with the YAML 1.2 core schema, so "no" and "1:20" stay strings.</summary>
internal static partial class YamlJson
{
    public static JsonNode? Parse(string yaml)
    {
        try
        {
            var stream = new YamlStream();
            stream.Load(new StringReader(yaml));
            return stream.Documents.Count == 1
                ? Convert(stream.Documents[0].RootNode, 0)
                : throw new NotaroException(DiagnosticCodes.ConfigurationInvalid, "The file must contain exactly one YAML document.");
        }
        catch (YamlException e)
        {
            throw new NotaroException(DiagnosticCodes.ConfigurationInvalid, $"Invalid YAML at line {e.Start.Line}: {e.InnerException?.Message ?? e.Message}", e);
        }
    }

    private static JsonNode? Convert(YamlNode node, int depth)
    {
        if (depth > 32)
        {
            throw new NotaroException(DiagnosticCodes.ConfigurationInvalid, "The YAML document is nested too deeply.");
        }

        switch (node)
        {
            case YamlMappingNode mapping:
                var json = new JsonObject();
                foreach ((YamlNode key, YamlNode value) in mapping)
                {
                    if (key is not YamlScalarNode { Value: { } name } || !json.TryAdd(name, Convert(value, depth + 1)))
                    {
                        throw new NotaroException(DiagnosticCodes.ConfigurationInvalid, $"Invalid or duplicate key at line {key.Start.Line}.");
                    }
                }

                return json;
            case YamlSequenceNode sequence:
                return new JsonArray([.. sequence.Select(item => Convert(item, depth + 1))]);
            case YamlScalarNode { Style: ScalarStyle.Plain, Tag.IsEmpty: true } plain:
                return Scalar(plain.Value ?? "");
            case YamlScalarNode scalar:
                return JsonValue.Create(scalar.Value);
            default:
                throw new NotaroException(DiagnosticCodes.ConfigurationInvalid, $"Unsupported YAML at line {node.Start.Line}.");
        }
    }

    private static JsonNode? Scalar(string text) => text switch
    {
        "" or "~" or "null" or "Null" or "NULL" => null,
        "true" or "True" or "TRUE" => JsonValue.Create(true),
        "false" or "False" or "FALSE" => JsonValue.Create(false),
        _ when IntegerPattern().IsMatch(text) && long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long integer) => JsonValue.Create(integer),
        _ when NumberPattern().IsMatch(text) => JsonValue.Create(double.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture)),
        _ => JsonValue.Create(text),
    };

    [GeneratedRegex(@"^[-+]?[0-9]+$", RegexOptions.CultureInvariant)]
    private static partial Regex IntegerPattern();

    [GeneratedRegex(@"^[-+]?(\.[0-9]+|[0-9]+(\.[0-9]*)?)([eE][-+]?[0-9]+)?$", RegexOptions.CultureInvariant)]
    private static partial Regex NumberPattern();
}