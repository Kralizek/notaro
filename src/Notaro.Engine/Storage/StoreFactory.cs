using System.Collections.Immutable;
using System.Text.Json.Nodes;

using Notaro.Configuration;
using Notaro.Inputs;
using Notaro.Json;
using Notaro.Providers;

namespace Notaro.Storage;

internal static class StoreFactory
{
    private const string Code = DiagnosticCodes.ConfigurationInvalid;

    public static async Task<IValidationStore> CreateAsync(WorkspaceConfiguration configuration, ProviderScope scope, CancellationToken cancellationToken)
    {
        ProviderDeclaration store = configuration.Store;
        switch (store.Kind)
        {
            case "git":
                ConfigurationReader.Allow(store.Settings, "store.settings.", "remote", "branch");
                return await GitStore.OpenAsync(configuration.Root, store.Settings.OptionalString("remote", Code) ?? GitStore.DefaultRemote,
                    store.Settings.OptionalString("branch", Code) ?? GitStore.DefaultBranch, cancellationToken).ConfigureAwait(false);
            case "filesystem":
                ConfigurationReader.Allow(store.Settings, "store.settings.", "path");
                return CreateFilesystem(configuration, store.Settings.OptionalString("path", Code));
            case "plugin":
                (ImmutableArray<string> command, ProviderDirectory mode) = InputFactory.ReadProcess(store, "store.settings", allowCurrent: false);
                return new PluginStore(new PluginProcess("store", command, mode, scope.Paths));
            case "service":
                (command, mode) = InputFactory.ReadProcess(store, "store.settings", allowCurrent: false);
                return new ServiceStore(scope.Add(new ServiceProcess("store", command, mode, scope.Paths)));
            default:
                throw new NotaroException(Code, $"The store has the unknown kind '{store.Kind}'.");
        }
    }

    private static LocalStore CreateFilesystem(WorkspaceConfiguration configuration, string? path)
    {
        string root = CanonicalJson.Digest(JsonValue.Create(configuration.Root));
        string directory = path is null
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify), "notaro", "stores", root)
            : PhysicalPath.Resolve(Path.GetFullPath(path, configuration.ConfigurationDirectory));

        // Evidence inside the fingerprinted files would change every fingerprint it is stored under.
        string scope = (configuration.Inputs.Values.Any(static i => i.Kind == "git") ? ConfigurationResolver.FindGitRoot(configuration.Root) : null) ?? configuration.Root;
        return PhysicalPath.Contains(scope, directory)
            ? throw new NotaroException(Code, $"The store '{directory}' must be outside the fingerprinted folder '{scope}'. Set 'store.settings.path'.")
            : new LocalStore(directory, "filesystem:" + CanonicalJson.Digest(JsonValue.Create(directory)));
    }
}