using System.Collections.Immutable;
using System.Text;

using Notaro.Configuration;
using Notaro.Inputs;
using Notaro.Processes;
using Notaro.Storage;

using static Notaro.Engine.IntegrationTests.GitSandbox;

namespace Notaro.Engine.IntegrationTests;

/// <summary>What the filesystem input leaves out: the data of Notaro, Git metadata and the rules of the consumer, in this order.</summary>
[Parallelizable(ParallelScope.All)]
[FixtureLifeCycle(LifeCycle.InstancePerTestCase)]
public sealed class FilesystemInputTests : IDisposable
{
    private readonly GitSandbox _sandbox = new();

    public void Dispose() => _sandbox.Dispose();

    [Test]
    public async Task Git_operations_count_only_if_asked_for()
    {
        string repository = Repository();
        string before = await Fingerprint(repository), metadata = await Fingerprint(repository, includeGitMetadata: true);
        Git(repository, "commit", "-q", "--allow-empty", "-m", "empty");
        Assert.That(await Fingerprint(repository), Is.EqualTo(before));
        Assert.That(metadata, Is.Not.EqualTo(before));
        Assert.That(await Fingerprint(repository, includeGitMetadata: true), Is.Not.EqualTo(metadata));

        string clone = _sandbox.Path("clone");
        Git(_sandbox.Root, "-c", "core.autocrlf=false", "clone", "-q", repository, clone);
        Assert.That(await Fingerprint(clone), Is.EqualTo(before), "a clone");
        string worktree = _sandbox.Path("worktree");
        Git(repository, "worktree", "add", "-q", worktree);
        Assert.That(await Fingerprint(worktree), Is.EqualTo(before), "a linked worktree, whose '.git' is a file");
        Assert.That(await Fingerprint(worktree, includeGitMetadata: true), Is.Not.EqualTo(before), "the pointer counts, but is not followed");

        Write(repository, "a.txt", "edited");
        Assert.That(await Fingerprint(repository), Is.Not.EqualTo(before));
    }

    [Test]
    public async Task A_rule_cannot_bring_back_metadata()
    {
        string repository = Repository();
        string before = await Fingerprint(repository), metadata = await Fingerprint(repository, includeGitMetadata: true);
        foreach (string owned in (string[])[".git/notaro/store/records/x.json", ".git/refs/notaro/store/accepted/x", ".git/logs/refs/notaro/x"])
        {
            Write(repository, owned, "x");
        }

        Assert.That(await Fingerprint(repository, false, "!.git", "!/.git/**", "!notaro"), Is.EqualTo(before));
        Assert.That(await Fingerprint(repository, true, "!/.git/notaro/", "!notaro", "!/.git/**"), Is.EqualTo(metadata));
        Assert.That(await Fingerprint(repository, true, "/.git/"), Is.EqualTo(before), "but a rule can leave out Git metadata that is asked for");
    }

    /// <summary>The exclusion itself, with folders that the test chooses.</summary>
    [Test]
    public async Task Data_of_the_user_in_the_workspace_never_counts([Values] bool includeGitMetadata)
    {
        string root = Repository();
        ImmutableArray<string> owned = [Path.Combine(root, "data", "notaro", "stores"), Path.Combine(root, "data", "notaro", "sessions")];
        string before = await Observe();
        foreach (string path in (string[])["data/notaro/stores/a/records/x.json", "data/notaro/sessions/b/session.json"])
        {
            Write(root, path, "x");
            Assert.That(await Observe(), Is.EqualTo(before), path);
            Assert.That(await Observe("!data", "!/data/**", "!notaro/", "!*.json"), Is.EqualTo(before), path + " cannot be included");
        }

        foreach (string path in (string[])["data/notaro/other/x", "data/notaro/stores2", "notaro/stores/x"])
        {
            Write(root, path, "x");
            string after = await Observe();
            Assert.That(after, Is.Not.EqualTo(before), path + " belongs to the consumer");
            before = after;
        }

        Task<string> Observe(params string[] ignore) => Fingerprint(new FilesystemInput(root, new IgnoreRules([.. ignore], "ignore"), includeGitMetadata, owned));
    }

    /// <summary>Where the folders really are on this system. Nothing is written there.</summary>
    [Test]
    public void The_actual_folders_of_notaro_are_found()
    {
        string data = PhysicalPath.Resolve(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify));
        Assert.That(Path.IsPathRooted(data));
        var paths = new MetadataPaths(data, UserData.Directories);
        Assert.That((bool[])[paths.IsNotaro("notaro/stores/x"), paths.IsNotaro("notaro/sessions/x")], Is.All.True);
        Assert.That((bool[])[paths.IsNotaro("notaro"), paths.IsNotaro("notaro/other"), paths.IsNotaro("stores/x")], Is.All.False);

        using var socket = new LocalSocket("test");
        string temporary = PhysicalPath.Resolve(Path.GetTempPath()), name = Path.GetFileName(socket.DirectoryPath);
        paths = new MetadataPaths(temporary, []);
        Assert.That((bool[])[paths.IsNotaro(name + "/s"), paths.IsNotaro("notaro-test-other/s")], Is.EqualTo((bool[])[true, false]));
        using var later = new LocalSocket("test");
        Assert.That(paths.IsNotaro(Path.GetFileName(later.DirectoryPath) + "/s"), "an endpoint that appears during the observation");
    }

    [Test]
    public async Task Names_alone_do_not_make_a_file_metadata()
    {
        string root = Repository();
        foreach (string path in (string[])["notaro/stores/x", "refs/notaro/x", "src/notaro/records/x.json", ".github/x", ".gitignore", "x.git/HEAD"])
        {
            string before = await Fingerprint(root);
            Write(root, path, "x");
            Assert.That(await Fingerprint(root), Is.Not.EqualTo(before), path);
        }
    }

    [Test]
    public async Task A_git_directory_elsewhere_in_the_workspace_is_found()
    {
        string root = Repository();
        string before = await Fingerprint(root);
        Git(root, "init", "-q", "--separate-git-dir", Path.Combine(root, "storage"));
        Assert.That(File.Exists(Path.Combine(root, ".git")));
        Assert.That(await Fingerprint(root), Is.EqualTo(before));

        string metadata = await Fingerprint(root, includeGitMetadata: true);
        Write(root, "storage/notaro/x", "x");
        Assert.That(await Fingerprint(root), Is.EqualTo(before));
        Assert.That(await Fingerprint(root, includeGitMetadata: true), Is.EqualTo(metadata));
    }

    [Test]
    public async Task The_case_of_metadata_counts_as_the_volume_decides()
    {
        string root = Repository();
        Git(root, "init", "-q", "--separate-git-dir", Path.Combine(root, "storage"));
        string before = await Fingerprint(root);
        bool sensitive = !Directory.Exists(Path.Combine(root, "STORAGE"));
        Write(root, "STORAGE/x", "x");
        Assert.That(await Fingerprint(root), sensitive ? Is.Not.EqualTo(before) : Is.EqualTo(before), "a folder that differs only in case");

        string nested = _sandbox.CreateRepository("repository/nested");
        before = await Fingerprint(root);
        string metadata = await Fingerprint(root, includeGitMetadata: true);
        Directory.Move(Path.Combine(nested, ".git"), Path.Combine(nested, "moved"));
        Directory.Move(Path.Combine(nested, "moved"), Path.Combine(nested, ".GIT"));
        Assert.That(await Fingerprint(root), sensitive ? Is.Not.EqualTo(before) : Is.EqualTo(before), "'.GIT' is an ordinary name where case matters");
        Assert.That(await Fingerprint(root, includeGitMetadata: true), Is.Not.EqualTo(metadata));
        metadata = await Fingerprint(root, includeGitMetadata: true);
        Write(nested, ".GIT/notaro/x", "x");
        Assert.That(await Fingerprint(root, includeGitMetadata: true), sensitive ? Is.Not.EqualTo(metadata) : Is.EqualTo(metadata));
    }

    [Test]
    public async Task A_git_directory_is_found_in_another_unicode_spelling()
    {
        string root = Repository();
        Git(root, "init", "-q", "--separate-git-dir", Path.Combine(root, "e\u0301"));
        if (!Directory.Exists(Path.Combine(root, "\u00e9")))
        {
            Assert.Ignore("These are two names on this volume.");
        }

        string before = await Fingerprint(root);
        Write(root, ".git", "gitdir: \u00e9\n");
        Assert.That(await Fingerprint(root), Is.EqualTo(before));
        Git(root, "commit", "-q", "--allow-empty", "-m", "empty");
        Assert.That(await Fingerprint(root), Is.EqualTo(before));
    }

    [Test]
    public async Task A_pointer_to_something_else_hides_nothing()
    {
        string root = Directory.CreateDirectory(_sandbox.Path("plain")).FullName;
        Write(root, ".git", "gitdir: source\n");
        string before = await Fingerprint(root);
        Write(root, "source/HEAD", "x");
        Write(root, "source/notaro/x", "x");
        Assert.That(await Fingerprint(root), Is.Not.EqualTo(before));
    }

    [Test]
    public async Task Repositories_below_a_workspace_without_git_are_treated_alike()
    {
        string root = Directory.CreateDirectory(_sandbox.Path("plain")).FullName;
        Write(root, "a.txt", "a");
        string nested = _sandbox.CreateRepository("plain/nested");
        Write(nested, "b.txt", "b");
        Commit(nested);
        string before = await Fingerprint(root);
        Git(nested, "commit", "-q", "--allow-empty", "-m", "empty");
        Assert.That(await Fingerprint(root), Is.EqualTo(before));

        // Its folder is listed before the pointer that leads to it.
        Git(nested, "init", "-q", "--separate-git-dir", Path.Combine(root, "earlier"));
        string moved = await Fingerprint(root);
        Write(root, "earlier/notaro/x", "x");
        Assert.That(await Fingerprint(root), Is.EqualTo(moved), "the data of Notaro in a Git directory elsewhere");
        Write(nested, "b.txt", "edited");
        Assert.That(await Fingerprint(root), Is.Not.EqualTo(moved));
    }

    [Test]
    public async Task A_workspace_inside_a_repository_counts_only_its_own_files()
    {
        string repository = Repository();
        string workspace = Path.Combine(repository, "nested");
        Write(workspace, "b.txt", "b");
        string before = await Fingerprint(workspace);
        Commit(repository);
        Write(repository, "a.txt", "edited");
        Assert.That(await Fingerprint(workspace), Is.EqualTo(before));
        Assert.That(await Fingerprint(workspace, includeGitMetadata: true), Is.EqualTo(before), "metadata above the root is out of scope");
        Write(workspace, "b.txt", "edited");
        Assert.That(await Fingerprint(workspace), Is.Not.EqualTo(before));
    }

    [Test]
    public async Task Gitignore_files_are_ordinary_files()
    {
        string repository = Repository();
        Write(repository, ".gitignore", "*.log\n");
        string before = await Fingerprint(repository);
        Write(repository, "x.log", "x");
        Assert.That(await Fingerprint(repository), Is.Not.EqualTo(before));
        Assert.That(await Fingerprint(repository, false, "*.log"), Is.EqualTo(before));
    }

    [Test]
    public void Rules_and_metadata_do_not_weaken_the_check_of_links()
    {
        string repository = Repository();
        Write(repository, "bin/x", "x");
        foreach ((string target, string[] ignore) in (ReadOnlySpan<(string, string[])>)[(".git/HEAD", ["!.git"]), ("bin/x", ["bin/"])])
        {
            File.Delete(Path.Combine(repository, "link"));
            File.CreateSymbolicLink(Path.Combine(repository, "link"), target);
            Assert.That(async () => await Fingerprint(repository, false, ignore), Throws.TypeOf<NotaroException>().With.Property("Code").EqualTo(DiagnosticCodes.InputUnsupported), target);
        }
    }

    [Test]
    public void Random_rules_select_what_git_selects()
    {
        string[] names = ["a", "b", "ab", "a b", "a.log", "[a]", "!a", "#a", "-", "A1", .. (string[])(OperatingSystem.IsWindows() ? [] : ["\u00e9"])]; // The output of Git is not read as UTF-8 there.
        string root = _sandbox.CreateRepository("random");
        Git(root, "config", "core.ignoreCase", "false");
        string[] folders = ["", "a/", "b/", "ab/", "a/b/", "a/a/", "b/a b/", "a/b/a/"];
        foreach (string path in folders.SelectMany(f => names.Select(n => f + n)).Where(p => !folders.Contains(p + "/")))
        {
            Write(root, path, "x");
        }

        string[] files = List([]);
        Assert.That(files, Has.Length.GreaterThan(70));
        string[] parts = ["a", "b", "ab", "log", ".", "*", "?", "[ab]", "[!a]", "[^b-z]", "[]a-]", "[[:alpha:]]", "[[:space:][:digit:]]", "\\!", "\\#", "\\[", "#", "!", " ", "\u00e9", "-", "1"];
        // A fixed seed: a failure repeats.
        var random = new Random(82);
        for (int i = 0; i < 150;)
        {
            string[] patterns = [.. Enumerable.Range(0, random.Next(1, 6)).Select(_ => Pattern())];
            IgnoreRules rules;
            try
            {
                rules = new IgnoreRules([.. patterns], "ignore");
            }
            catch (NotaroException)
            {
                continue;
            }

            i++;
            Assert.That(files.Where(f => !IsLeftOut(rules, f)), Is.EqualTo(List(patterns)), string.Join('\n', patterns));
        }

        string Pattern() => (random.Next(4) == 0 ? "!" : "") + (random.Next(4) == 0 ? "/" : "")
            + string.Join('/', Enumerable.Range(0, random.Next(1, 4)).Select(_ => random.Next(4) == 0 ? "**" : string.Concat(Enumerable.Range(0, random.Next(1, 4)).Select(_ => parts[random.Next(parts.Length)]))))
            + (random.Next(4) == 0 ? "/" : "");

        string[] List(string[] patterns)
        {
            string rules = _sandbox.Path("rules");
            File.WriteAllText(rules, string.Concat(patterns.Select(static p => p + "\n")), new UTF8Encoding(false));
            return [.. Git(root, "ls-files", "-z", "--others", "--exclude-from=" + rules).Split('\0', StringSplitOptions.RemoveEmptyEntries).Order(StringComparer.Ordinal)];
        }

        static bool IsLeftOut(IgnoreRules rules, string path)
        {
            string[] segments = path.Split('/');
            return Enumerable.Range(1, segments.Length).Any(n => rules.IsIgnored(string.Join('/', segments[..n]), directory: n < segments.Length));
        }
    }

    private string Repository()
    {
        string path = _sandbox.CreateRepository("repository");
        Write(path, "a.txt", "a");
        Commit(path);
        return path;
    }

    private static Task<string> Fingerprint(string root, bool includeGitMetadata = false, params string[] ignore)
        => Fingerprint(new FilesystemInput(root, new IgnoreRules([.. ignore], "ignore"), includeGitMetadata));

    private static async Task<string> Fingerprint(FilesystemInput input)
    {
        var validation = new Validation(new ValidationIdentity("v"));
        return (await input.GetContributionAsync(validation, new ValidationContext(PortablePath.Root), CancellationToken.None)).Value.ToString();
    }
}