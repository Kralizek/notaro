using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

using Notaro.Configuration;
using Notaro.Json;
using Notaro.Processes;

namespace Notaro.Storage;

/// <summary>Problems that did not prevent a synchronization but that its user must know about.</summary>
internal interface ISynchronizationWarnings
{
    IReadOnlyCollection<string> Warnings { get; }
}

/// <summary>
/// Local envelopes in the Git common directory, shared by all worktrees. Git is only a transport: nothing but
/// <see cref="RefreshAsync"/> and <see cref="PublishAsync"/> uses the network, and no source ref, index or file is touched.
/// See docs/design/git-synchronization.md.
/// </summary>
internal sealed class GitStore : LocalStore, IValidationStoreSynchronization, ISynchronizationWarnings
{
    private const int MaximumAttempts = 10;
    private const string DescriptorPath = "notaro-store.json", RecordsPrefix = "records/";
    private static readonly byte[] s_descriptor = "{\"format\":\"notaro-store\",\"version\":1}\n"u8.ToArray();
    private readonly GitCli _git;
    private readonly string _remote;
    private readonly string _branch;
    private readonly string _refs;
    private readonly List<string> _warnings = [];
    private string? _usableGeneration;

    private GitStore(GitCli git, string directory, string id, string remote, string branch)
        : base(directory, "git:" + id) => (_git, _remote, _branch, _refs) = (git, remote, branch, $"refs/notaro/{id}/");

    /// <summary>The remote tip whose content is completely contained in the local store of one generation.</summary>
    private sealed record Accepted(string Commit, string Generation, string Ref);

    public IReadOnlyCollection<string> Warnings => _warnings;

    /// <summary>Lets tests interrupt a synchronization at a named point.</summary>
    internal Action<string>? Checkpoint { get; set; }

    public static async Task<GitStore> OpenAsync(string workspaceRoot, string remote, string branch, CancellationToken cancellationToken)
    {
        string repository = ConfigurationResolver.FindGitRoot(workspaceRoot)
            ?? throw new NotaroException(DiagnosticCodes.ConfigurationInvalid, $"The workspace root '{workspaceRoot}' is not inside a Git repository, which a 'kind: git' store requires.");
        var git = new GitCli(repository);
        if (remote.StartsWith('-') || (await git.TryRunAsync(["check-ref-format", $"refs/heads/{branch}"], cancellationToken).ConfigureAwait(false)).ExitCode != 0
            || (await git.TryRunAsync(["check-ref-format", $"refs/remotes/{remote}/x"], cancellationToken).ConfigureAwait(false)).ExitCode != 0)
        {
            throw new NotaroException(DiagnosticCodes.ConfigurationInvalid, "The remote or branch name of the store is not valid.");
        }

        // The remote's name, not its URL: changing the URL must not hide local invalidations.
        string id = CanonicalJson.Digest(new JsonObject
        {
            ["remote"] = remote,
            ["branch"] = branch,
            ["workspace"] = PortablePath.FromPhysical(repository, workspaceRoot).Value,
        });
        string common = (await git.RunAsync(["rev-parse", "--path-format=absolute", "--git-common-dir"], cancellationToken).ConfigureAwait(false)).OutputText.TrimEnd('\r', '\n');
        return new GitStore(git, Path.Combine(common, "notaro", id), id, remote, branch);
    }

    public Task<SynchronizationResult> RefreshAsync(CancellationToken cancellationToken) => SynchronizeAsync(async () =>
    {
        _ = await ImportAsync(cancellationToken).ConfigureAwait(false);
        return SynchronizationResult.Completed;
    }, cancellationToken);

    public Task<SynchronizationResult> PublishAsync(CancellationToken cancellationToken) => SynchronizeAsync(async () =>
    {
        await EnsureUsableAsync(cancellationToken).ConfigureAwait(false);
        for (int attempt = 1; ; attempt++)
        {
            (string? tip, IReadOnlyDictionary<string, string> remote) = await ImportAsync(cancellationToken).ConfigureAwait(false);
            string[] changed = [.. await ChangedAsync(remote, cancellationToken).ConfigureAwait(false)];
            if (changed.Length == 0)
            {
                return SynchronizationResult.Completed;
            }

            string commit = await CommitAsync(tip ?? await CreateGenesisAsync(cancellationToken).ConfigureAwait(false), changed, cancellationToken).ConfigureAwait(false);
            Checkpoint?.Invoke("committed");
            if (await PushAsync(commit, cancellationToken).ConfigureAwait(false))
            {
                Checkpoint?.Invoke("pushed");
                // The commit only contains local envelopes and the tip that was just imported.
                await AcceptAsync(commit, CancellationToken.None).ConfigureAwait(false);
                return SynchronizationResult.Completed;
            }

            if (attempt == MaximumAttempts)
            {
                throw new NotaroException(DiagnosticCodes.SyncContention, $"The store branch '{_branch}' changed during each of {MaximumAttempts} attempts to publish. The local evidence is safe; publish again.");
            }

            await Task.Delay(Random.Shared.Next(20, 100 * attempt), cancellationToken).ConfigureAwait(false);
        }
    }, cancellationToken);

    protected override async Task EnsureUsableAsync(CancellationToken cancellationToken)
    {
        string? generation = await ReadGenerationAsync(cancellationToken).ConfigureAwait(false);
        if (generation is not null && generation == _usableGeneration)
        {
            return;
        }

        if (await ReadAcceptedAsync(cancellationToken).ConfigureAwait(false) is { } accepted && accepted.Generation != generation)
        {
            throw new NotaroException(DiagnosticCodes.StoreRecoveryRequired,
                "The local evidence store was lost or replaced after it had been synchronized. Run 'notaro refresh' to import the shared evidence again. Local evidence that was never published cannot be restored.");
        }

        _usableGeneration = generation;
    }

    /// <summary>Joins the complete remote state into the local store, then advances the accepted tip.</summary>
    private async Task<(string? Tip, IReadOnlyDictionary<string, string> Records)> ImportAsync(CancellationToken cancellationToken)
    {
        Accepted? accepted = await ReadAcceptedAsync(cancellationToken).ConfigureAwait(false);
        string? previous = await ReadGenerationAsync(cancellationToken).ConfigureAwait(false);
        string? tip = await FetchAsync(accepted, cancellationToken).ConfigureAwait(false);
        if (tip is null)
        {
            return (null, new Dictionary<string, string>());
        }

        IReadOnlyDictionary<string, string> records = await ReadTreeAsync(tip, cancellationToken).ConfigureAwait(false);
        if (accepted is not null && accepted.Commit != tip)
        {
            await VerifyAppendOnlyAsync(accepted.Commit, records, cancellationToken).ConfigureAwait(false);
        }

        // Everything is parsed before anything is written, so a damaged remote changes nothing.
        KeyValuePair<string, string>[] missing = [.. await DifferentAsync(records, cancellationToken).ConfigureAwait(false)];
        IReadOnlyList<StoreEnvelope> incoming = await ReadEnvelopesAsync(missing, cancellationToken).ConfigureAwait(false);
        _ = await EnsureGenerationAsync(cancellationToken).ConfigureAwait(false);
        int count = 0;
        await Parallel.ForEachAsync(incoming, cancellationToken, async (envelope, token) =>
        {
            _ = await UpdateAsync(envelope.Fingerprint, local => (StoreEnvelope.Join(local, envelope), true), token).ConfigureAwait(false);
            if (Interlocked.Increment(ref count) == 1)
            {
                Checkpoint?.Invoke("importing");
            }
        }).ConfigureAwait(false);
        Checkpoint?.Invoke("imported");
        await AcceptAsync(tip, cancellationToken).ConfigureAwait(false);
        if (accepted is not null && accepted.Generation != previous)
        {
            _warnings.Add("The local evidence store was lost and has been imported again. Unpublished local evidence, including invalidations, could not be restored. Run important validations with --force before relying on earlier evidence.");
        }

        return (tip, records);
    }

    /// <summary>Returns the validated remote tip, or null when the branch has never existed.</summary>
    private async Task<string?> FetchAsync(Accepted? accepted, CancellationToken cancellationToken)
    {
        if ((await _git.TryRunAsync(["remote", "get-url", _remote], cancellationToken).ConfigureAwait(false)).ExitCode != 0)
        {
            throw new NotaroException(DiagnosticCodes.SyncNoRemote, $"The Git remote '{_remote}' is not configured. Add it or set 'store.settings.remote'. Local evidence works without it.");
        }

        string name = "refs/heads/" + _branch;
        string[] parents = [.. Enumerable.Range(1, _branch.Count(static c => c == '/')).Select(n => "refs/heads/" + string.Join('/', _branch.Split('/')[..n]))];
        ProcessResult listing = await _git.TryRunAsync(["ls-remote", "--refs", _remote, name, name + "/*", .. parents], cancellationToken).ConfigureAwait(false);
        if (listing.ExitCode != 0)
        {
            throw Unavailable(listing);
        }

        Dictionary<string, string> heads = listing.OutputText.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(static l => l.TrimEnd('\r').Split('\t')).ToDictionary(static f => f[1], static f => f[0]);
        if (heads.Keys.FirstOrDefault(h => parents.Contains(h) || h.StartsWith(name + "/", StringComparison.Ordinal)) is { } collision)
        {
            throw new NotaroException(DiagnosticCodes.SyncBranchCollision, $"The store branch '{_branch}' cannot exist next to the remote branch '{collision["refs/heads/".Length..]}'. Choose another branch with 'store.settings.branch'.");
        }

        if (!heads.TryGetValue(name, out string? tip))
        {
            return accepted is null ? null
                : throw new NotaroException(DiagnosticCodes.SyncHistoryRewritten, $"The remote store branch '{_branch}' was deleted after it had been used. Restore it at {accepted.Commit}; Notaro never recreates or replaces shared history.");
        }

        if (tip != accepted?.Commit)
        {
            // Only a source checkout that is already shallow gets a shallow store: a shallow boundary would change how
            // other tools see a complete repository.
            bool shallow = accepted is null && (await _git.RunAsync(["rev-parse", "--is-shallow-repository"], cancellationToken).ConfigureAwait(false)).OutputText.Trim() == "true";
            ProcessResult fetch = await _git.TryRunAsync(
            [
                "fetch", "--quiet", "--no-tags", "--no-write-fetch-head", "--no-recurse-submodules", "--no-auto-maintenance", "--refmap=",
                .. shallow ? (string[])["--depth=1"] : [], _remote, $"+{name}:{_refs}incoming",
            ], cancellationToken).ConfigureAwait(false);
            if (fetch.ExitCode != 0)
            {
                throw Unavailable(fetch);
            }

            // It may have advanced since it was listed.
            tip = (await _git.RunAsync(["rev-parse", "--verify", _refs + "incoming^{commit}"], cancellationToken).ConfigureAwait(false)).OutputText.Trim();
        }

        return accepted is null || tip == accepted.Commit || await IsAncestorAsync(accepted.Commit, tip, cancellationToken).ConfigureAwait(false) ? tip
            : throw new NotaroException(DiagnosticCodes.SyncHistoryRewritten, $"The remote store branch '{_branch}' no longer contains the accepted commit {accepted.Commit}. Its history was rewritten or the remote was replaced. Nothing was imported.");

        NotaroException Unavailable(ProcessResult result) => new(DiagnosticCodes.SyncRemoteUnavailable, $"The remote '{_remote}' cannot be read: {GitCli.Describe(result)}");
    }

    private async Task<bool> IsAncestorAsync(string ancestor, string commit, CancellationToken cancellationToken)
    {
        ProcessResult result = await _git.TryRunAsync(["merge-base", "--is-ancestor", ancestor, commit], cancellationToken).ConfigureAwait(false);
        return result.ExitCode is 0 or 1 ? result.ExitCode == 0 : throw new NotaroException(DiagnosticCodes.GitFailed, $"The store history cannot be checked: {GitCli.Describe(result)}");
    }

    /// <summary>Maps each fingerprint of a commit to its blob. Rejects every layout that this version does not write.</summary>
    private async Task<IReadOnlyDictionary<string, string>> ReadTreeAsync(string commit, CancellationToken cancellationToken)
    {
        var records = new Dictionary<string, string>(StringComparer.Ordinal);
        string? descriptor = null;
        foreach (string line in (await _git.RunAsync(["ls-tree", "-r", "-z", "--full-tree", commit], cancellationToken).ConfigureAwait(false)).OutputText.Split('\0', StringSplitOptions.RemoveEmptyEntries))
        {
            string[] fields = line.Split([' ', '\t'], 4);
            string path = fields[3], name = Path.GetFileNameWithoutExtension(path);
            if (path == DescriptorPath)
            {
                descriptor = fields[2];
            }
            else if (fields[0] == "100644" && name.Length == 64 && !name.AsSpan().ContainsAnyExcept("0123456789abcdef") && path == RemotePath(name))
            {
                records.Add(name, fields[2]);
            }
            else
            {
                throw Corrupt($"it contains the unexpected path '{path}'");
            }
        }

        if (descriptor is null)
        {
            throw Corrupt("it has no store descriptor, so it may not be a Notaro store");
        }

        try
        {
            var json = CanonicalJson.Parse((await ReadBlobsAsync([descriptor], cancellationToken).ConfigureAwait(false))[0]);
            if (json.RequiredString("format", DiagnosticCodes.SyncRemoteCorrupt) != "notaro-store")
            {
                throw Corrupt("its descriptor names another format");
            }

            json.RequireVersion(1, DiagnosticCodes.SyncRemoteCorrupt);
        }
        catch (NotaroException e) when (e.Code == DiagnosticCodes.InvalidJson)
        {
            throw Corrupt("its descriptor is damaged");
        }

        return records;
    }

    /// <summary>A valid successor keeps every key and every event, even when its commits are a fast-forward.</summary>
    private async Task VerifyAppendOnlyAsync(string accepted, IReadOnlyDictionary<string, string> records, CancellationToken cancellationToken)
    {
        IReadOnlyDictionary<string, string> before = await ReadTreeAsync(accepted, cancellationToken).ConfigureAwait(false);
        if (before.Keys.FirstOrDefault(key => !records.ContainsKey(key)) is { } vanished)
        {
            throw Corrupt($"the envelope of {vanished} has disappeared");
        }

        KeyValuePair<string, string>[] changed = [.. before.Where(r => records[r.Key] != r.Value)];
        IReadOnlyList<StoreEnvelope> old = await ReadEnvelopesAsync(changed, cancellationToken).ConfigureAwait(false);
        IReadOnlyList<StoreEnvelope> now = await ReadEnvelopesAsync([.. changed.Select(r => KeyValuePair.Create(r.Key, records[r.Key]))], cancellationToken).ConfigureAwait(false);
        for (int i = 0; i < old.Count; i++)
        {
            if (old[i].Events.Any(e => !now[i].Events.TryGetValue(e.Key, out StoreEvent? kept) || kept != e.Value))
            {
                throw Corrupt($"permanent events of {old[i].Fingerprint} have disappeared");
            }
        }
    }

    private async Task<IReadOnlyList<StoreEnvelope>> ReadEnvelopesAsync(IReadOnlyList<KeyValuePair<string, string>> records, CancellationToken cancellationToken)
    {
        IReadOnlyList<byte[]> blobs = await ReadBlobsAsync([.. records.Select(static r => r.Value)], cancellationToken).ConfigureAwait(false);
        try
        {
            return [.. records.Select((r, i) => EnvelopeJson.Read(blobs[i], new ValidationFingerprint(r.Key)))];
        }
        catch (NotaroException e)
        {
            throw Corrupt(e.Message);
        }
    }

    private async Task<IReadOnlyList<byte[]>> ReadBlobsAsync(IReadOnlyCollection<string> ids, CancellationToken cancellationToken)
    {
        if (ids.Count == 0)
        {
            return [];
        }

        byte[] output = (await _git.RunAsync(["cat-file", "--batch"], cancellationToken, Encoding.ASCII.GetBytes(string.Concat(ids.Select(static id => id + "\n")))).ConfigureAwait(false)).Output;
        var blobs = new List<byte[]>(ids.Count);
        for (int position = 0; blobs.Count < ids.Count;)
        {
            int end = position + output.AsSpan(position).IndexOf((byte)'\n');
            string[] header = Encoding.ASCII.GetString(output, position, end - position).Split(' ');
            if (header.Length != 3 || header[1] != "blob")
            {
                throw Corrupt("an object is missing");
            }

            int size = int.Parse(header[2], CultureInfo.InvariantCulture);
            blobs.Add(output[(end + 1)..(end + 1 + size)]);
            position = end + 2 + size;
        }

        return blobs;
    }

    /// <summary>Remote records that the local store does not hold byte for byte, including locally deleted ones.</summary>
    private async Task<IEnumerable<KeyValuePair<string, string>>> DifferentAsync(IReadOnlyDictionary<string, string> records, CancellationToken cancellationToken)
    {
        var different = new ConcurrentBag<KeyValuePair<string, string>>();
        await Parallel.ForEachAsync(records, cancellationToken, async (record, token) =>
        {
            if (await BlobIdAsync(new ValidationFingerprint(record.Key), record.Value.Length, token).ConfigureAwait(false) != record.Value)
            {
                different.Add(record);
            }
        }).ConfigureAwait(false);
        return different;
    }

    private async Task<IEnumerable<string>> ChangedAsync(IReadOnlyDictionary<string, string> remote, CancellationToken cancellationToken)
    {
        var changed = new ConcurrentBag<string>();
        int length = remote.Values.FirstOrDefault()?.Length ?? 40;
        await Parallel.ForEachAsync(Enumerate(), cancellationToken, async (key, token) =>
        {
            if (!remote.TryGetValue(key.Value, out string? id) || await BlobIdAsync(key, length, token).ConfigureAwait(false) != id)
            {
                // Never publish a file that this version could not read back.
                _ = await ReadAsync(key, token).ConfigureAwait(false);
                changed.Add(key.Value);
            }
        }).ConfigureAwait(false);
        return changed.Order(StringComparer.Ordinal);
    }

    private async Task<string?> BlobIdAsync(ValidationFingerprint key, int length, CancellationToken cancellationToken)
    {
        if (await DurableFile.ReadAsync(PathOf(key), cancellationToken).ConfigureAwait(false) is not { } content)
        {
            return null;
        }

        byte[] data = [.. Encoding.ASCII.GetBytes(string.Create(CultureInfo.InvariantCulture, $"blob {content.Length}\0")), .. content];
#pragma warning disable CA5350 // Git's object format decides, this is not a security boundary.
        return Convert.ToHexStringLower(length == 64 ? SHA256.HashData(data) : SHA1.HashData(data));
#pragma warning restore CA5350
    }

    /// <summary>The same commit in every clone, so independent first publications share their history.</summary>
    private async Task<string> CreateGenesisAsync(CancellationToken cancellationToken)
    {
        string blob = await OutputAsync(["hash-object", "-w", "--stdin"], s_descriptor).ConfigureAwait(false);
        string tree = await OutputAsync(["mktree"], Encoding.ASCII.GetBytes($"100644 blob {blob}\t{DescriptorPath}\n")).ConfigureAwait(false);
        return (await _git.RunAsync(["commit-tree", tree, "-m", "Initialize Notaro store"], cancellationToken, default, Identity("2026-01-01T00:00:00Z")).ConfigureAwait(false)).OutputText.Trim();

        async Task<string> OutputAsync(string[] arguments, byte[] input) => (await _git.RunAsync(arguments, cancellationToken, input).ConfigureAwait(false)).OutputText.Trim();
    }

    private async Task<string> CommitAsync(string parent, string[] keys, CancellationToken cancellationToken)
    {
        string[] blobs = await WriteBlobsAsync(keys, cancellationToken).ConfigureAwait(false);

        // A private index: the user's index, worktree and HEAD are never involved.
        // Its name is unique, because a publication that was killed may have left Git's lock on its own.
        foreach (string stale in Directory.EnumerateFiles(Location, "publish-*"))
        {
            File.Delete(stale);
        }

        string index = Path.Combine(Location, $"publish-{NewId()}.index");
        var environment = new Dictionary<string, string>(Identity(null)) { ["GIT_INDEX_FILE"] = index };
        try
        {
            _ = await _git.RunAsync(["read-tree", parent], cancellationToken, default, environment).ConfigureAwait(false);
            string entries = string.Concat(keys.Zip(blobs, static (key, blob) => $"100644 {blob}\t{RemotePath(key)}\n"));
            _ = await _git.RunAsync(["update-index", "--index-info"], cancellationToken, Encoding.ASCII.GetBytes(entries), environment).ConfigureAwait(false);
            string tree = (await _git.RunAsync(["write-tree"], cancellationToken, default, environment).ConfigureAwait(false)).OutputText.Trim();
            return (await _git.RunAsync(["commit-tree", tree, "-p", parent, "-m", "Update validation evidence"], cancellationToken, default, environment).ConfigureAwait(false)).OutputText.Trim();
        }
        finally
        {
            File.Delete(index);
        }
    }

    /// <summary>
    /// Adds the envelopes to the object database. Git flushes many objects as one pack and writes a few as single files. One
    /// file for each of thousands of envelopes is slow, above all on Windows.
    /// </summary>
    private async Task<string[]> WriteBlobsAsync(string[] keys, CancellationToken cancellationToken)
    {
        using var input = new MemoryStream();
        input.Write("feature done\n"u8);
        foreach (string key in keys)
        {
            // Each file is replaced atomically, so whatever version is read here is complete and at least as new as the scan.
            byte[] content = await DurableFile.ReadAsync(PathOf(new ValidationFingerprint(key)), cancellationToken).ConfigureAwait(false)
                ?? throw new NotaroException(DiagnosticCodes.StoreUnavailable, $"The envelope of {key} disappeared from the local store while it was being published.");
            input.Write(Encoding.ASCII.GetBytes(string.Create(CultureInfo.InvariantCulture, $"blob\nmark :1\ndata {content.Length}\n")));
            input.Write(content);
            input.Write("\nget-mark :1\n"u8);
        }

        input.Write("done\n"u8);
        return (await _git.RunAsync(["fast-import", "--quiet"], cancellationToken, input.GetBuffer().AsMemory(0, (int)input.Length)).ConfigureAwait(false))
            .OutputText.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }

    /// <summary>False when another publisher was faster. Never forced, and without the user's pre-push hook.</summary>
    private async Task<bool> PushAsync(string commit, CancellationToken cancellationToken)
    {
        ProcessResult result = await _git.TryRunAsync(["-c", "push.gpgSign=false", "-c", "push.followTags=false", "push", "--porcelain", "--no-verify", "--recurse-submodules=no", _remote, $"{commit}:refs/heads/{_branch}"], cancellationToken).ConfigureAwait(false);
        if (result.ExitCode == 0)
        {
            return true;
        }

        string output = result.OutputText + result.Error;
        string[] races = ["fetch first", "non-fast-forward", "cannot lock ref", "incorrect old value", "failed to update ref", "reference already exists"];
        return races.Any(r => output.Contains(r, StringComparison.OrdinalIgnoreCase)) ? false
            : throw new NotaroException(DiagnosticCodes.SyncPushRejected, $"The remote '{_remote}' rejected the evidence. The local evidence is safe. Check the credentials and the rules for branch '{_branch}': it needs direct, unsigned, non-forced pushes. {GitCli.Describe(result)}");
    }

    private async Task<Accepted?> ReadAcceptedAsync(CancellationToken cancellationToken)
    {
        string prefix = _refs + "accepted/";
        string[] lines = (await _git.RunAsync(["for-each-ref", "--format=%(objectname) %(refname)", prefix], cancellationToken).ConfigureAwait(false))
            .OutputText.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return lines switch
        {
            [] => null,
            [var line] => new Accepted(line.Split(' ')[0], line.Split(' ')[1][prefix.Length..], line.Split(' ')[1]),
            _ => throw new NotaroException(DiagnosticCodes.StoreCorrupt, $"There is more than one accepted store tip below '{prefix}'."),
        };
    }

    /// <summary>The generation is part of the ref name, so commit and generation always change together.</summary>
    private async Task AcceptAsync(string commit, CancellationToken cancellationToken)
    {
        Accepted? before = await ReadAcceptedAsync(cancellationToken).ConfigureAwait(false);
        string generation = await EnsureGenerationAsync(cancellationToken).ConfigureAwait(false);
        string name = $"{_refs}accepted/{generation}";
        var commands = new StringBuilder("start\n");
        if (before is not null && before.Ref != name)
        {
            commands.Append(CultureInfo.InvariantCulture, $"delete {before.Ref} {before.Commit}\n");
        }

        if (before is not { Commit: var current } || current != commit || before.Ref != name)
        {
            commands.Append(CultureInfo.InvariantCulture, $"update {name} {commit}{(before?.Ref == name ? " " + before.Commit : "")}\n");
            _ = await _git.RunAsync(["update-ref", "--stdin"], cancellationToken, Encoding.ASCII.GetBytes(commands.Append("prepare\ncommit\n").ToString())).ConfigureAwait(false);
        }

        _usableGeneration = generation;
    }

    private Task<SynchronizationResult> SynchronizeAsync(Func<Task<SynchronizationResult>> action, CancellationToken cancellationToken) => GuardAsync(async () =>
    {
        DurableFile.CreateDirectory(Location);
        // One synchronization at a time per store. Local reads and writes are not blocked.
        using IDisposable turn = await DurableFile.LockAsync(Path.Combine(Location, "sync.lock"), cancellationToken).ConfigureAwait(false);
        try
        {
            return await action().ConfigureAwait(false);
        }
        finally
        {
            // Also after a refused or cancelled one: it would keep the objects of the refused history alive.
            _ = await _git.TryRunAsync(["update-ref", "-d", _refs + "incoming"], CancellationToken.None).ConfigureAwait(false);
        }
    });

    private static string RemotePath(string key) => $"{RecordsPrefix}{key[..2]}/{key}.json";

    private static Dictionary<string, string> Identity(string? date)
    {
        var identity = new Dictionary<string, string>();
        foreach (string role in (string[])["AUTHOR", "COMMITTER"])
        {
            identity[$"GIT_{role}_NAME"] = "Notaro";
            identity[$"GIT_{role}_EMAIL"] = "notaro@notaro.invalid";
            identity[$"GIT_{role}_DATE"] = date ?? DateTimeOffset.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
        }

        return identity;
    }

    private NotaroException Corrupt(string reason) => new(DiagnosticCodes.SyncRemoteCorrupt, $"The remote store branch '{_branch}' is not usable: {reason}. Nothing was imported.");
}