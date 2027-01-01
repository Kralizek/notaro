using System.Security.Cryptography;
using System.Text;

using Notaro.Json;

namespace Notaro.Inputs;

/// <summary>One path of a source snapshot. Its canonical form is a published contract, see docs/design/input-providers.md.</summary>
internal abstract record SnapshotEntry(string Path)
{
    public abstract string ToCanonicalJson();
}

internal sealed record FileEntry(string Path, bool Executable, string Digest) : SnapshotEntry(Path)
{
    public override string ToCanonicalJson()
        => $"{{\"digest\":\"{Digest}\",\"executable\":{(Executable ? "true" : "false")},\"path\":{CanonicalJson.Quote(Path)},\"type\":\"file\"}}";
}

/// <param name="Target">The exact link text. What it points to is a separate entry.</param>
internal sealed record LinkEntry(string Path, string Target) : SnapshotEntry(Path)
{
    public override string ToCanonicalJson() => $"{{\"path\":{CanonicalJson.Quote(Path)},\"target\":{CanonicalJson.Quote(Target)},\"type\":\"symlink\"}}";
}

/// <summary>A listed path without a file, normally because a sparse checkout left it out. A deleted file has no entry.</summary>
internal sealed record AbsentEntry(string Path) : SnapshotEntry(Path)
{
    public override string ToCanonicalJson() => $"{{\"path\":{CanonicalJson.Quote(Path)},\"type\":\"absent\"}}";
}

internal static class Snapshot
{
    /// <summary>SHA-256 of the canonical JSON array of all entries, sorted by path in UTF-16 code unit order.</summary>
    public static string Digest(IReadOnlyCollection<SnapshotEntry> entries)
    {
        RejectCollisions(entries);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        string separator = "[";
        foreach (SnapshotEntry entry in entries.OrderBy(static e => e.Path, StringComparer.Ordinal))
        {
            hash.AppendData(Encoding.UTF8.GetBytes(separator + entry.ToCanonicalJson()));
            separator = ",";
        }

        hash.AppendData(Encoding.UTF8.GetBytes(separator == "[" ? "[]" : "]"));
        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }

    // Such paths are one file on some supported systems, so no snapshot could describe them everywhere.
    private static void RejectCollisions(IReadOnlyCollection<SnapshotEntry> entries)
    {
        var seen = new Dictionary<string, string>(entries.Count, StringComparer.OrdinalIgnoreCase);
        foreach (SnapshotEntry entry in entries)
        {
            string key = PathCollision.Key(entry.Path);
            if (!seen.TryAdd(key, entry.Path))
            {
                throw Unsupported(entry.Path, $"it differs from '{seen[key]}' only in case or Unicode normalization");
            }
        }
    }

    public static NotaroException Unsupported(string path, string reason) => new(DiagnosticCodes.InputUnsupported, $"'{path}' cannot be fingerprinted: {reason}.");
}