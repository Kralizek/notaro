using System.Collections.Concurrent;
using System.Text;
using System.Text.Json.Nodes;

using Notaro.Configuration;
using Notaro.Json;
using Notaro.Processes;

namespace Notaro.Inputs;

/// <summary>
/// The working tree of the whole containing repository. The index only selects tracked paths; type, mode and bytes come from
/// disk, so staging and committing change nothing. A tracked path that was deleted is no entry, as after staging that.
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
        Task<ProcessResult> trackedTask = _git.RunAsync(["ls-files", "-z", "-t", "--cached", "--stage"], cancellationToken);
        // Only the repository's own .gitignore files. A personal exclude must not hide a file from the fingerprint.
        Task<ProcessResult> untrackedTask = _git.RunAsync(["ls-files", "-z", "--others", "--exclude-per-directory=.gitignore"], cancellationToken);
        await Task.WhenAll(trackedTask, untrackedTask).ConfigureAwait(false);

        // Each line is '<tag> <mode> <object> <stage>\t<path>'. The tag S means skip-worktree: a sparse checkout left the file out.
        var paths = new Dictionary<string, Listed>(StringComparer.Ordinal);
        foreach (string line in Lines((await trackedTask.ConfigureAwait(false)).Output))
        {
            int tab = line.IndexOf('\t', StringComparison.Ordinal);
            string mode = line[2..8], path = line[(tab + 1)..];
            paths[path] = mode != "160000" ? new Listed(mode, Sparse: line[0] == 'S') : throw Snapshot.Unsupported(path, "submodules are not supported");
        }

        ProcessResult untracked = await untrackedTask.ConfigureAwait(false);
        if (untracked.Error.Split('\n').FirstOrDefault(static l => l.Contains("could not open directory", StringComparison.Ordinal)) is { } unreadable)
        {
            // Git leaves out whatever is below it and still succeeds.
            throw new NotaroException(DiagnosticCodes.InputUnsupported, $"The repository cannot be read completely: {unreadable.Trim()}");
        }

        foreach (string path in Lines(untracked.Output))
        {
            paths[path] = path[^1] != '/' ? new Listed(null, Sparse: false) : throw Snapshot.Unsupported(path, "it is another Git repository. Remove it or ignore it in .gitignore");
        }

        var entries = new ConcurrentBag<SnapshotEntry>();
        var folders = new ConcurrentBag<string>();
        await Parallel.ForEachAsync(paths, cancellationToken, (item, _) =>
        {
            (string path, (string? indexMode, bool sparse)) = item;
            SnapshotEntry entry = MaterializedTree.Read(_repository, path,
                // 'core.fileMode=false' only tells Git to ignore the mode. The system still decides by it what can be executed.
                disk => disk ?? indexMode == "100755", paths.ContainsKey);
            if (indexMode == "120000" && entry is FileEntry)
            {
                throw Snapshot.Unsupported(path, "Git checked out a symbolic link as a regular file");
            }

            if (entry is AbsentEntry && Directory.Exists(MaterializedTree.Physical(_repository, path)))
            {
                folders.Add(path);
            }

            // A deleted file is no entry. An untracked one that vanished since it was listed is: the observation is inconsistent.
            if (entry is not AbsentEntry || sparse || indexMode is null)
            {
                entries.Add(entry);
            }

            return ValueTask.CompletedTask;
        }).ConfigureAwait(false);
        foreach (string folder in folders)
        {
            if (!entries.Any(e => e is not AbsentEntry && e.Path.StartsWith(folder + "/", StringComparison.Ordinal)))
            {
                throw Snapshot.Unsupported(folder, "the file became a folder of which Git lists no content");
            }
        }

        MaterializedTree.ValidateLinks(_repository, entries);

        return new FingerprintContribution(
            // Without the workspace, two nested workspaces would have equal fingerprints for equal commands.
            CanonicalJson.ToElement(new JsonObject { ["schema"] = "git/1", ["workspace"] = _workspace, ["entries"] = Snapshot.Digest(entries) }),
            new ProviderProvenance("git", EngineVersion.Current));
    }

    /// <param name="Mode">In the index, null when untracked.</param>
    private readonly record struct Listed(string? Mode, bool Sparse);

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