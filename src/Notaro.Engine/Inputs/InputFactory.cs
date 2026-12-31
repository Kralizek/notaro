using System.Collections.Immutable;
using System.Text.Json;

using Notaro.Configuration;
using Notaro.Json;

namespace Notaro.Inputs;

internal static class InputFactory
{
    private const string Code = DiagnosticCodes.ConfigurationInvalid;

    /// <summary>Creates every declared input. Settings are validated here, before anything runs.</summary>
    public static InputSet Create(WorkspaceConfiguration configuration)
        => new([.. configuration.Inputs.Select(input => Create(configuration, input.Key, input.Value))]);

    private static NamedInput Create(WorkspaceConfiguration configuration, string name, ProviderDeclaration declaration)
    {
        string where = $"inputs.{name}.settings";
        var paths = new ProviderPaths(configuration.Root, configuration.ConfigurationDirectory);
        switch (declaration.Kind)
        {
            case "git":
                ConfigurationReader.Allow(declaration.Settings, where + ".");
                return new NamedInput(name, new GitInput(configuration.Root), DependsOnValidation: false);
            case "filesystem":
                ConfigurationReader.Allow(declaration.Settings, where + ".", "exclude");
                ImmutableArray<string> exclude = declaration.Settings.Optional("exclude") is null ? []
                    : [.. declaration.Settings.RequiredArray("exclude", Code).Select(static e => e.ValueKind == JsonValueKind.String ? e.GetString()! : throw new NotaroException(Code, "Exclusions must be strings."))];
                return new NamedInput(name, new FilesystemInput(configuration.Root, exclude), DependsOnValidation: false);
            case "platform":
                ConfigurationReader.Allow(declaration.Settings, where + ".");
                return new NamedInput(name, new PlatformInput(), DependsOnValidation: false);
            case "executable":
                (ImmutableArray<string> command, ProviderDirectory mode) = ReadProcess(declaration, where, allowCurrent: true);
                return new NamedInput(name, new ExecutableInput(name, command, mode, paths), DependsOnValidation: mode == ProviderDirectory.Current);
            default:
                throw new NotaroException(Code, $"'inputs.{name}' has the unknown kind '{declaration.Kind}'.");
        }
    }

    public static (ImmutableArray<string> Command, ProviderDirectory Mode) ReadProcess(ProviderDeclaration declaration, string where, bool allowCurrent)
    {
        ConfigurationReader.Allow(declaration.Settings, where + ".", "command", "workingDirectory");
        return (ConfigurationReader.ReadCommand(declaration.Settings.Required("command", Code), where + ".command"), declaration.Settings.OptionalString("workingDirectory", Code) switch
        {
            null or "config" => ProviderDirectory.Config,
            "root" => ProviderDirectory.Root,
            "current" when allowCurrent => ProviderDirectory.Current,
            "current" => throw new NotaroException(Code, $"'{where}.workingDirectory' cannot be 'current' for a store or a service."),
            _ => throw new NotaroException(Code, $"'{where}.workingDirectory' must be config, root or current."),
        });
    }
}