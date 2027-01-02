using System.Diagnostics;

using Notaro.Configuration;

namespace Notaro.Engine.IntegrationTests;

/// <summary>Disposable directory with helpers for real repositories. Personal and system Git configuration is not used.</summary>
internal sealed class GitSandbox : IDisposable
{
    public GitSandbox() => Root = PhysicalPath.Resolve(Directory.CreateTempSubdirectory("notaro-git-").FullName);

    public string Root { get; }

    public string Path(params string[] segments) => System.IO.Path.Combine([Root, .. segments]);

    public string CreateRepository(string name)
    {
        string path = Directory.CreateDirectory(Path(name)).FullName;
        Git(path, "init", "-q", "-b", "main");
        Configure(path);
        return path;
    }

    public static void Configure(string repository)
    {
        Git(repository, "config", "user.name", "Test Author");
        Git(repository, "config", "user.email", "test@example.invalid");
        Git(repository, "config", "core.autocrlf", "false");
        Git(repository, "config", "protocol.file.allow", "always");
        // A commit starts it in the background, where its lock changes the Git directory for a moment.
        Git(repository, "config", "maintenance.auto", "false");
    }

    public static void Write(string repository, string path, string content)
    {
        string full = System.IO.Path.Combine(repository, path);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(full)!);
        File.WriteAllText(full, content);
    }

    public static void Commit(string repository, string message = "change")
    {
        Git(repository, "add", "-A");
        Git(repository, "commit", "-q", "--allow-empty", "-m", message);
    }

    public static string Git(string directory, params string[] arguments)
    {
        (int exitCode, string output, string error) = TryGit(directory, arguments);
        return exitCode == 0 ? output : throw new InvalidOperationException($"git {string.Join(' ', arguments)}: {error}");
    }

    public static (int ExitCode, string Output, string Error) TryGit(string directory, params string[] arguments)
    {
        var start = new ProcessStartInfo("git") { WorkingDirectory = directory, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (string argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        using Process process = Process.Start(start)!;
        Task<string> error = process.StandardError.ReadToEndAsync();
        string output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        return (process.ExitCode, output, error.Result);
    }

    /// <summary>Git marks objects read-only, which stops deletion on Windows.</summary>
    public static void MakeWritable(string directory)
    {
        foreach (string file in OperatingSystem.IsWindows() ? Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories) : [])
        {
            File.SetAttributes(file, FileAttributes.Normal);
        }
    }

    public void Dispose()
    {
        MakeWritable(Root);
        for (var waiting = Stopwatch.StartNew(); ;)
        {
            try
            {
                Directory.Delete(Root, recursive: true);
                return;
            }
            catch (IOException) when (OperatingSystem.IsWindows() && waiting.Elapsed < TimeSpan.FromSeconds(5))
            {
                // A process that was just killed uses its folder for another moment.
                Thread.Sleep(50);
            }
        }
    }
}