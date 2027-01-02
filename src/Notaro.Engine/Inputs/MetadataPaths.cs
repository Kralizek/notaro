using System.Collections.Immutable;
using System.Text;

using Notaro.Configuration;
using Notaro.Processes;
using Notaro.Storage;

namespace Notaro.Inputs;

/// <summary>
/// Where Notaro and Git keep their own data below one workspace root, found from the actual repositories and not by the names of
/// folders. Pointers of Git are only read to find such a place. They never add anything to a snapshot.
/// </summary>
internal sealed class MetadataPaths
{
    private const string GitEntry = ".git";
    private readonly string _root;
    private readonly List<string> _notaro = [], _git = [];
    private int _endpoints;

    /// <param name="userData">What Notaro keeps for the user, normally <see cref="UserData.Directories"/>.</param>
    public MetadataPaths(string root, ImmutableArray<string> userData)
    {
        _root = root;
        foreach (string directory in userData)
        {
            if (Path.IsPathRooted(directory))
            {
                Add(_notaro, Resolve(directory));
            }
        }

        // The repository of the workspace can be above the root, and its Git directory anywhere.
        if (ConfigurationResolver.FindGitRoot(root) is { } repository && AddRepository(Path.Combine(repository, GitEntry)) is var (directoryOfGit, common))
        {
            Add(_git, directoryOfGit);
            Add(_git, common);
        }
    }

    /// <summary>Evidence, its locks and the refs of its synchronization, and what running processes of Notaro need.</summary>
    public bool IsNotaro(string path)
    {
        // Another input can start a service while the files are listed.
        for (ImmutableArray<string> endpoints = LocalSocket.Directories; _endpoints < endpoints.Length; _endpoints++)
        {
            Add(_notaro, Resolve(endpoints[_endpoints]));
        }

        return Covers(_notaro, path);
    }

    /// <summary>The Git directory of the workspace, which need not have the name that Git reserves.</summary>
    public bool IsGitDirectory(string path) => Covers(_git, path);

    /// <summary>Whether Git finds its data through this entry. Where the case of names does not matter, '.GIT' is such an entry too.</summary>
    public static bool IsGitEntry(FileSystemInfo item)
        => item.Name.Equals(GitEntry, StringComparison.OrdinalIgnoreCase) && SpellingOf(Path.GetDirectoryName(item.FullName)!, GitEntry) == item.Name;

    /// <summary>Notes what Notaro keeps in the repository of a <c>.git</c> entry. Returns its Git directory and the common one.</summary>
    public (string Directory, string Common)? AddRepository(string entry)
    {
        if (FindGitDirectory(entry) is not var (directory, common))
        {
            return null;
        }

        foreach (string owned in (string[])["notaro", "refs/notaro", "logs/refs/notaro"])
        {
            Add(_notaro, Path.Combine(common, owned));
        }

        return (directory, common);
    }

    private void Add(List<string> paths, string? directory)
    {
        // Something that contains the workspace does not hide it.
        if (directory is not null && PhysicalPath.Contains(_root, directory) && Path.GetRelativePath(_root, directory) is var relative && relative != ".")
        {
            // As the folders are listed, so that exact comparisons suffice. Whether case matters can differ from volume to volume.
            string current = _root;
            var names = new List<string>();
            foreach (string name in relative.Split(Path.DirectorySeparatorChar))
            {
                names.Add(SpellingOf(current, name));
                current = Path.Combine(current, names[^1]);
            }

            paths.Add(string.Join('/', names));
        }
    }

    /// <summary>The name on disk of what the system finds under this one.</summary>
    private static string SpellingOf(string directory, string name)
    {
        try
        {
            if (!Path.Exists(Path.Combine(directory, name)))
            {
                return name;
            }

            string? other = null;
            foreach (string path in Directory.EnumerateFileSystemEntries(directory))
            {
                string listed = Path.GetFileName(path);
                if (listed == name)
                {
                    return name;
                }

                other = PathCollision.Key(listed).Equals(PathCollision.Key(name), StringComparison.OrdinalIgnoreCase) ? listed : other;
            }

            return other ?? name;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return name;
        }
    }

    private static bool Covers(List<string> directories, string path)
        => directories.Exists(d => path.StartsWith(d, StringComparison.Ordinal) && (path.Length == d.Length || path[d.Length] == '/'));

    /// <summary>Null if it is no repository. Then nothing but the entry itself is metadata.</summary>
    private static (string Directory, string Common)? FindGitDirectory(string entry)
    {
        try
        {
            string directory = PhysicalPath.Resolve(entry);
            if (!Directory.Exists(directory))
            {
                const string Pointer = "gitdir: ";
                if (ReadLine(directory) is not { } line || !line.StartsWith(Pointer, StringComparison.Ordinal))
                {
                    return null;
                }

                directory = PhysicalPath.Resolve(Path.GetFullPath(line[Pointer.Length..], Path.GetDirectoryName(entry)!));
            }

            string common = ReadLine(Path.Combine(directory, "commondir")) is { } target ? PhysicalPath.Resolve(Path.GetFullPath(target, directory)) : directory;

            // A pointer to anything else must not hide files of the consumer.
            return File.Exists(Path.Combine(directory, "HEAD")) && Directory.Exists(Path.Combine(common, "objects")) && Directory.Exists(Path.Combine(common, "refs"))
                ? (directory, common)
                : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or NotaroException)
        {
            // Git cannot use it either, so no store is there.
            return null;
        }
    }

    private static string? Resolve(string directory)
    {
        try
        {
            return PhysicalPath.Resolve(directory);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotaroException)
        {
            return null;
        }
    }

    private static string? ReadLine(string path)
    {
        if (!File.Exists(path))
        {
            return null;
        }

        using FileStream stream = MaterializedTree.Open(path);
        byte[] bytes = new byte[32 * 1024];
        int length = stream.ReadAtLeast(bytes, bytes.Length, throwOnEndOfStream: false);
        return Encoding.UTF8.GetString(bytes, 0, length).TrimEnd('\r', '\n');
    }
}