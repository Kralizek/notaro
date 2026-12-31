using System.Collections.Immutable;
using System.Text.Json;

namespace Notaro.Configuration;

/// <summary>What a wrapped command must do about native integrations.</summary>
public enum IntegrationPolicy
{
    /// <summary>Generic evidence is used unless an integration participates.</summary>
    Optional,

    /// <summary>Generic evidence is never used. Silence is a warning.</summary>
    Expected,

    /// <summary>Generic evidence is never used. Silence is an operational error.</summary>
    Required,
}

/// <summary>A configured input or store. Only its kind can interpret the settings.</summary>
public sealed record ProviderDeclaration(string Kind, JsonElement Settings);

public sealed record AliasDeclaration(
    string Name,
    ImmutableArray<string> Command,
    PortablePath Directory,
    ImmutableArray<ImmutableArray<string>> OptionalPrefixes,
    IntegrationPolicy? Integration,
    bool? CompositionReuse);

/// <param name="Root">Physical workspace root. Portable paths are relative to it.</param>
/// <param name="ConfigurationDirectory">Where the configuration was declared, which may be outside the workspace.</param>
/// <param name="ConfigurationPath">Null when the zero-configuration presets are used.</param>
public sealed record WorkspaceConfiguration(
    string Root,
    string ConfigurationDirectory,
    string? ConfigurationPath,
    ImmutableSortedDictionary<string, ProviderDeclaration> Inputs,
    ProviderDeclaration Store,
    IntegrationPolicy? Integration,
    bool CompositionReuse,
    ImmutableArray<AliasDeclaration> Aliases);