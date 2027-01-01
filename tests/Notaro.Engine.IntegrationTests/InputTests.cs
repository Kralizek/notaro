using System.Diagnostics;

using Notaro.Configuration;
using Notaro.Inputs;

using static Notaro.Engine.IntegrationTests.GitSandbox;

namespace Notaro.Engine.IntegrationTests;

[Parallelizable(ParallelScope.All)]
[FixtureLifeCycle(LifeCycle.InstancePerTestCase)]
public sealed class InputTests : IDisposable
{
    private readonly GitSandbox _sandbox = new();

    public void Dispose() => _sandbox.Dispose();

    [Test]
    public async Task Git_state_does_not_matter_but_content_does()
    {
        string repository = Repository();
        string clean = await Source(repository);

        Write(repository, "new.txt", "new");
        string untracked = await Source(repository);
        Git(repository, "add", "-A");
        string staged = await Source(repository);
        Commit(repository);
        string committed = await Source(repository);
        string clone = _sandbox.Path("clone");
        Git(_sandbox.Root, "-c", "core.autocrlf=false", "clone", "-q", repository, clone);
        Git(repository, "commit", "-q", "--amend", "-m", "rewritten");

        Assert.That(untracked, Is.Not.EqualTo(clean));
        Assert.That((string[])[staged, committed, await Source(clone), await Source(repository)], Is.All.EqualTo(untracked));

        Write(repository, "new.txt", "edited");
        Git(repository, "add", "-A");
        Write(repository, "new.txt", "new");
        Assert.That(await Source(repository), Is.EqualTo(untracked), "the staged blob must not be used");
        Write(repository, "new.txt", "edited");
        Assert.That(await Source(repository), Is.Not.EqualTo(untracked));
    }

    [Test]
    public async Task Only_the_ignore_rules_of_the_repository_count()
    {
        string repository = Repository();
        Write(repository, ".gitignore", "*.log\n");
        string before = await Source(repository);

        Write(repository, "build.log", "ignored");
        Assert.That(await Source(repository), Is.EqualTo(before));

        Write(repository, "personal.tmp", "relevant");
        string visible = await Source(repository);
        Write(repository, ".git/info/exclude", "*.tmp\n");
        Write(repository, ".git/personal", "*.tmp\n");
        Git(repository, "config", "core.excludesFile", Path.Combine(repository, ".git", "personal"));
        Assert.That(visible, Is.Not.EqualTo(before));
        Assert.That(await Source(repository), Is.EqualTo(visible), "personal rules must not hide a file");

        Git(repository, "add", "-f", "build.log");
        Assert.That(await Source(repository), Is.Not.EqualTo(visible), "a forced path is tracked");
    }

    [Test]
    public async Task The_whole_repository_and_the_workspace_position_are_included()
    {
        string repository = Repository();
        Write(repository, "a/x.txt", "x");
        Write(repository, "b/x.txt", "x");
        string a = await Source(Path.Combine(repository, "a"));

        Assert.That(await Source(Path.Combine(repository, "b")), Is.Not.EqualTo(a));
        Write(repository, "shared/lib.txt", "changed");
        Assert.That(await Source(Path.Combine(repository, "a")), Is.Not.EqualTo(a));
    }

    /// <summary>Otherwise evidence of a run before <c>git add</c> would be useless after the commit.</summary>
    [TestCase("delete")]
    [TestCase("move")]
    [TestCase("move and change")]
    [TestCase("delete a folder")]
    public async Task Staging_a_deletion_or_a_move_changes_nothing(string change)
    {
        string repository = Repository();
        foreach (string path in (string[])["dir/one.txt", "dir/two.txt", "dir/sub/three.txt", "other.txt"])
        {
            Write(repository, path, path);
        }

        Commit(repository);
        string before = await Source(repository);
        switch (change)
        {
            case "delete":
                File.Delete(Path.Combine(repository, "dir", "one.txt"));
                File.Delete(Path.Combine(repository, "other.txt"));
                break;
            case "delete a folder":
                Directory.Delete(Path.Combine(repository, "dir"), recursive: true);
                break;
            default:
                File.Move(Path.Combine(repository, "dir", "one.txt"), Path.Combine(repository, "moved.txt"));
                if (change == "move and change")
                {
                    Write(repository, "moved.txt", "changed");
                }

                break;
        }

        string unstaged = await Source(repository);
        Assert.That(unstaged, Is.Not.EqualTo(before));

        string[] paths = [.. Git(repository, "status", "--porcelain", "--no-renames", "-uall").Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(static l => l[3..])];
        Assert.That(paths, Has.Length.GreaterThan(1));
        foreach (string path in paths)
        {
            Git(repository, "add", "-A", "--", path);
            Assert.That(await Source(repository), Is.EqualTo(unstaged), $"only '{path}' is staged");
            Git(repository, "reset", "-q");
        }

        Git(repository, "add", "-A");
        string staged = await Source(repository);
        Commit(repository);
        string clone = _sandbox.Path("clone");
        Git(_sandbox.Root, "-c", "core.autocrlf=false", "clone", "-q", repository, clone);
        Assert.That((string[])[staged, await Source(repository), await Source(clone)], Is.All.EqualTo(unstaged));
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task A_sparse_file_is_explicitly_absent_and_a_deleted_one_is_no_entry(bool sparseIndex)
    {
        string repository = Repository();
        Write(repository, "a/file.txt", "content");
        Write(repository, "b/file.txt", "content");
        Write(repository, "b/other.txt", "content");
        Commit(repository);
        string complete = await Source(repository);

        Git(repository, "sparse-checkout", "set", "--cone", sparseIndex ? "--sparse-index" : "--no-sparse-index", "b");
        string sparse = await Source(repository);
        if (sparseIndex)
        {
            Assert.That(Git(repository, "ls-files", "--sparse"), Does.Contain("a/\n"), "the index has one entry for the folder");
        }

        File.Delete(Path.Combine(repository, "b", "other.txt"));
        string both = await Source(repository);
        Git(repository, "add", "-A");
        Assert.That(await Source(repository), Is.EqualTo(both), "staged in a sparse checkout");
        Git(repository, "reset", "-q", "--hard");

        Git(repository, "sparse-checkout", "disable");
        Assert.That(await Source(repository), Is.EqualTo(complete));
        File.Delete(Path.Combine(repository, "a", "file.txt"));
        string deleted = await Source(repository);
        Commit(repository);

        Assert.That(await Source(repository), Is.EqualTo(deleted));
        Assert.That((string[])[complete, sparse, both, deleted], Is.Unique);
    }

    /// <summary>The opposite mistake would be worse: what is not recorded must not make two trees look equal.</summary>
    [Test]
    public async Task Different_trees_stay_different_however_they_are_staged()
    {
        string repository = Repository();
        Write(repository, "a/file.txt", "a");
        Write(repository, "b/file.txt", "b");
        Commit(repository);
        string A(string path = "file.txt") => Path.Combine(repository, "a", path);

        var trees = new Dictionary<string, Action>
        {
            ["complete"] = static () => { },
            ["a deleted"] = () => File.Delete(A()),
            ["b deleted"] = () => File.Delete(Path.Combine(repository, "b", "file.txt")),
            ["both deleted"] = () => { File.Delete(A()); File.Delete(Path.Combine(repository, "b", "file.txt")); },
            ["moved inside the folder"] = () => File.Move(A(), A("moved.txt")),
            ["moved over the other file"] = () => { File.Delete(Path.Combine(repository, "file.txt")); File.Move(A(), Path.Combine(repository, "file.txt")); },
            ["the file became a folder"] = () => { File.Delete(A()); Write(repository, "a/file.txt/file.txt", "content"); },
            ["the folder became a file"] = () => { Directory.Delete(A(""), recursive: true); Write(repository, "a", "content"); },
            ["the folder became a link"] = () => { Directory.Delete(A(""), recursive: true); Link(repository, "a", "b"); },
            ["the file became a link"] = () => { File.Delete(A()); Link(repository, "a/file.txt", "../b/file.txt"); },
            ["a is sparse"] = () => Git(repository, "sparse-checkout", "set", "b"),
            ["a is sparse, b deleted"] = () => { Git(repository, "sparse-checkout", "set", "b"); File.Delete(Path.Combine(repository, "b", "file.txt")); },
            ["b is sparse"] = () => Git(repository, "sparse-checkout", "set", "a"),
        };
        var fingerprints = new Dictionary<string, string>();
        foreach ((string name, Action change) in trees)
        {
            change();
            fingerprints[name] = await Source(repository);
            Git(repository, "add", "-A");
            Assert.That(await Source(repository), Is.EqualTo(fingerprints[name]), name);
            Git(repository, "reset", "-q", "--hard");
            Git(repository, "sparse-checkout", "disable");
        }

        Assert.That(fingerprints.Values, Is.Unique);
    }

    [Test]
    public async Task Only_the_skip_worktree_flag_makes_a_missing_file_absent()
    {
        string repository = Repository();
        Write(repository, "a.txt", "content");
        Commit(repository);
        string file = Path.Combine(repository, "a.txt"), complete = await Source(repository);
        File.Delete(file);
        string deleted = await Source(repository);

        Git(repository, "update-index", "--assume-unchanged", "a.txt");
        Assert.That(await Source(repository), Is.EqualTo(deleted), "assume-unchanged is no statement about the working tree");
        Git(repository, "update-index", "--no-assume-unchanged", "a.txt");
        Git(repository, "update-index", "--skip-worktree", "a.txt");
        string skipped = await Source(repository);
        Git(repository, "update-index", "--assume-unchanged", "a.txt");
        Assert.That((skipped == deleted, skipped == complete, await Source(repository) == skipped), Is.EqualTo((false, false, true)));

        File.WriteAllText(file, "content");
        Assert.That(await Source(repository), Is.EqualTo(complete), "a file on disk counts whatever its flags say");
        File.WriteAllText(file, "edited");
        Assert.That(await Source(repository), Is.Not.EqualTo(complete));
    }

    [Test]
    public async Task Unusual_index_entries_do_not_matter()
    {
        string repository = Repository();
        Write(repository, "a.txt", "content");
        Commit(repository);
        string complete = await Source(repository);

        Git(repository, "rm", "-q", "--cached", "a.txt");
        Assert.That(await Source(repository), Is.EqualTo(complete), "staged as deleted, but still on disk");
        Git(repository, "reset", "-q");

        Write(repository, "new.txt", "new");
        Git(repository, "add", "-N", "new.txt");
        File.Delete(Path.Combine(repository, "new.txt"));
        Assert.That(await Source(repository), Is.EqualTo(complete), "a file that Git only expects");
        Git(repository, "reset", "-q");

        Git(repository, "switch", "-q", "-c", "other");
        Write(repository, "a.txt", "theirs");
        Commit(repository);
        Git(repository, "switch", "-q", "main");
        File.Delete(Path.Combine(repository, "a.txt"));
        string deleted = await Source(repository);
        Commit(repository);
        Assert.That(TryGit(repository, "merge", "other").ExitCode, Is.Not.Zero);
        Assert.That(Git(repository, "ls-files", "--unmerged"), Is.Not.Empty);
        string conflict = await Source(repository);
        File.Delete(Path.Combine(repository, "a.txt"));
        Assert.That((conflict == deleted, await Source(repository) == deleted), Is.EqualTo((false, true)), "a conflict that is resolved by deletion");
    }

    /// <summary>The other systems normally treat both names as one file.</summary>
    [Test]
    [Platform("Linux")]
    public async Task A_rename_that_only_changes_case_does_not_collide_with_the_old_name()
    {
        string repository = Repository();
        File.Move(Path.Combine(repository, "file.txt"), Path.Combine(repository, "FILE.txt"));
        string unstaged = await Source(repository);
        Git(repository, "add", "-A");
        Assert.That(await Source(repository), Is.EqualTo(unstaged));
    }

    [Test]
    public async Task The_executable_mode_on_disk_counts()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Ignore("Windows has no executable mode.");
            return;
        }

        string repository = Repository();
        string before = await Source(repository);

        File.SetUnixFileMode(Path.Combine(repository, "file.txt"), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

        Assert.That(await Source(repository), Is.Not.EqualTo(before));
    }

    [Test]
    public async Task The_executable_mode_counts_even_if_git_ignores_it()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Ignore("Windows has no such modes.");
            return;
        }

        string repository = Repository(), script = Path.Combine(repository, "file.txt");
        File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        Commit(repository);
        Git(repository, "config", "core.fileMode", "false");
        string executable = await Source(repository);

        File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserWrite);

        Assert.That(Git(repository, "ls-files", "--stage", "file.txt"), Does.StartWith("100755"));
        Assert.That(await Source(repository), Is.Not.EqualTo(executable));
    }

    [Test]
    public async Task A_folder_that_became_a_link_counts_only_through_a_covered_link()
    {
        string repository = Repository();
        Write(repository, "dir/file.txt", "tracked");
        Commit(repository);
        string before = await Source(repository);
        Directory.Move(Path.Combine(repository, "dir"), Path.Combine(repository, "moved"));
        Link(repository, "dir", "moved");
        string covered = await Source(repository);
        Write(repository, "moved/file.txt", "edited");
        Assert.That((covered == before, await Source(repository) == covered), Is.EqualTo((false, false)));

        // Git lists the tracked file, but neither the ignored link nor what it leads to.
        Write(repository, ".gitignore", "dir\n");
        Assert.That(async () => await Source(repository), Unsupported);
    }

    [Test]
    public async Task A_link_behind_an_uncovered_link_is_rejected_as_well()
    {
        string repository = Repository();
        Write(repository, "target.txt", "covered");
        Directory.CreateDirectory(Path.Combine(repository, "dir"));
        Link(repository, "dir/link", "../target.txt");
        Commit(repository);
        Assert.That(async () => await Source(repository), Throws.Nothing);

        // Seen from the repository the text still leads to the covered file, but the system resolves it elsewhere.
        string outside = Directory.CreateTempSubdirectory("notaro-outside-").FullName;
        try
        {
            Directory.Move(Path.Combine(repository, "dir"), Path.Combine(outside, "dir"));
            Link(repository, "dir", Path.Combine(outside, "dir"));
            Write(repository, ".gitignore", "dir\n");
            Assert.That(async () => await Source(repository), Unsupported);
        }
        finally
        {
            Directory.Delete(outside, recursive: true);
        }
    }

    [Test]
    public async Task A_file_that_became_a_folder_is_accepted_only_if_git_lists_the_content()
    {
        string repository = Repository();
        File.Delete(Path.Combine(repository, "file.txt"));
        Write(repository, "file.txt/inner.log", "1");
        string listed = await Source(repository);
        Write(repository, "file.txt/inner.log", "2");
        Assert.That(await Source(repository), Is.Not.EqualTo(listed));

        Write(repository, ".gitignore", "*.log\n");
        Assert.That(async () => await Source(repository), Unsupported);
    }

    [TestCase("dir/tracked.txt")]
    [TestCase("other/new.txt")]
    public void What_cannot_be_examined_is_an_error(string path)
    {
        Assume.That(Environment.UserName, Is.Not.EqualTo("root"));
        string repository = Repository(), folder = Path.Combine(repository, Path.GetDirectoryName(path)!);
        Write(repository, "dir/tracked.txt", "tracked");
        Commit(repository);
        Write(repository, path, "content");
        Permit(folder, false);
        try
        {
            Assert.That(async () => await Source(repository), Unsupported);
        }
        finally
        {
            Permit(folder, true);
        }
    }

    [Test]
    public async Task Covered_links_contribute_their_text()
    {
        string repository = Repository();
        Write(repository, "dir/one.txt", "1");
        Write(repository, "dir/two.txt", "2");
        Link(repository, "link", "dir/one.txt");
        Link(repository, "dir/up", "../link");
        Link(repository, "folder", "dir");
        string one = await Source(repository);

        File.Delete(Path.Combine(repository, "link"));
        Link(repository, "link", "dir/two.txt");
        string two = await Source(repository);
        Write(repository, "dir/two.txt", "changed");

        Assert.That(two, Is.Not.EqualTo(one));
        Assert.That(await Source(repository), Is.Not.EqualTo(two));
    }

    [TestCase("missing.txt")]
    [TestCase("../outside.txt")]
    [TestCase("/etc/hostname")]
    [TestCase("ignored.log")]
    [TestCase("self")]
    [TestCase(".git/config")]
    [TestCase("folder/../../outside.txt")]
    public void Links_that_escape_the_snapshot_are_rejected(string target)
    {
        string repository = Repository();
        Write(_sandbox.Root, "outside.txt", "secret");
        Write(repository, ".gitignore", "*.log\n");
        Write(repository, "ignored.log", "x");
        Write(repository, "folder/x.txt", "x");
        Link(repository, "self", target);

        Assert.That(async () => await Source(repository), Unsupported);
        Assert.That(async () => await Contribution(new FilesystemInput(repository, [".git", "*.log"])), Unsupported);
    }

    [Test]
    public void Submodules_and_nested_repositories_are_rejected()
    {
        string repository = Repository(), other = Repository("other");
        Git(repository, "clone", "-q", other, "nested");
        Assert.That(async () => await Source(repository), Unsupported);

        Git(repository, "add", "nested");
        Assert.That(async () => await Source(repository), Unsupported);
    }

    [Test]
    [Platform("Linux,MacOsX")]
    public async Task Special_files_are_rejected()
    {
        string directory = Directory.CreateDirectory(_sandbox.Path("pipe")).FullName;
        using (Process mkfifo = Process.Start("mkfifo", [Path.Combine(directory, "fifo")]))
        {
            await mkfifo.WaitForExitAsync();
        }

        Assert.That(async () => await Contribution(new FilesystemInput(directory, [])), Unsupported);
    }

    /// <summary>The other systems normally cannot even store two such names.</summary>
    [Test]
    [Platform("Linux")]
    public void Colliding_names_are_rejected()
    {
        string repository = Repository();
        Write(repository, "FILE.txt", "collides");
        Assert.That(async () => await Source(repository), Unsupported);
    }

    [Test]
    public void Unreadable_files_are_rejected()
    {
        Assume.That(Environment.UserName, Is.Not.EqualTo("root"));
        string repository = Repository(), file = Path.Combine(repository, "file.txt");
        Permit(file, false);
        try
        {
            Assert.That(async () => await Source(repository), Unsupported);
        }
        finally
        {
            Permit(file, true);
        }
    }

    [Test]
    public async Task Hook_variables_do_not_redirect_git()
    {
        string repository = Repository(), other = Repository("other");
        Write(other, "different.txt", "x");
        string expected = await Source(repository);

        // Child processes inherit the environment, so this is tested through a hook in the regression suite as well.
        var git = new Processes.GitCli(repository);
        var result = await git.RunAsync(["rev-parse", "--show-toplevel"], default);

        Assert.That(PhysicalPath.Resolve(result.OutputText.Trim()), Is.EqualTo(repository));
        Assert.That(await Source(repository), Is.EqualTo(expected));
    }

    [Test]
    public async Task Filesystem_exclusions_are_explicit()
    {
        string root = Directory.CreateDirectory(_sandbox.Path("plain")).FullName;
        Write(root, "src/a.txt", "a");
        string before = await Contribution(new FilesystemInput(root, ["bin", "**/*.log", "out/*/x"]));

        Write(root, "bin/deep/file", "x");
        Write(root, "src/x.log", "x");
        Write(root, "top.log", "x");
        Write(root, "out/a/x", "x");
        Assert.That(await Contribution(new FilesystemInput(root, ["bin", "**/*.log", "out/*/x"])), Is.EqualTo(before));

        Write(root, "src/bin/file", "x");
        Assert.That(await Contribution(new FilesystemInput(root, ["bin", "**/*.log", "out/*/x"])), Is.Not.EqualTo(before), "'bin' only names the folder in the root");
    }

    [Test]
    public async Task Executable_output_is_hashed_exactly_and_failure_is_an_error()
    {
        var paths = new ProviderPaths(_sandbox.Root, Directory.CreateDirectory(_sandbox.Path("config")).FullName);
        Directory.CreateDirectory(_sandbox.Path("current"));

        string line = await Run("printf 'x\\n'; echo noise >&2"), text = await Run("printf x"), same = await Run("printf x; echo other >&2");
        Assert.That(line, Is.EqualTo($"\"{Json.CanonicalJson.Digest("x\n"u8)}\""));
        Assert.That((text == same, text == line), Is.EqualTo((true, false)));
        Assert.That(async () => await Run("echo secret; exit 3"), Throws.TypeOf<NotaroException>().With.Message.Not.Contains("secret"));

        string[] directories = [await Run("pwd", ProviderDirectory.Config), await Run("pwd", ProviderDirectory.Root), await Run("pwd", ProviderDirectory.Current)];
        Assert.That(directories.Distinct().Count(), Is.EqualTo(3));

        using var cancellation = new CancellationTokenSource(200);
        var slow = new ExecutableInput("slow", OperatingSystem.IsWindows() ? ["ping", "-n", "30", "127.0.0.1"] : ["sleep", "30"], ProviderDirectory.Root, paths);
        Assert.That(async () => await slow.GetContributionAsync(s_validation, new ValidationContext(PortablePath.Root), cancellation.Token), Throws.InstanceOf<OperationCanceledException>());

        Task<string> Run(string script, ProviderDirectory mode = ProviderDirectory.Root)
            => Contribution(new ExecutableInput("test", ["sh", "-c", script], mode, paths), "current");
    }

    [Test]
    public async Task Concurrent_requests_share_one_later_observation()
    {
        var counter = new CountingInput();
        var inputs = new InputSet([new NamedInput("shared", counter, DependsOnValidation: false)]);

        Task<InputObservation>[] requests = [.. Enumerable.Range(0, 20).Select(i => inputs.ObserveAsync(new Validation(new ValidationIdentity($"v{i}")), new ValidationContext(PortablePath.Root), default))];
        await Task.WhenAll(requests);
        int first = counter.Calls;
        await inputs.ObserveAsync(s_validation, new ValidationContext(PortablePath.Root), default);

        Assert.That(first, Is.InRange(1, 3));
        Assert.That(counter.Calls, Is.EqualTo(first + 1), "a later request never gets an earlier value");
        Assert.That(requests.Select(static r => r.Result.Fingerprint).Distinct().Count(), Is.EqualTo(20));
    }

    private static readonly Validation s_validation = new(new ValidationIdentity("v"));

    [Test]
    [Platform("Linux")]
    public void A_device_is_not_read_as_a_file()
        => Assert.That(() => MaterializedTree.Read("/dev", "zero", static mode => mode == true, static _ => false), Unsupported);

    /// <summary>The flag for this has different values on x64 and arm64.</summary>
    [Test]
    [Platform("Linux,MacOsX")]
    public void A_link_that_appears_before_a_file_is_opened_is_not_followed()
    {
        string file = _sandbox.Path("file"), link = _sandbox.Path("link");
        File.WriteAllText(file, "content");
        File.CreateSymbolicLink(link, file);

        Assert.That(() => MaterializedTree.Open(file).Dispose(), Throws.Nothing);
        Assert.That(() => MaterializedTree.Open(link).Dispose(), Throws.InstanceOf<IOException>());
    }

    [Test]
    public void A_shared_observation_reports_a_provider_failure_like_any_other()
    {
        var inputs = new InputSet([new NamedInput("broken", new BrokenInput(), DependsOnValidation: false)]);
        Assert.That(async () => await inputs.ObserveSharedAsync(default), Throws.TypeOf<NotaroException>().With.Property("Code").EqualTo(DiagnosticCodes.InputFailed));
    }

    private sealed class BrokenInput : IInputProvider
    {
        public Task<FingerprintContribution> GetContributionAsync(Validation validation, ValidationContext context, CancellationToken cancellationToken) => throw new IOException("broken");
    }

    private static NUnit.Framework.Constraints.IResolveConstraint Unsupported
        => Throws.TypeOf<NotaroException>().With.Property("Code").EqualTo(DiagnosticCodes.InputUnsupported);

    private static Task<string> Source(string workspace) => Contribution(new GitInput(workspace));

    private static async Task<string> Contribution(IInputProvider provider, string directory = ".")
        => (await provider.GetContributionAsync(s_validation, new ValidationContext(new PortablePath(directory)), default)).Value.GetRawText();

    private string Repository(string name = "repository")
    {
        string path = _sandbox.CreateRepository(name);
        Write(path, "file.txt", "content");
        Commit(path);
        return path;
    }

    /// <summary>Decides whether the user may look into a file or folder.</summary>
    private static void Permit(string path, bool allowed)
    {
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, allowed ? UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute : UnixFileMode.None);
            return;
        }

        // The well-known identifier of everyone. Denying only this much leaves the right to take it back.
        using Process icacls = Process.Start("icacls", allowed ? [path, "/remove:d", "*S-1-1-0"] : [path, "/deny", Directory.Exists(path) ? "*S-1-1-0:(OI)(CI)(RX)" : "*S-1-1-0:(RX)"]);
        icacls.WaitForExit();
        Assert.That(icacls.ExitCode, Is.Zero);
    }

    private static void Link(string repository, string path, string target) => File.CreateSymbolicLink(Path.Combine(repository, path), target);

    private sealed class CountingInput : IInputProvider
    {
        public int Calls;

        public async Task<FingerprintContribution> GetContributionAsync(Validation validation, ValidationContext context, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref Calls);
            await Task.Delay(50, cancellationToken);
            return new FingerprintContribution(Json.CanonicalJson.Parse("1"), new ProviderProvenance("test", "1"));
        }
    }
}