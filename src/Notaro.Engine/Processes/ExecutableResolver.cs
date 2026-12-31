namespace Notaro.Processes;

/// <summary>Finds the file to start. Relative paths belong to the working directory of the new process, not to Notaro's.</summary>
internal static class ExecutableResolver
{
    public static string Resolve(string executable, string workingDirectory)
    {
        if (executable.Contains('/', StringComparison.Ordinal) || executable.Contains(Path.DirectorySeparatorChar, StringComparison.Ordinal))
        {
            string path = Path.GetFullPath(executable, workingDirectory);
            return OperatingSystem.IsWindows() ? WithExtension(path) ?? path : path;
        }

        // Windows only appends ".exe" by itself, which misses npm.cmd and similar shims.
        return OperatingSystem.IsWindows() && !Path.HasExtension(executable)
            ? (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(directory => WithExtension(Path.Combine(directory, executable))).FirstOrDefault(static p => p is not null) ?? executable
            : executable;
    }

    private static string? WithExtension(string path) => Path.HasExtension(path) && File.Exists(path) ? path
        : (Environment.GetEnvironmentVariable("PATHEXT") ?? ".COM;.EXE;.BAT;.CMD").Split(';', StringSplitOptions.RemoveEmptyEntries)
            .Select(extension => path + extension).FirstOrDefault(File.Exists);
}