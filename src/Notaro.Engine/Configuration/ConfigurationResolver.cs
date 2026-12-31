using System.Collections.Immutable;
using System.Text.Json.Nodes;

using Notaro.Json;

namespace Notaro.Configuration;

/// <summary>Finds the one workspace of an invocation. The CLI and the native integrations share these rules.</summary>
public static class ConfigurationResolver
{
    public const string FileName = "notaro.yaml";
    private const string Code = DiagnosticCodes.ConfigurationInvalid;

    /// <param name="explicitConfiguration">Replaces discovery. It may be outside the workspace when a root is given.</param>
    /// <param name="explicitRoot">Identifies the workspace independently of the configuration file.</param>
    public static WorkspaceConfiguration Resolve(string workingDirectory, string? explicitConfiguration = null, string? explicitRoot = null)
    {
        string current = PhysicalPath.Resolve(workingDirectory);
        string? root = explicitRoot is null ? null : PhysicalPath.Resolve(Path.GetFullPath(explicitRoot, workingDirectory));
        if (root is not null && !Directory.Exists(root))
        {
            throw new NotaroException(Code, $"The workspace root '{root}' does not exist.");
        }

        string? path = explicitConfiguration is not null
            ? PhysicalPath.Resolve(Path.GetFullPath(explicitConfiguration, workingDirectory))
            : PhysicalPath.FindUpward(current, static d => File.Exists(Path.Combine(d, FileName))) is { } directory ? Path.Combine(directory, FileName) : null;

        WorkspaceConfiguration configuration = path is null ? Preset(root ?? FindGitRoot(current) ?? current) : ConfigurationReader.Read(ReadFile(path), path, root);
        return PhysicalPath.Contains(configuration.Root, current)
            ? configuration
            : throw new NotaroException(Code, $"The working directory '{current}' is outside the workspace root '{configuration.Root}'. Use --root to select the workspace of an external configuration.");
    }

    /// <summary>Null outside a repository. A worktree has a ".git" file instead of a directory.</summary>
    public static string? FindGitRoot(string directory)
        => PhysicalPath.FindUpward(directory, static d => Directory.Exists(Path.Combine(d, ".git")) || File.Exists(Path.Combine(d, ".git")));

    private static WorkspaceConfiguration Preset(string root)
    {
        var none = CanonicalJson.ToElement(new JsonObject());
        string kind = FindGitRoot(root) is null ? "filesystem" : "git";
        return new WorkspaceConfiguration(root, root, null,
            ImmutableSortedDictionary.CreateRange(StringComparer.Ordinal,
            [
                KeyValuePair.Create("source", new ProviderDeclaration(kind, none)),
                KeyValuePair.Create("platform", new ProviderDeclaration("platform", none)),
            ]),
            new ProviderDeclaration(kind, none), null, false, []);
    }

    private static string ReadFile(string path)
    {
        try
        {
            return File.ReadAllText(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new NotaroException(Code, $"The configuration '{path}' cannot be read: {e.Message}", e);
        }
    }
}