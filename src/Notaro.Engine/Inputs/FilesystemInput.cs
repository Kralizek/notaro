using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Text.Json.Nodes;

using Notaro.Json;
using Notaro.Storage;

namespace Notaro.Inputs;

/// <summary>
/// All files below the workspace root, except what Notaro keeps there, Git metadata unless it is asked for, and what the consumer
/// leaves out, in this order: no rule brings back what an earlier step left out. Empty directories do not count.
/// </summary>
/// <param name="userData">Lets tests choose the folders of the user's data, which not every system can move.</param>
internal sealed class FilesystemInput(string root, IgnoreRules ignore, bool includeGitMetadata = false, ImmutableArray<string>? userData = null) : IInputProvider
{
    public async Task<FingerprintContribution> GetContributionAsync(Validation validation, ValidationContext context, CancellationToken cancellationToken)
    {
        var entries = new ConcurrentBag<SnapshotEntry>();
        try
        {
            var metadata = new MetadataPaths(root, userData ?? UserData.Directories);
            string[] paths = [.. Walk("", metadata, cancellationToken)];

            // A repository can keep its data in a folder that was listed before its '.git' entry.
            await Parallel.ForEachAsync(paths.Where(path => !metadata.IsNotaro(path)), cancellationToken, (path, _) =>
            {
                entries.Add(MaterializedTree.Read(root, path, static disk => disk == true, static _ => false));
                return ValueTask.CompletedTask;
            }).ConfigureAwait(false);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new NotaroException(DiagnosticCodes.InputUnsupported, $"The workspace cannot be read completely: {e.Message}", e);
        }

        MaterializedTree.ValidateLinks(root, entries);
        return new FingerprintContribution(
            CanonicalJson.ToElement(new JsonObject { ["schema"] = "filesystem/1", ["entries"] = Snapshot.Digest(entries) }),
            new ProviderProvenance("filesystem", EngineVersion.Current));
    }

    private IEnumerable<string> Walk(string directory, MetadataPaths metadata, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        foreach (FileSystemInfo item in new DirectoryInfo(directory.Length == 0 ? root : MaterializedTree.Physical(root, directory)).EnumerateFileSystemInfos())
        {
            string path = directory.Length == 0 ? item.Name : $"{directory}/{item.Name}";
            bool isGitEntry = MetadataPaths.IsGitEntry(item);
            if (isGitEntry)
            {
                _ = metadata.AddRepository(item.FullName);
            }

            bool isDirectory = item is DirectoryInfo && item.LinkTarget is null;
            if (metadata.IsNotaro(path) || (!includeGitMetadata && (isGitEntry || metadata.IsGitDirectory(path))) || ignore.IsIgnored(path, isDirectory))
            {
                continue;
            }

            if (isDirectory)
            {
                foreach (string nested in Walk(path, metadata, cancellationToken))
                {
                    yield return nested;
                }
            }
            else
            {
                yield return path;
            }
        }
    }
}