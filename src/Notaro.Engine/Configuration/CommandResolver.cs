using System.Collections.Immutable;
using System.Text.Json.Nodes;

using Notaro.Json;

namespace Notaro.Configuration;

/// <summary>How one command line is identified, and which policies apply to it.</summary>
public sealed record ResolvedCommand(ValidationIdentity Identity, PortablePath Directory, IntegrationPolicy Integration, bool CompositionReuse);

public static class CommandResolver
{
    /// <param name="alias">Requires a match with this alias. Without it, the only matching alias is used, if any.</param>
    public static ResolvedCommand Resolve(WorkspaceConfiguration configuration, ImmutableArray<string> arguments, PortablePath directory, string? alias = null, IntegrationPolicy? integration = null)
    {
        AliasDeclaration[] matches = [.. configuration.Aliases.Where(a => (alias is null || a.Name == alias) && Matches(a, arguments, directory))];
        if (alias is not null && matches.Length == 0)
        {
            throw new NotaroException(DiagnosticCodes.AliasMismatch, configuration.Aliases.Any(a => a.Name == alias)
                ? $"The command or its directory does not match alias '{alias}'."
                : $"Alias '{alias}' is not declared.");
        }

        if (matches.Length > 1)
        {
            throw new NotaroException(DiagnosticCodes.AliasMismatch, $"The command matches several aliases: {string.Join(", ", matches.Select(static m => m.Name))}. Select one with --alias.");
        }

        AliasDeclaration? match = matches.FirstOrDefault();
        return new ResolvedCommand(
            match is null ? Fingerprinting.CommandIdentity(arguments, directory) : IdentityOf(match),
            directory,
            integration ?? match?.Integration ?? configuration.Integration ?? IntegrationPolicy.Optional,
            match?.CompositionReuse ?? configuration.CompositionReuse);
    }

    /// <summary>Includes the definition, so changing the alias never reuses evidence of another command.</summary>
    public static ValidationIdentity IdentityOf(AliasDeclaration alias) => new($"alias:{alias.Name}:sha256:" + CanonicalJson.Digest(new JsonObject
    {
        ["command"] = Array(alias.Command),
        ["directory"] = alias.Directory.Value,
        ["optionalPrefixes"] = new JsonArray([.. alias.OptionalPrefixes.Select(Array)]),
    }));

    private static JsonNode Array(ImmutableArray<string> values) => new JsonArray([.. values.Select(static v => JsonValue.Create(v))]);

    // Exactly the command, or one permitted prefix followed by exactly the command.
    private static bool Matches(AliasDeclaration alias, ImmutableArray<string> arguments, PortablePath directory)
        => alias.Directory == directory && (arguments.SequenceEqual(alias.Command) || alias.OptionalPrefixes.Any(p => arguments.SequenceEqual([.. p, .. alias.Command])));
}