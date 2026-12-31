using System.Collections.Concurrent;
using System.Text;
using System.Text.Json.Nodes;

using Notaro.Configuration;
using Notaro.Json;
using Notaro.Processes;

namespace Notaro.Inputs;

/// <summary>
/// The working tree of the whole containing repository. The index only selects tracked paths; type, mode and bytes come from
/// disk, so staging and committing change nothing.
/// </summary>
internal sealed class GitInput : IInputProvider
{
    private static readonly UTF8Encoding s_utf8 = new(false, throwOnInvalidBytes: true);
    private readonly GitCli _git;
    private readonly string _repository;
    private readonly string _workspace;

    public GitInput(string workspaceRoot)
    {
        _repository = ConfigurationResolver.FindGitRoot(workspaceRoot)
            ?? throw new NotaroException(DiagnosticCodes.ConfigurationInvalid, $"The workspace root '{workspaceRoot}' is not inside a Git repository, which 'kind: git' requires.");
        _workspace = PortablePath.FromPhysical(_repository, workspaceRoot).Value;
        _git = new GitCli(_repository);
    }

    public async Task<FingerprintContribution> GetContributionAsync(Validation validation, ValidationContext context, CancellationToken cancellationToken)
    {
        Task<ProcessResult> trackedTask = _git.RunAsync(["ls-files", "-z", "--cached", "--stage"], cancellationToken);
        // Only the repository's own .gitignore files. A personal exclude must not hide a file from the fingerprint.
        Task<ProcessResult> untrackedTask = _git.RunAsync(["ls-files", "-z", "--others", "--exclude-per-directory=.gitignore"], cancellationToken);
        Task<ProcessResult> fileModeTask = _git.TryRunAsync(["config", "--type=bool", "--get", "core.fileMode"], cancellationToken);
        await Task.WhenAll(trackedTask, untrackedTask, fileModeTask).ConfigureAwait(false);

        // Paths and their mode in the index, null when untracked.
        var paths = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (string line in Lines((await trackedTask.ConfigureAwait(false)).Output))
        {
            int tab = line.IndexOf('\t', StringComparison.Ordinal);
            string mode = line[..6], path = line[(tab + 1)..];
            paths[path] = mode != "160000" ? mode : throw Snapshot.Unsupported(path, "submodules are not supported");
        }

        foreach (string path in Lines((await untrackedTask.ConfigureAwait(false)).Output))
        {
            paths[path] = path[^1] != '/' ? null : throw Snapshot.Unsupported(path, "it is another Git repository. Remove it or ignore it in .gitignore");
        }

        bool trustsDisk = !OperatingSystem.IsWindows() && (await fileModeTask.ConfigureAwait(false)).OutputText.Trim() != "false";
        var entries = new ConcurrentBag<SnapshotEntry>();
        await Parallel.ForEachAsync(paths, cancellationToken, (item, _) =>
        {
            (string path, string? indexMode) = item;
            SnapshotEntry entry = MaterializedTree.Read(_repository, path, disk => trustsDisk ? disk == true : indexMode == "100755");
            entries.Add(indexMode == "120000" && entry is FileEntry
                ? throw Snapshot.Unsupported(path, "Git checked out a symbolic link as a regular file")
                : entry);
            return ValueTask.CompletedTask;
        }).ConfigureAwait(false);
        MaterializedTree.ValidateLinks(_repository, entries);

        return new FingerprintContribution(
            // Without the workspace, two nested workspaces would have equal fingerprints for equal commands.
            CanonicalJson.ToElement(new JsonObject { ["schema"] = "git/1", ["workspace"] = _workspace, ["entries"] = Snapshot.Digest(entries) }),
            new ProviderProvenance("git", EngineVersion.Current));
    }

    private static IEnumerable<string> Lines(byte[] output)
    {
        try
        {
            return s_utf8.GetString(output).Split('\0', StringSplitOptions.RemoveEmptyEntries);
        }
        catch (DecoderFallbackException e)
        {
            throw new NotaroException(DiagnosticCodes.InputUnsupported, "The repository contains a path that is not valid UTF-8.", e);
        }
    }
}