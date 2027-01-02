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
                if (declaration.Settings.Optional("exclude") is not null)
                {
                    throw new NotaroException(Code, $"'{where}.exclude' was replaced by '{where}.ignore', which has the rules of .gitignore. Put '/' in front of each pattern to keep its meaning, and remove '.git', which is left out by default.");
                }

                ConfigurationReader.Allow(declaration.Settings, where + ".", "includeGitMetadata", "ignore");
                return new NamedInput(name, new FilesystemInput(configuration.Root,
                    new IgnoreRules(declaration.Settings.Optional("ignore") is null ? [] : ReadStrings(declaration.Settings, "ignore", where), where + ".ignore"),
                    declaration.Settings.Optional("includeGitMetadata") is not null && declaration.Settings.RequiredBoolean("includeGitMetadata", Code)), DependsOnValidation: false);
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