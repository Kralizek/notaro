namespace Notaro.Configuration;

internal static class PhysicalPath
{
    /// <summary>The path without symbolic links, so that equal directories have equal names.</summary>
    public static string Resolve(string path)
    {
        string full = Path.GetFullPath(path);
        string current = Path.GetPathRoot(full)!;
        int links = 0;
        var rest = new Stack<string>(Split(full[current.Length..]).Reverse());
        while (rest.TryPop(out string? segment))
        {
            string next = Path.Combine(current, segment);
            if (new DirectoryInfo(next).LinkTarget is not { } target)
            {
                current = next;
                continue;
            }

            if (++links > 40)
            {
                throw new NotaroException(DiagnosticCodes.ConfigurationInvalid, $"'{path}' contains too many symbolic links.");
            }

            string resolved = Path.GetFullPath(target, current);
            current = Path.GetPathRoot(resolved)!;
            foreach (string s in Split(resolved[current.Length..]).Reverse())
            {
                rest.Push(s);
            }
        }

        return Path.TrimEndingDirectorySeparator(current);

        static string[] Split(string value) => value.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries);
    }

    public static bool Contains(string directory, string path)
    {
        string relative = Path.GetRelativePath(directory, path);
        return relative == "." || !(relative == ".." || relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) || Path.IsPathRooted(relative));
    }

    /// <summary>The closest directory at or above <paramref name="start"/> that satisfies <paramref name="predicate"/>.</summary>
    public static string? FindUpward(string start, Func<string, bool> predicate)
    {
        for (string? directory = start; directory is not null; directory = Path.GetDirectoryName(directory))
        {
            if (predicate(directory))
            {
                return directory;
            }
        }

        return null;
    }
}