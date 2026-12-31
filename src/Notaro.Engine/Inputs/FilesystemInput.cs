using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

using Notaro.Json;

namespace Notaro.Inputs;

/// <summary>All files below the workspace root, except explicit exclusions. Empty directories do not count.</summary>
/// <param name="exclude">Root-relative patterns with <c>*</c>, <c>?</c> and <c>**</c>. A match also excludes everything below it.</param>
internal sealed class FilesystemInput(string root, ImmutableArray<string> exclude) : IInputProvider
{
    private readonly Regex[] _exclude = [.. exclude.Select(ToRegex)];

    public async Task<FingerprintContribution> GetContributionAsync(Validation validation, ValidationContext context, CancellationToken cancellationToken)
    {
        var entries = new ConcurrentBag<SnapshotEntry>();
        try
        {
            await Parallel.ForEachAsync(Walk("", cancellationToken), cancellationToken, (path, _) =>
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

    private IEnumerable<string> Walk(string directory, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        foreach (FileSystemInfo item in new DirectoryInfo(directory.Length == 0 ? root : MaterializedTree.Physical(root, directory)).EnumerateFileSystemInfos())
        {
            string path = directory.Length == 0 ? item.Name : $"{directory}/{item.Name}";
            if (_exclude.Any(pattern => pattern.IsMatch(path)))
            {
                continue;
            }

            if (item is DirectoryInfo && item.LinkTarget is null)
            {
                foreach (string nested in Walk(path, cancellationToken))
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

    private static Regex ToRegex(string pattern)
    {
        string normalized = pattern.TrimEnd('/');
        if (normalized.Length == 0 || normalized[0] == '/' || normalized.Split('/').Any(static s => s is "" or "." or ".."))
        {
            throw new NotaroException(DiagnosticCodes.ConfigurationInvalid, $"The exclusion '{pattern}' must be a normalized path relative to the workspace root.");
        }

        var regex = new StringBuilder("^");
        string[] segments = normalized.Split('/');
        for (int i = 0; i < segments.Length; i++)
        {
            bool last = i == segments.Length - 1;
            regex.Append(segments[i] == "**" ? last ? ".+" : "(?:[^/]+/)*"
                : Regex.Escape(segments[i]).Replace("\\*", "[^/]*", StringComparison.Ordinal).Replace("\\?", "[^/]", StringComparison.Ordinal) + (last ? "" : "/"));
        }

        return new Regex(regex.Append('$').ToString(), RegexOptions.CultureInvariant);
    }
}