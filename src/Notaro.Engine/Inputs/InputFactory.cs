using System.Collections.Immutable;
using System.Text.Json;

using Notaro.Configuration;
using Notaro.Json;
using Notaro.Providers;

namespace Notaro.Inputs;

internal static class InputFactory
{
    private const string Code = DiagnosticCodes.ConfigurationInvalid;

    /// <summary>Creates every declared input. Settings are validated here, before anything runs. The scope ends them.</summary>
    public static InputSet Create(WorkspaceConfiguration configuration, ProviderScope scope)
        => scope.Add(new InputSet([.. configuration.Inputs.Select(input => Create(configuration, scope, input.Key, input.Value))]));

    private static NamedInput Create(WorkspaceConfiguration configuration, ProviderScope scope, string name, ProviderDeclaration declaration)
    {
        string where = $"inputs.{name}.settings";
        switch (declaration.Kind)
        {
            case "git":
                ConfigurationReader.Allow(declaration.Settings, where + ".");
                return new NamedInput(name, new GitInput(configuration.Root), DependsOnValidation: false);
            case "filesystem":
                ConfigurationReader.Allow(declaration.Settings, where + ".", "exclude");
                ImmutableArray<string> exclude = declaration.Settings.Optional("exclude") is null ? [] : ReadStrings(declaration.Settings, "exclude", where);
                return new NamedInput(name, new FilesystemInput(configuration.Root, exclude), DependsOnValidation: false);
            case "platform":
                ConfigurationReader.Allow(declaration.Settings, where + ".");
                return new NamedInput(name, new PlatformInput(), DependsOnValidation: false);
            case "environment":
                ConfigurationReader.Allow(declaration.Settings, where + ".", "variables", "ignoreCase");
                return new NamedInput(name, new EnvironmentInput(name, ReadStrings(declaration.Settings, "variables", where),
                    declaration.Settings.Optional("ignoreCase") is not null && declaration.Settings.RequiredBoolean("ignoreCase", Code)), DependsOnValidation: false);
            case "executable":
                (ImmutableArray<string> command, ProviderDirectory mode) = ReadProcess(declaration, where, allowCurrent: true);
                return new NamedInput(name, new ExecutableInput(name, command, mode, scope.Paths), DependsOnValidation: mode == ProviderDirectory.Current);
            case "plugin":
                (command, mode) = ReadProcess(declaration, where, allowCurrent: true);
                return new NamedInput(name, new PluginInput(new PluginProcess(name, command, mode, scope.Paths)), DependsOnValidation: true);
            case "service":
                (command, mode) = ReadProcess(declaration, where, allowCurrent: false);
                return new NamedInput(name, new ServiceInput(scope.Add(new ServiceProcess(name, command, mode, scope.Paths))), DependsOnValidation: true);
            default:
                throw new NotaroException(Code, $"'inputs.{name}' has the unknown kind '{declaration.Kind}'.");
        }
    }

    private static ImmutableArray<string> ReadStrings(JsonElement settings, string property, string where)
        => [.. settings.RequiredArray(property, Code).Select(e => e.ValueKind == JsonValueKind.String ? e.GetString()! : throw new NotaroException(Code, $"'{where}.{property}' must contain only strings."))];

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