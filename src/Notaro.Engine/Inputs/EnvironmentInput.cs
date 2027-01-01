using System.Collections;
using System.Collections.Immutable;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

using Notaro.Json;

namespace Notaro.Inputs;

/// <summary>
/// The values of selected environment variables of this process. An unset variable is null, which differs from an empty one.
/// Only the configured names are contributed, and no message contains a value.
/// </summary>
internal sealed class EnvironmentInput : IInputProvider
{
    private readonly string _input;
    private readonly ImmutableArray<string> _names;
    private readonly bool _ignoreCase;

    /// <param name="ignoreCase">Every spelling of a name is the same variable. Limited to ASCII, where that means the same everywhere.</param>
    public EnvironmentInput(string input, ImmutableArray<string> names, bool ignoreCase)
    {
        foreach (string name in names)
        {
            if (name.Length == 0 || name != name.Trim() || name.Any(static c => c == '=' || char.IsControl(c)))
            {
                throw Invalid("contains an invalid name. A name is not empty and has no equals sign, control character or surrounding space");
            }

            if (name.StartsWith("NOTARO_", StringComparison.OrdinalIgnoreCase))
            {
                throw Invalid($"contains '{name}', but names that start with NOTARO_ are reserved");
            }

            if (ignoreCase && !Ascii.IsValid(name))
            {
                throw Invalid($"contains '{name}', but only ASCII names can be compared without their case");
            }
        }

        _input = input;
        _ignoreCase = ignoreCase;
        _names = ignoreCase ? [.. names.Select(static n => n.ToLowerInvariant())] : names;
        if (_names.Length == 0)
        {
            throw Invalid("must name at least one variable");
        }

        if (_names.GroupBy(static n => n, StringComparer.Ordinal).FirstOrDefault(static g => g.Count() > 1) is { } repeated)
        {
            throw Invalid($"contains '{repeated.Key}' more than once");
        }

        NotaroException Invalid(string problem) => new(DiagnosticCodes.ConfigurationInvalid, $"'inputs.{input}.settings.variables' {problem}.");
    }

    public Task<FingerprintContribution> GetContributionAsync(Validation validation, ValidationContext context, CancellationToken cancellationToken)
        => Task.FromResult(new FingerprintContribution(
            Describe(Environment.GetEnvironmentVariables().Cast<DictionaryEntry>().Select(static v => KeyValuePair.Create((string)v.Key, (string?)v.Value ?? "")), OperatingSystem.IsWindows()),
            new ProviderProvenance("environment", EngineVersion.Current)));

    /// <param name="systemIgnoresCase">
    /// On Windows, a program that asks for one spelling gets the value of any other. To call the variable unset there would be
    /// wrong, so the name is found as the system finds it.
    /// </param>
    internal JsonElement Describe(IEnumerable<KeyValuePair<string, string>> environment, bool systemIgnoresCase)
    {
        KeyValuePair<string, string>[] variables = [.. environment];
        return CanonicalJson.ToElement(new JsonObject
        {
            ["schema"] = "environment/1",
            ["ignoreCase"] = _ignoreCase,
            ["variables"] = new JsonObject(_names.Select(name => KeyValuePair.Create<string, JsonNode?>(name, Find(name) is { } value ? JsonValue.Create(value) : null))),
        });

        string? Find(string name)
        {
            string[] values = [.. variables.Where(v => IsSame(v.Key, name)).Select(static v => v.Value).Distinct(StringComparer.Ordinal)];
            return values.Length > 1 ? throw Failed(name, "is set with several spellings that have different values")
                // The runtime replaces what it cannot decode, so different values would look equal.
                : values.Length == 1 && !IsExact(values[0]) ? throw Failed(name, "has a value that is not valid Unicode")
                : values.FirstOrDefault();
        }

        bool IsSame(string present, string name) => _ignoreCase ? Ascii.EqualsIgnoreCase(present, name) : string.Equals(present, name, systemIgnoresCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
    }

    private static bool IsExact(string value)
    {
        foreach (Rune rune in value.EnumerateRunes())
        {
            if (rune == Rune.ReplacementChar)
            {
                return false;
            }
        }

        return true;
    }

    private NotaroException Failed(string name, string problem) => new(DiagnosticCodes.InputFailed, $"Input '{_input}' failed: the variable '{name}' {problem}.");
}