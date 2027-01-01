using System.Diagnostics;
using System.Runtime.ExceptionServices;

using Notaro.Configuration;
using Notaro.Inputs;
using Notaro.Json;
using Notaro.Providers;
using Notaro.Storage;

namespace Notaro.Engine.IntegrationTests;

[Parallelizable(ParallelScope.All)]
[FixtureLifeCycle(LifeCycle.InstancePerTestCase)]
public sealed class GitStoreTests : IDisposable
{
    private const string Branch = "notaro/store";
    private readonly GitSandbox _sandbox = new();

    public void Dispose() => _sandbox.Dispose();

    [Test]
    public async Task Without_a_remote_evidence_is_local_and_synchronization_fails()
    {
        string repository = _sandbox.CreateRepository("alone");
        GitStore store = await Open(repository);

        await Put(store, Key(1));
        Assert.That(await Holds(store, Key(1)), Is.True);
        Assert.That(async () => await store.RefreshAsync(default), Fails(DiagnosticCodes.SyncNoRemote));
        Assert.That(async () => await store.PublishAsync(default), Fails(DiagnosticCodes.SyncNoRemote));
    }

    [Test]
    public async Task Published_evidence_reaches_another_clone_without_touching_the_source_repository()
    {
        CreateRemote();
        string a = Clone("a"), b = Clone("b");
        GitSandbox.Write(a, "staged.txt", "staged");
        GitSandbox.Git(a, "add", "staged.txt");
        GitSandbox.Write(a, "untracked.txt", "untracked");
        string marker = _sandbox.Path("hook-ran"), hook = Path.Combine(a, ".git", "hooks", "pre-push");
        Directory.CreateDirectory(Path.GetDirectoryName(hook)!);
        File.WriteAllText(hook, $"#!/bin/sh\ntouch '{marker}'\nexit 1\n");
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(hook, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        }

        string before = SourceState(a);
        GitStore source = await Open(a), target = await Open(b);
        await Put(source, Key(1));
        Assert.That(await Holds(target, Key(1)), Is.False);
        await source.PublishAsync(default);
        Assert.That(await Holds(target, Key(1)), Is.False, "nothing is shared implicitly");
        await target.RefreshAsync(default);

        Attestation record = (await target.FindAsync(Key(1), default)).Record is Attestation found ? found : throw new AssertionException("no attestation");
        Assert.That(record.Attester, Is.EqualTo("tester"));
        Assert.That(SourceState(a), Is.EqualTo(before));
        Assert.That(File.Exists(marker), Is.False);
        Assert.That(File.Exists(Path.Combine(a, ".git", "FETCH_HEAD")), Is.False);
        string tip = RemoteTip();
        await source.PublishAsync(default);
        Assert.That(RemoteTip(), Is.EqualTo(tip), "publishing nothing creates no commit");
    }

    [TestCase("sha1")]
    [TestCase("sha256")]
    public async Task Independent_first_publications_share_a_genesis(string format)
    {
        CreateRemote(format);
        GitStore a = await Open(Clone("a")), b = await Open(Clone("b"));
        await Put(a, Key(1));
        await Put(b, Key(2));
        await Task.WhenAll(a.PublishAsync(default), b.PublishAsync(default));

        Assert.That(GitSandbox.Git(Remote, "rev-list", "--max-parents=0", Branch).Trim().Split('\n'), Has.Length.EqualTo(1));
        GitStore c = await Open(Clone("c"));
        await c.RefreshAsync(default);
        Assert.That(await Holds(c, Key(1)) && await Holds(c, Key(2)), Is.True);
    }

    [Test]
    public async Task Competing_publishers_lose_nothing()
    {
        CreateRemote();
        GitStore[] stores = await Task.WhenAll(Enumerable.Range(0, 5).Select(i => Open(Clone($"c{i}"))));
        await Task.WhenAll(stores.Select(async (store, i) =>
        {
            for (int round = 0; round < 2; round++)
            {
                await Put(store, Key((10 * i) + round));
                await store.RemoveAsync(Key(99), (await store.FindAsync(Key(99), default)).Revision, default);
                await store.PublishAsync(default);
            }
        }));
        await Task.WhenAll(stores.Select(s => s.RefreshAsync(default)));

        foreach (GitStore store in stores)
        {
            Assert.That((await store.ReadAsync(Key(99), default)).Events, Has.Count.EqualTo(10));
            for (int i = 0; i < 5; i++)
            {
                Assert.That(await Holds(store, Key(10 * i)) && await Holds(store, Key((10 * i) + 1)), Is.True);
            }
        }
    }

    [Test]
    public async Task A_shared_invalidation_blocks_an_earlier_success_everywhere()
    {
        CreateRemote();
        GitStore trusted = await Open(Clone("trusted")), developer = await Open(Clone("developer"));
        await Put(trusted, Key(1));
        await trusted.PublishAsync(default);
        await developer.RefreshAsync(default);
        await Fail(trusted, Key(1));
        await trusted.PublishAsync(default);

        Assert.That(await Holds(developer, Key(1)), Is.True, "only an explicit refresh shares it");
        await developer.RefreshAsync(default);
        Assert.That(await Holds(developer, Key(1)), Is.False);
    }

    [Test]
    public async Task Changes_during_a_publication_wait_for_the_next_one()
    {
        CreateRemote();
        GitStore a = await Open(Clone("a")), b = await Open(Clone("b"));
        await Put(a, Key(1));
        a.Checkpoint = point =>
        {
            if (point == "committed")
            {
                Fail(a, Key(1)).GetAwaiter().GetResult();
            }
        };
        await a.PublishAsync(default);
        a.Checkpoint = null;
        await b.RefreshAsync(default);
        Assert.That(await Holds(a, Key(1)), Is.False);
        Assert.That(await Holds(b, Key(1)), Is.True);

        await a.PublishAsync(default);
        await b.RefreshAsync(default);
        Assert.That(await Holds(b, Key(1)), Is.False);
    }

    [TestCase("refresh", "staged")]
    [TestCase("refresh", "importing")]
    [TestCase("refresh", "imported")]
    [TestCase("publish", "imported")]
    [TestCase("publish", "committed")]
    [TestCase("publish", "pushed")]
    public async Task A_killed_synchronization_never_accepts_more_than_it_imported(string operation, string checkpoint)
    {
        CreateRemote();
        string a = Clone("a"), b = Clone("b");
        GitStore source = await Open(a);
        for (int i = 0; i < 20; i++)
        {
            await Put(source, Key(i));
        }

        await source.PublishAsync(default);
        GitStore target = await Open(b);
        await Fail(target, Key(50));

        ProcessStartInfo start = new("dotnet") { RedirectStandardOutput = true };
        foreach (string argument in Fixtures.Command("git-sync", b, operation, checkpoint).Skip(1))
        {
            start.ArgumentList.Add(argument);
        }

        using (Process process = Process.Start(start)!)
        {
            await process.WaitForExitAsync();
            Assert.That(process.ExitCode, Is.Not.Zero.And.Not.EqualTo(1), "it must die at the checkpoint");
        }

        if (AcceptedRef(b) is { Length: > 0 } accepted)
        {
            foreach (string path in GitSandbox.Git(b, "ls-tree", "-r", "--name-only", accepted.Split(' ')[0], "records/").Trim().Split('\n'))
            {
                Assert.That(target.Enumerate().Select(static k => k.Value), Does.Contain(Path.GetFileNameWithoutExtension(path)));
            }
        }

        GitStore repeated = await Open(b);
        await repeated.PublishAsync(default);
        Assert.That((await repeated.ReadAsync(Key(50), default)).Events, Has.Count.EqualTo(1), "the acknowledged invalidation survives");
        for (int i = 0; i < 20; i++)
        {
            Assert.That(await Holds(repeated, Key(i)), Is.True);
        }

        await source.RefreshAsync(default);
        Assert.That((await source.ReadAsync(Key(50), default)).Events, Has.Count.EqualTo(1));
        Assert.That(Directory.GetFiles(repeated.Location, "publish-*"), Is.Empty);
    }

    [TestCase("lost")]
    [TestCase("replaced")]
    [TestCase("metadata")]
    public async Task A_lost_local_store_needs_a_refresh_that_warns(string damage)
    {
        CreateRemote();
        string a = Clone("a");
        GitStore before = await Open(a);
        await Put(before, Key(1));
        await before.PublishAsync(default);
        if (damage == "metadata")
        {
            File.Delete(Path.Combine(before.Location, "store.json"));
        }
        else
        {
            Directory.Delete(before.Location, recursive: true);
        }

        if (damage == "replaced")
        {
            await before.EnsureGenerationAsync(default);
        }

        GitStore store = await Open(a);
        var revision = new StoreRevision("any");
        Assert.That(async () => await store.FindAsync([Key(1)], default), Fails(DiagnosticCodes.StoreRecoveryRequired));
        Assert.That(async () => await store.PublishAsync(default), Fails(DiagnosticCodes.StoreRecoveryRequired));
        Assert.That(async () => await store.RemoveAsync(Key(1), revision, default), Throws.TypeOf<NotaroException>());

        await store.RefreshAsync(default);
        Assert.That(store.Warnings, Has.Count.EqualTo(1));
        Assert.That(await Holds(store, Key(1)), Is.True);
        GitStore later = await Open(a);
        await later.RefreshAsync(default);
        Assert.That(later.Warnings, Is.Empty);
    }

    [Test]
    public async Task A_refresh_restores_a_single_lost_envelope_although_the_tip_is_unchanged()
    {
        CreateRemote();
        GitStore store = await Open(Clone("a"));
        await Put(store, Key(1));
        await Put(store, Key(2));
        await store.PublishAsync(default);
        File.Delete(store.PathOf(Key(1)));

        Assert.That(await Holds(store, Key(1)), Is.False);
        await store.RefreshAsync(default);
        Assert.That(await Holds(store, Key(1)), Is.True);
    }

    [TestCase("replace")]
    [TestCase("graft")]
    public async Task Local_substitutes_for_history_do_not_hide_a_rewritten_remote(string substitute)
    {
        CreateRemote();
        string a = Clone("a"), editor = Clone("editor");
        GitStore store = await Open(a);
        await Put(store, Key(1));
        await store.PublishAsync(default);
        string accepted = RemoteTip();

        GitSandbox.Git(editor, "fetch", "-q", "origin", Branch);
        GitSandbox.Git(editor, "checkout", "-q", "FETCH_HEAD");
        GitSandbox.Git(editor, "checkout", "-q", "--orphan", "unrelated");
        GitSandbox.Commit(editor);
        GitSandbox.Git(editor, "push", "-q", "--force", "origin", $"HEAD:refs/heads/{Branch}");
        string rewritten = RemoteTip();

        GitSandbox.Git(a, "fetch", "-q", "origin", Branch);
        if (substitute == "replace")
        {
            GitSandbox.Git(a, "replace", rewritten, GitSandbox.Git(a, "commit-tree", $"{rewritten}^{{tree}}", "-p", accepted, "-m", "pretended").Trim());
        }
        else
        {
            GitSandbox.Write(a, ".git/info/grafts", $"{rewritten} {accepted}\n");
        }

        Assert.That(GitSandbox.TryGit(a, "merge-base", "--is-ancestor", accepted, rewritten).ExitCode, Is.Zero, "Git itself is deceived");
        Assert.That(async () => await store.RefreshAsync(default), Fails(DiagnosticCodes.SyncHistoryRewritten));
    }

    [TestCase("rewrite", DiagnosticCodes.SyncHistoryRewritten)]
    [TestCase("delete", DiagnosticCodes.SyncHistoryRewritten)]
    [TestCase("recreate", DiagnosticCodes.SyncHistoryRewritten)]
    [TestCase("vanished-key", DiagnosticCodes.SyncRemoteCorrupt)]
    [TestCase("vanished-event", DiagnosticCodes.SyncRemoteCorrupt)]
    [TestCase("damaged", DiagnosticCodes.SyncRemoteCorrupt)]
    [TestCase("unexpected", DiagnosticCodes.SyncRemoteCorrupt)]
    [TestCase("no-descriptor", DiagnosticCodes.SyncRemoteCorrupt)]
    public async Task An_invalid_remote_is_refused_and_changes_nothing(string damage, string code)
    {
        CreateRemote();
        string a = Clone("a"), editor = Clone("editor");
        GitStore store = await Open(a);
        await Put(store, Key(1));
        await Fail(store, Key(2));
        await store.PublishAsync(default);
        string accepted = AcceptedRef(a);

        GitSandbox.Git(editor, "fetch", "-q", "origin", Branch);
        GitSandbox.Git(editor, "checkout", "-q", "-B", "edit", "FETCH_HEAD");
        string first = $"records/{Key(1).Value[..2]}/{Key(1).Value}.json", second = $"records/{Key(2).Value[..2]}/{Key(2).Value}.json";
        // A new valid record next to the damage must not be imported either.
        GitSandbox.Write(editor, $"records/{Key(3).Value[..2]}/{Key(3).Value}.json", File.ReadAllText(Path.Combine(editor, second)).Replace(Key(2).Value, Key(3).Value, StringComparison.Ordinal));
        switch (damage)
        {
            case "rewrite":
                GitSandbox.Git(editor, "add", "-A");
                GitSandbox.Git(editor, "commit", "-q", "--amend", "-m", "rewritten");
                break;
            case "recreate":
                GitSandbox.Git(editor, "checkout", "-q", "--orphan", "fresh");
                break;
            case "vanished-key":
                File.Delete(Path.Combine(editor, first));
                break;
            case "vanished-event":
                File.WriteAllBytes(Path.Combine(editor, second), EnvelopeJson.Write(StoreEnvelope.Empty(Key(2)).Remove([], Guid.CreateVersion7().ToString("D")).Item1));
                break;
            case "damaged":
                GitSandbox.Write(editor, first, "{");
                break;
            case "unexpected":
                GitSandbox.Write(editor, "readme.md", "hello");
                break;
            case "no-descriptor":
                File.Delete(Path.Combine(editor, "notaro-store.json"));
                break;
        }

        if (damage == "delete")
        {
            GitSandbox.Git(Remote, "update-ref", "-d", "refs/heads/" + Branch);
        }
        else
        {
            GitSandbox.Commit(editor);
            GitSandbox.Git(editor, "push", "-q", "--force", "origin", $"HEAD:refs/heads/{Branch}");
        }

        string remote = GitSandbox.Git(Remote, "for-each-ref");
        Assert.That(async () => await store.RefreshAsync(default), Fails(code));
        Assert.That(async () => await store.PublishAsync(default), Fails(code));
        Assert.That(AcceptedRef(a), Is.EqualTo(accepted));
        Assert.That(GitSandbox.Git(a, "for-each-ref", "refs/notaro/").Trim().Split('\n'), Has.Length.EqualTo(1), "the refused history is not kept");
        Assert.That(GitSandbox.Git(Remote, "for-each-ref"), Is.EqualTo(remote), "it is never repaired");
        Assert.That(store.Enumerate(), Is.EquivalentTo((ValidationFingerprint[])[Key(1), Key(2)]));
        Assert.That(await Holds(store, Key(1)), Is.True, "local evidence stays usable");
    }

    [Test]
    public async Task Shallow_checkouts_stay_shallow_and_complete_ones_stay_complete()
    {
        CreateRemote();
        string full = Clone("full");
        for (int i = 0; i < 3; i++)
        {
            GitSandbox.Commit(full, $"source {i}");
        }

        GitSandbox.Git(full, "push", "-q", "origin", "main");
        GitStore source = await Open(full);
        for (int i = 0; i < 3; i++)
        {
            await Put(source, Key(i));
            await source.PublishAsync(default);
        }

        string shallow = _sandbox.Path("shallow");
        GitSandbox.Git(_sandbox.Root, "clone", "-q", "--depth=1", new Uri(Remote).AbsoluteUri, shallow);
        GitSandbox.Configure(shallow);
        GitStore target = await Open(shallow);
        await target.RefreshAsync(default);
        Assert.That(GitSandbox.Git(shallow, "rev-list", "--count", AcceptedRef(shallow).Split(' ')[0]).Trim(), Is.EqualTo("1"));

        await Put(source, Key(7));
        await source.PublishAsync(default);
        await Put(source, Key(8));
        await source.PublishAsync(default);
        await target.RefreshAsync(default);
        await Put(target, Key(9));
        await target.PublishAsync(default);
        await source.RefreshAsync(default);

        Assert.That(await Holds(target, Key(8)) && await Holds(source, Key(9)), Is.True);
        Assert.That(GitSandbox.Git(shallow, "rev-list", "--count", "HEAD").Trim(), Is.EqualTo("1"));
        Assert.That(GitSandbox.Git(full, "rev-parse", "--is-shallow-repository").Trim(), Is.EqualTo("false"));
    }

    [TestCase("notaro")]
    [TestCase("notaro/store/sub")]
    public async Task A_colliding_remote_branch_is_reported_and_kept(string existing)
    {
        CreateRemote();
        string a = Clone("a");
        GitSandbox.Git(a, "push", "-q", "origin", $"HEAD:refs/heads/{existing}");
        GitStore store = await Open(a);
        await Put(store, Key(1));

        Assert.That(async () => await store.PublishAsync(default), Fails(DiagnosticCodes.SyncBranchCollision));
        Assert.That(GitSandbox.Git(Remote, "branch", "--list", existing).Trim(), Is.EqualTo(existing));
        GitStore other = await Open(a, branch: "evidence");
        await Put(other, Key(1));
        Assert.That(await other.PublishAsync(default), Is.EqualTo(SynchronizationResult.Completed));
    }

    [Test]
    public async Task A_rejecting_or_unreachable_remote_keeps_local_evidence()
    {
        CreateRemote();
        string a = Clone("a"), hook = Path.Combine(Remote, "hooks", "pre-receive");
        Directory.CreateDirectory(Path.GetDirectoryName(hook)!);
        File.WriteAllText(hook, "#!/bin/sh\necho 'commits must be signed' >&2\nexit 1\n");
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(hook, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        }

        GitStore store = await Open(a);
        await Put(store, Key(1));
        Assert.That(async () => await store.PublishAsync(default), Fails(DiagnosticCodes.SyncPushRejected).With.Message.Contains("commits must be signed"));
        GitSandbox.Git(a, "remote", "set-url", "origin", _sandbox.Path("missing"));
        Assert.That(async () => await store.RefreshAsync(default), Fails(DiagnosticCodes.SyncRemoteUnavailable));
        Assert.That(await Holds(store, Key(1)), Is.True);
    }

    [Test]
    public async Task Worktrees_and_new_remote_urls_share_a_store_but_other_namespaces_do_not()
    {
        CreateRemote();
        string a = Clone("a"), tree = _sandbox.Path("tree");
        GitSandbox.Git(a, "worktree", "add", "-q", tree);
        Directory.CreateDirectory(Path.Combine(a, "nested"));
        GitStore store = await Open(a);
        await Put(store, Key(1));

        Assert.That(await Holds(await Open(tree), Key(1)), Is.True);
        Assert.That(await Holds(await Open(a, remote: "upstream"), Key(1)), Is.False);
        Assert.That(await Holds(await Open(a, branch: "other"), Key(1)), Is.False);
        Assert.That(await Holds(await GitStore.OpenAsync(Path.Combine(a, "nested"), "origin", Branch, default), Key(1)), Is.False);

        await store.PublishAsync(default);
        await Fail(store, Key(1));
        GitSandbox.Git(a, "remote", "set-url", "origin", new Uri(Remote).AbsoluteUri);
        GitStore moved = await Open(a);
        await moved.RefreshAsync(default);
        Assert.That(await Holds(moved, Key(1)), Is.False, "the unpublished invalidation still counts");
    }

    [Test]
    public async Task Concurrent_synchronizations_of_worktrees_are_serialized()
    {
        CreateRemote();
        string a = Clone("a"), tree = _sandbox.Path("tree");
        GitSandbox.Git(a, "worktree", "add", "-q", tree);
        await Task.WhenAll(Enumerable.Range(0, 8).Select(async i =>
        {
            GitStore store = await Open(i % 2 == 0 ? a : tree);
            await Put(store, Key(i));
            _ = i % 3 == 0 ? await store.RefreshAsync(default) : await store.PublishAsync(default);
        }));
        GitStore last = await Open(a), other = await Open(Clone("b"));
        await last.PublishAsync(default);
        await other.RefreshAsync(default);

        Assert.That(other.Enumerate().Count(), Is.EqualTo(8));
        Assert.That(AcceptedRef(a), Does.StartWith(RemoteTip()));
    }

    [Test]
    public async Task The_factory_keeps_filesystem_stores_out_of_the_fingerprinted_files()
    {
        string repository = _sandbox.CreateRepository("workspace");
        await using var scope = new ProviderScope(new ProviderPaths(repository, repository));
        GitSandbox.Write(repository, "notaro.yaml", "version: 1\nroot: true\ninputs:\n  source:\n    kind: git\nstore:\n  kind: filesystem\n  settings:\n    path: ./evidence\n");
        Assert.That(async () => await StoreFactory.CreateAsync(ConfigurationResolver.Resolve(repository), scope, default), Fails(DiagnosticCodes.ConfigurationInvalid));

        GitSandbox.Write(repository, "notaro.yaml", "version: 1\nroot: true\ninputs:\n  source:\n    kind: git\nstore:\n  kind: filesystem\n  settings:\n    path: ../evidence\n");
        IValidationStore store = await StoreFactory.CreateAsync(ConfigurationResolver.Resolve(repository), scope, default);
        await Put(store, Key(1));
        Assert.That(Directory.Exists(_sandbox.Path("evidence", "records")), Is.True);

        // Only a git input covers more than the workspace.
        string nested = Directory.CreateDirectory(Path.Combine(repository, "nested")).FullName;
        foreach ((string kind, bool allowed) in ((string, bool)[])[("filesystem", true), ("git", false)])
        {
            GitSandbox.Write(nested, "notaro.yaml", $"version: 1\nroot: true\ninputs:\n  source:\n    kind: {kind}\nstore:\n  kind: filesystem\n  settings:\n    path: ../beside\n");
            Assert.That(async () => await StoreFactory.CreateAsync(ConfigurationResolver.Resolve(nested), scope, default), allowed ? Throws.Nothing : Fails(DiagnosticCodes.ConfigurationInvalid), kind);
        }

        File.Delete(Path.Combine(repository, "notaro.yaml"));
        Assert.That(await StoreFactory.CreateAsync(ConfigurationResolver.Resolve(repository), scope, default), Is.TypeOf<GitStore>());
    }

    [Test]
    public async Task An_import_does_not_wait_for_its_own_locks()
    {
        CreateRemote();
        GitStore source = await Open(Clone("a")), target = await Open(Clone("b"));
        await Task.WhenAll(Enumerable.Range(0, 600).Select(i => Put(source, Key(i))));
        await source.PublishAsync(default);

        // A lock that somebody holds is an exception inside the retry loop. Its message names the file, so other tests do not count.
        string locks = Path.Combine(target.Location, "locks");
        int refused = 0;
        void Count(object? sender, FirstChanceExceptionEventArgs e)
        {
            if (e.Exception is IOException and not (FileNotFoundException or DirectoryNotFoundException) && e.Exception.Message.Contains(locks, StringComparison.Ordinal))
            {
                Interlocked.Increment(ref refused);
            }
        }

        AppDomain.CurrentDomain.FirstChanceException += Count;
        try
        {
            await target.RefreshAsync(default);
        }
        finally
        {
            AppDomain.CurrentDomain.FirstChanceException -= Count;
        }

        Assert.That(refused, Is.Zero);
        Assert.That(target.Enumerate().Count(), Is.EqualTo(600));
    }

    [Test]
    public async Task Local_changes_during_an_import_are_joined()
    {
        CreateRemote();
        GitStore source = await Open(Clone("a")), target = await Open(Clone("b"));
        await Put(source, Key(1));
        await Put(source, Key(2));
        await Put(source, Key(3));
        await source.PublishAsync(default);
        await Fail(target, Key(2));
        target.Checkpoint = point =>
        {
            if (point == "staged")
            {
                Fail(target, Key(1)).GetAwaiter().GetResult();
            }
        };
        await target.RefreshAsync(default);

        Assert.That(await Holds(target, Key(1)) || await Holds(target, Key(2)), Is.False, "the imported success has not seen the local failures");
        Assert.That((await target.ReadAsync(Key(1), default)).Events.Count + (await target.ReadAsync(Key(2), default)).Events.Count, Is.EqualTo(2));
        Assert.That(await Holds(target, Key(3)), Is.True);
        Assert.That(Directory.Exists(Path.Combine(target.Location, "import")), Is.False);
    }

    /// <summary>What a power loss can leave of files that were not flushed yet.</summary>
    [Test]
    public async Task Remains_of_an_interrupted_import_are_never_used()
    {
        CreateRemote();
        GitStore source = await Open(Clone("a")), target = await Open(Clone("b"));
        for (int i = 0; i < 4; i++)
        {
            await Put(source, Key(i));
        }

        await source.PublishAsync(default);
        string staging = Path.Combine(target.Location, "import");
        byte[] content = await File.ReadAllBytesAsync(source.PathOf(Key(0)));
        foreach ((int key, byte[] remains) in ((int, byte[])[])[(0, []), (1, new byte[content.Length]), (2, content[..^20]), (7, content)])
        {
            string folder = Directory.CreateDirectory(Path.Combine(staging, Key(key).Value[..2])).FullName;
            await File.WriteAllBytesAsync(Path.Combine(folder, Key(key).Value + ".json"), remains);
        }

        Assert.That(target.Enumerate(), Is.Empty);
        Assert.That(await Holds(target, Key(0)), Is.False);
        await target.RefreshAsync(default);
        Assert.That(target.Enumerate().Count(), Is.EqualTo(4));
        foreach (ValidationFingerprint key in source.Enumerate())
        {
            Assert.That(File.ReadAllBytes(target.PathOf(key)), Is.EqualTo(File.ReadAllBytes(source.PathOf(key))));
        }
    }

    [TestCase("sha1")]
    [TestCase("sha256")]
    public async Task A_large_publication_is_one_pack_with_the_exact_bytes(string format)
    {
        CreateRemote(format);
        string a = Clone("a");
        GitStore source = await Open(a), target = await Open(Clone("b"));
        await Task.WhenAll(Enumerable.Range(0, 300).Select(i => Put(source, Key(i))));
        await source.PublishAsync(default);

        // Trees, commits and the descriptor may be separate files, the envelopes may not.
        HashSet<string> loose = [.. Directory.EnumerateFiles(Path.Combine(a, ".git", "objects"), "*", SearchOption.AllDirectories).Select(static f => Path.GetFileName(Path.GetDirectoryName(f))! + Path.GetFileName(f))];
        string[] blobs = [.. GitSandbox.Git(Remote, "ls-tree", "-r", Branch, "records/").Trim().Split('\n').Select(static line => line.Split(' ', '\t')[2])];
        Assert.That(blobs, Has.Length.EqualTo(300));
        Assert.That(blobs.Where(loose.Contains), Is.Empty);
        await target.RefreshAsync(default);
        foreach (ValidationFingerprint key in source.Enumerate())
        {
            Assert.That(File.ReadAllBytes(target.PathOf(key)), Is.EqualTo(File.ReadAllBytes(source.PathOf(key))));
        }
    }

    /// <summary>Helper process: synchronizes and kills itself at a checkpoint.</summary>
    internal static async Task<int> DieAtAsync(string repository, string operation, string checkpoint)
    {
        GitStore store = await GitStore.OpenAsync(repository, "origin", Branch, default);
        store.Checkpoint = point =>
        {
            if (point == checkpoint)
            {
                Process.GetCurrentProcess().Kill();
                Thread.Sleep(Timeout.Infinite);
            }
        };
        _ = operation == "refresh" ? await store.RefreshAsync(default) : await store.PublishAsync(default);
        return 0;
    }

    private string Remote => _sandbox.Path("remote.git");

    private static ValidationFingerprint Key(int number) => new(CanonicalJson.Digest(System.Text.Json.Nodes.JsonValue.Create(number)));

    private static NUnit.Framework.Constraints.EqualStringConstraint Fails(string code) => Throws.TypeOf<NotaroException>().With.Property("Code").EqualTo(code);

    private static Task<GitStore> Open(string repository, string remote = "origin", string branch = Branch) => GitStore.OpenAsync(PhysicalPath.Resolve(repository), remote, branch, default);

    private static async Task Put(IValidationStore store, ValidationFingerprint key)
        => Assert.That(await store.PutAsync(Fixtures.Attestation(key), (await store.FindAsync(key, default)).Revision, default), Is.EqualTo(StoreMutationResult.Applied));

    private static async Task Fail(IValidationStore store, ValidationFingerprint key)
        => await store.RemoveAsync(key, (await store.FindAsync(key, default)).Revision, default);

    private static async Task<bool> Holds(IValidationStore store, ValidationFingerprint key) => (await store.FindAsync(key, default)).Record is not null;

    private static string AcceptedRef(string repository) => GitSandbox.Git(repository, "for-each-ref", "--format=%(objectname) %(refname)", "refs/notaro/*/accepted/*").Trim();

    /// <summary>Everything but the tracking ref of the store branch, which Git itself maintains on every push.</summary>
    private static string SourceState(string repository) => string.Join('\n',
        GitSandbox.Git(repository, "status", "--porcelain"), GitSandbox.Git(repository, "rev-parse", "HEAD"),
        GitSandbox.Git(repository, "ls-files", "-s"), GitSandbox.Git(repository, "for-each-ref", "--exclude=refs/remotes/origin/" + Branch, "refs/heads", "refs/remotes", "refs/tags"));

    private string RemoteTip() => GitSandbox.Git(Remote, "rev-parse", Branch).Trim();

    private void CreateRemote(string format = "sha1")
    {
        GitSandbox.Git(_sandbox.Root, "init", "-q", "--bare", "-b", "main", $"--object-format={format}", Remote);
        string seed = _sandbox.Path("seed");
        GitSandbox.Git(_sandbox.Root, "clone", "-q", Remote, seed);
        GitSandbox.Configure(seed);
        GitSandbox.Write(seed, "a.txt", "a");
        GitSandbox.Commit(seed);
        GitSandbox.Git(seed, "push", "-q", "origin", "HEAD:refs/heads/main");
    }

    private string Clone(string name)
    {
        string path = _sandbox.Path(name);
        GitSandbox.Git(_sandbox.Root, "clone", "-q", Remote, path);
        GitSandbox.Configure(path);
        return path;
    }
}