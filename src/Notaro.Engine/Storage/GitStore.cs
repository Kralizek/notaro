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
    public const string DefaultRemote = "origin", DefaultBranch = "notaro/store";
    private const int MaximumAttempts = 10;
    private const string Name = "Notaro", Email = "notaro@notaro.invalid";
    private const string DescriptorPath = "notaro-store.json", RecordsPrefix = "records/";
    private static readonly byte[] s_descriptor = "{\"format\":\"notaro-store\",\"version\":1}\n"u8.ToArray();
    private readonly GitCli _git;
    private readonly string _remote;
    private readonly string _branch;
    private readonly string _refs;
    private readonly List<string> _warnings = [];
    private string? _usableGeneration;

    // Refs that only live during one synchronization. They keep fetched and new objects from being collected.
    private readonly string _incoming, _outgoing;
    private bool _temporaryRefs;

    private GitStore(GitCli git, string directory, string id, string remote, string branch)
        : base(directory, "git:" + id) => (_git, _remote, _branch, _refs, _incoming, _outgoing) = (git, remote, branch, $"refs/notaro/{id}/", $"refs/notaro/{id}/incoming", $"refs/notaro/{id}/outgoing");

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
        if (remote.StartsWith('-') || !await IsRefAsync(branch, DefaultBranch, "refs/heads/{0}").ConfigureAwait(false) || !await IsRefAsync(remote, DefaultRemote, "refs/remotes/{0}/x").ConfigureAwait(false))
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
        string common = FindOrdinaryDirectory(repository)
            ?? (await git.RunAsync(["rev-parse", "--path-format=absolute", "--git-common-dir"], cancellationToken).ConfigureAwait(false)).OutputText.TrimEnd('\r', '\n');
        return new GitStore(git, Path.Combine(common, "notaro", id), id, remote, branch);

        // The default names are valid. Every Git process that is not started makes each run faster, above all on Windows.
        async Task<bool> IsRefAsync(string name, string known, string format) => name == known
            || (await git.TryRunAsync(["check-ref-format", string.Format(CultureInfo.InvariantCulture, format, name)], cancellationToken).ConfigureAwait(false)).ExitCode == 0;
    }

    /// <summary>
    /// The Git directory of a repository that is neither a linked worktree nor otherwise special, where it is also the common
    /// directory (gitrepository-layout). Null when only Git can tell.
    /// </summary>
    private static string? FindOrdinaryDirectory(string repository)
    {
        var git = new DirectoryInfo(Path.Combine(repository, ".git"));
        return git.Exists && git.LinkTarget is null && File.Exists(Path.Combine(git.FullName, "HEAD")) && !File.Exists(Path.Combine(git.FullName, "commondir"))
            && Directory.Exists(Path.Combine(git.FullName, "objects")) && Directory.Exists(Path.Combine(git.FullName, "refs")) ? git.FullName : null;
    }

    public Task<SynchronizationResult> RefreshAsync(CancellationToken cancellationToken) => SynchronizeAsync(async () =>
    {
        _ = await ImportAsync(await ReadAcceptedAsync(cancellationToken).ConfigureAwait(false), cancellationToken).ConfigureAwait(false);
        return SynchronizationResult.Completed;
    }, cancellationToken);

    public Task<SynchronizationResult> PublishAsync(CancellationToken cancellationToken) => SynchronizeAsync(async () =>
    {
        Accepted? accepted = await ReadAcceptedAsync(cancellationToken).ConfigureAwait(false);
        EnsureUsable(accepted, await ReadGenerationAsync(cancellationToken).ConfigureAwait(false));
        for (int attempt = 1; ; attempt++)
        {
            (accepted, IReadOnlyDictionary<string, string> remote, IReadOnlySet<string> joined) = await ImportAsync(accepted, cancellationToken).ConfigureAwait(false);
            string[] changed = [.. await ChangedAsync(remote, joined, cancellationToken).ConfigureAwait(false)];
            if (changed.Length == 0)
            {
                return SynchronizationResult.Completed;
            }

            string commit = await CommitAsync(accepted?.Commit ?? await CreateGenesisAsync(cancellationToken).ConfigureAwait(false), changed, cancellationToken).ConfigureAwait(false);
            Checkpoint?.Invoke("committed");
            if (await PushAsync(commit, cancellationToken).ConfigureAwait(false))
            {
                Checkpoint?.Invoke("pushed");
                // The commit only contains local envelopes and the tip that was just imported.
                _ = await AcceptAsync(accepted, commit, CancellationToken.None).ConfigureAwait(false);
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

        EnsureUsable(await ReadAcceptedAsync(cancellationToken).ConfigureAwait(false), generation);
    }

    private void EnsureUsable(Accepted? accepted, string? generation)
    {
        if (accepted is not null && accepted.Generation != generation)
        {
            throw new NotaroException(DiagnosticCodes.StoreRecoveryRequired,
                "The local evidence store was lost or replaced after it had been synchronized. Run 'notaro refresh' to import the shared evidence again. Local evidence that was never published cannot be restored.");
        }

        _usableGeneration = generation;
    }

    /// <summary>Joins the complete remote state into the local store, then advances the accepted tip.</summary>
    /// <param name="accepted">As read during this synchronization. Nobody else changes it meanwhile.</param>
    /// <returns>The new accepted tip, its records, and the keys of those that the local store did not hold byte for byte.</returns>
    private async Task<(Accepted? Accepted, IReadOnlyDictionary<string, string> Records, IReadOnlySet<string> Joined)> ImportAsync(Accepted? accepted, CancellationToken cancellationToken)
    {
        string? previous = await ReadGenerationAsync(cancellationToken).ConfigureAwait(false);

        // The accepted tree is needed in any case: as the content of an unchanged remote, or to compare a new one with it.
        Task<ProcessResult> tree = accepted is null ? Task.FromResult(new ProcessResult(0, [], "")) : ListTreeAsync(accepted.Commit, cancellationToken);
        string? tip;
        try
        {
            tip = await FetchAsync(accepted, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            await ((Task)tree).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }

        if (tip is null)
        {
            return (null, new Dictionary<string, string>(), new HashSet<string>());
        }

        IReadOnlyDictionary<string, string>? before = accepted is null ? null : await ReadTreeAsync(await tree.ConfigureAwait(false), cancellationToken).ConfigureAwait(false);
        IReadOnlyDictionary<string, string> records = before is not null && accepted!.Commit == tip ? before
            : await ReadTreeAsync(await ListTreeAsync(tip, cancellationToken).ConfigureAwait(false), cancellationToken).ConfigureAwait(false);
        if (before is not null && accepted!.Commit != tip)
        {
            await VerifyAppendOnlyAsync(before, records, cancellationToken).ConfigureAwait(false);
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
        Accepted advanced = await AcceptAsync(accepted, tip, cancellationToken).ConfigureAwait(false);
        if (accepted is not null && accepted.Generation != previous)
        {
            _warnings.Add("The local evidence store was lost and has been imported again. Unpublished local evidence, including invalidations, could not be restored. Run important validations with --force before relying on earlier evidence.");
        }

        return (advanced, records, missing.Select(static r => r.Key).ToHashSet(StringComparer.Ordinal));
    }

    /// <summary>Returns the validated remote tip, or null when the branch has never existed.</summary>
    private async Task<string?> FetchAsync(Accepted? accepted, CancellationToken cancellationToken)
    {
        string name = "refs/heads/" + _branch;
        string[] parents = [.. Enumerable.Range(1, _branch.Count(static c => c == '/')).Select(n => "refs/heads/" + string.Join('/', _branch.Split('/')[..n]))];
        ProcessResult[] results = await Task.WhenAll(
            _git.TryRunAsync(["remote", "get-url", _remote], cancellationToken),
            _git.TryRunAsync(["ls-remote", "--refs", _remote, name, name + "/*", .. parents], cancellationToken)).ConfigureAwait(false);
        if (results[0].ExitCode != 0)
        {
            throw new NotaroException(DiagnosticCodes.SyncNoRemote, $"The Git remote '{_remote}' is not configured. Add it or set 'store.settings.remote'. Local evidence works without it.");
        }

        ProcessResult listing = results[1];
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
            _temporaryRefs = true;
            ProcessResult fetch = await _git.TryRunAsync(
            [
                "fetch", "--quiet", "--no-tags", "--no-write-fetch-head", "--no-recurse-submodules", "--no-auto-maintenance", "--refmap=",
                .. shallow ? (string[])["--depth=1"] : [], _remote, $"+{name}:{_incoming}",
            ], cancellationToken).ConfigureAwait(false);
            if (fetch.ExitCode != 0)
            {
                throw Unavailable(fetch);
            }

            // It may have advanced since it was listed.
            tip = (await _git.RunAsync(["rev-parse", "--verify", _incoming + "^{commit}"], cancellationToken).ConfigureAwait(false)).OutputText.Trim();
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

    private Task<ProcessResult> ListTreeAsync(string commit, CancellationToken cancellationToken) => _git.RunAsync(["ls-tree", "-r", "-z", "--full-tree", commit], cancellationToken);

    /// <summary>Maps each fingerprint of a commit to its blob. Rejects every layout that this version does not write.</summary>
    private async Task<IReadOnlyDictionary<string, string>> ReadTreeAsync(ProcessResult listing, CancellationToken cancellationToken)
    {
        var records = new Dictionary<string, string>(StringComparer.Ordinal);
        string? descriptor = null;
        foreach (string line in listing.OutputText.Split('\0', StringSplitOptions.RemoveEmptyEntries))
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

        if (descriptor == BlobId(s_descriptor, descriptor.Length))
        {
            return records;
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
    private async Task VerifyAppendOnlyAsync(IReadOnlyDictionary<string, string> before, IReadOnlyDictionary<string, string> records, CancellationToken cancellationToken)
    {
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

    /// <summary>
    /// Local records that the remote does not hold byte for byte. The import has already compared all but the joined ones. What
    /// changed since then waits for the next publication.
    /// </summary>
    private async Task<IEnumerable<string>> ChangedAsync(IReadOnlyDictionary<string, string> remote, IReadOnlySet<string> joined, CancellationToken cancellationToken)
    {
        var changed = new ConcurrentBag<string>();
        int length = remote.Values.FirstOrDefault()?.Length ?? 40;
        await Parallel.ForEachAsync(Enumerate(), cancellationToken, async (key, token) =>
        {
            if (!remote.TryGetValue(key.Value, out string? id) || (joined.Contains(key.Value) && await BlobIdAsync(key, length, token).ConfigureAwait(false) != id))
            {
                // Never publish a file that this version could not read back.
                _ = await ReadAsync(key, token).ConfigureAwait(false);
                changed.Add(key.Value);
            }
        }).ConfigureAwait(false);
        return changed.Order(StringComparer.Ordinal);
    }

    private async Task<string?> BlobIdAsync(ValidationFingerprint key, int length, CancellationToken cancellationToken)
        => await DurableFile.ReadAsync(PathOf(key), cancellationToken).ConfigureAwait(false) is { } content ? BlobId(content, length) : null;

    private static string BlobId(byte[] content, int length)
    {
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

    /// <summary>
    /// Writes the envelopes, trees and commit in one Git process, as one pack unless they are few. No index is involved, and
    /// neither are the worktree and HEAD of the user.
    /// </summary>
    private async Task<string> CommitAsync(string parent, string[] keys, CancellationToken cancellationToken)
    {
        const string Message = "Update validation evidence\n";
        using var input = new MemoryStream();
        Write($"feature done\ncommit {_outgoing}\nmark :1\ncommitter {Name} <{Email}> {DateTimeOffset.UtcNow.ToUnixTimeSeconds()} +0000\ndata {Message.Length}\n{Message}from {parent}\n");
        foreach (string key in keys)
        {
            // Each file is replaced atomically, so whatever version is read here is complete and at least as new as the scan.
            byte[] content = await DurableFile.ReadAsync(PathOf(new ValidationFingerprint(key)), cancellationToken).ConfigureAwait(false)
                ?? throw new NotaroException(DiagnosticCodes.StoreUnavailable, $"The envelope of {key} disappeared from the local store while it was being published.");
            Write($"M 100644 inline {RemotePath(key)}\ndata {content.Length}\n");
            input.Write(content);
            Write($"\n");
        }

        Write($"\nget-mark :1\ndone\n");
        _temporaryRefs = true;
        return (await _git.RunAsync(["fast-import", "--quiet", "--force"], cancellationToken, input.GetBuffer().AsMemory(0, (int)input.Length)).ConfigureAwait(false)).OutputText.Trim();

        void Write(FormattableString text) => input.Write(Encoding.ASCII.GetBytes(text.ToString(CultureInfo.InvariantCulture)));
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
        string[] lines = (await _git.RunAsync(["for-each-ref", "--format=%(objectname) %(refname)", _refs], cancellationToken).ConfigureAwait(false))
            .OutputText.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        string[] accepted = [.. lines.Where(l => l.Split(' ')[1].StartsWith(prefix, StringComparison.Ordinal))];
        // A synchronization that was killed left the others.
        _temporaryRefs |= accepted.Length != lines.Length;
        return accepted switch
        {
            [] => null,
            [var line] => new Accepted(line.Split(' ')[0], line.Split(' ')[1][prefix.Length..], line.Split(' ')[1]),
            _ => throw new NotaroException(DiagnosticCodes.StoreCorrupt, $"There is more than one accepted store tip below '{prefix}'."),
        };
    }

    /// <summary>The generation is part of the ref name, so commit and generation always change together.</summary>
    /// <param name="before">What was read during this synchronization. Git refuses the change if the ref has another value.</param>
    private async Task<Accepted> AcceptAsync(Accepted? before, string commit, CancellationToken cancellationToken)
    {
        string generation = await EnsureGenerationAsync(cancellationToken).ConfigureAwait(false);
        var after = new Accepted(commit, generation, $"{_refs}accepted/{generation}");
        if (after != before)
        {
            var commands = new StringBuilder("start\n");
            if (before is not null && before.Ref != after.Ref)
            {
                commands.Append(CultureInfo.InvariantCulture, $"delete {before.Ref} {before.Commit}\n");
            }

            commands.Append(CultureInfo.InvariantCulture, $"update {after.Ref} {commit}{(before?.Ref == after.Ref ? " " + before.Commit : "")}\n");
            _ = await _git.RunAsync(["update-ref", "--stdin"], cancellationToken, Encoding.ASCII.GetBytes(commands.Append("prepare\ncommit\n").ToString())).ConfigureAwait(false);
        }

        _usableGeneration = generation;
        return after;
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
            if (_temporaryRefs)
            {
                _ = await _git.TryRunAsync(["update-ref", "--stdin"], CancellationToken.None, Encoding.ASCII.GetBytes($"delete {_incoming}\ndelete {_outgoing}\n")).ConfigureAwait(false);
                _temporaryRefs = false;
            }
        }
    });

    private static string RemotePath(string key) => $"{RecordsPrefix}{key[..2]}/{key}.json";

    private static Dictionary<string, string> Identity(string date)
    {
        var identity = new Dictionary<string, string>();
        foreach (string role in (string[])["AUTHOR", "COMMITTER"])
        {
            identity[$"GIT_{role}_NAME"] = Name;
            identity[$"GIT_{role}_EMAIL"] = Email;
            identity[$"GIT_{role}_DATE"] = date;
        }

        return identity;
    }

    private NotaroException Corrupt(string reason) => new(DiagnosticCodes.SyncRemoteCorrupt, $"The remote store branch '{_branch}' is not usable: {reason}. Nothing was imported.");
}