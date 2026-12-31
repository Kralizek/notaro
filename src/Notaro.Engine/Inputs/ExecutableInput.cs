using System.Collections.Immutable;
using System.Text.Json.Nodes;

using Notaro.Json;
using Notaro.Processes;

namespace Notaro.Inputs;

internal enum ProviderDirectory
{
    /// <summary>Where the configuration was declared.</summary>
    Config,

    /// <summary>The workspace root.</summary>
    Root,

    /// <summary>The working directory of the validation.</summary>
    Current,
}

/// <summary>Where the processes of configured providers run, and who sees their diagnostic output.</summary>
internal sealed record ProviderPaths(string Root, string ConfigurationDirectory, Action<string>? Diagnostics = null)
{
    public string Resolve(ProviderDirectory mode, ValidationContext context) => mode switch
    {
        ProviderDirectory.Config => ConfigurationDirectory,
        ProviderDirectory.Root => Root,
        _ => context.WorkingDirectory.ToPhysical(Root),
    };
}

/// <summary>The digest of exactly what a command writes to standard output. Its standard error is diagnostic only.</summary>
internal sealed class ExecutableInput(string name, ImmutableArray<string> command, ProviderDirectory mode, ProviderPaths paths) : IInputProvider
{
    public async Task<FingerprintContribution> GetContributionAsync(Validation validation, ValidationContext context, CancellationToken cancellationToken)
    {
        ProcessResult result = await ProcessRunner.RunAsync(ProcessRunner.CreateStartInfo(command, paths.Resolve(mode, context)), default, cancellationToken).ConfigureAwait(false);
        paths.Diagnostics?.Invoke(result.Error);
        return result.ExitCode == 0
            ? new FingerprintContribution(CanonicalJson.ToElement(JsonValue.Create(CanonicalJson.Digest(result.Output))), new ProviderProvenance("executable", EngineVersion.Current))
            : throw new NotaroException(DiagnosticCodes.InputFailed, $"The command of input '{name}' failed with exit code {result.ExitCode}.");
    }
}