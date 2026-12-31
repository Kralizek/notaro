using System.Diagnostics;
using System.Text.RegularExpressions;

namespace Notaro.Processes;

/// <summary>
/// The Git executable, always addressed to one repository. Variables that Git sets for hooks are removed, because they would
/// silently redirect commands to another repository or index.
/// </summary>
internal sealed partial class GitCli(string directory)
{
    private static readonly string[] s_repositoryVariables =
    [
        "GIT_DIR", "GIT_WORK_TREE", "GIT_INDEX_FILE", "GIT_COMMON_DIR", "GIT_PREFIX", "GIT_OBJECT_DIRECTORY",
        "GIT_ALTERNATE_OBJECT_DIRECTORIES", "GIT_NAMESPACE", "GIT_CEILING_DIRECTORIES", "GIT_LITERAL_PATHSPECS", "GIT_GLOB_PATHSPECS",
        "GIT_NOGLOB_PATHSPECS", "GIT_ICASE_PATHSPECS", "GIT_SHALLOW_FILE", "GIT_GRAFT_FILE", "GIT_REPLACE_REF_BASE",
    ];

    public string Directory => directory;

    /// <summary>Runs Git and fails unless it succeeds.</summary>
    public async Task<ProcessResult> RunAsync(IReadOnlyList<string> arguments, CancellationToken cancellationToken, ReadOnlyMemory<byte> input = default, IReadOnlyDictionary<string, string>? environment = null)
    {
        ProcessResult result = await TryRunAsync(arguments, cancellationToken, input, environment).ConfigureAwait(false);
        return result.ExitCode == 0
            ? result
            : throw new NotaroException(DiagnosticCodes.GitFailed, $"git {arguments[0]} failed with exit code {result.ExitCode}: {Describe(result)}");
    }

    public Task<ProcessResult> TryRunAsync(IReadOnlyList<string> arguments, CancellationToken cancellationToken, ReadOnlyMemory<byte> input = default, IReadOnlyDictionary<string, string>? environment = null)
    {
        ProcessStartInfo start = ProcessRunner.CreateStartInfo(["git", "-c", "core.quotePath=false", "-c", "core.fsmonitor=false", "-c", "core.hooksPath=/dev/null", .. arguments], directory);
        foreach (string variable in s_repositoryVariables)
        {
            start.Environment.Remove(variable);
        }

        // Messages are matched in a few places, and nobody can answer a prompt.
        start.Environment["LC_ALL"] = "C";

        // A local replacement or graft shows another history and other content than the remote has.
        start.Environment["GIT_NO_REPLACE_OBJECTS"] = "1";
        start.Environment["GIT_GRAFT_FILE"] = "/dev/null";
        start.Environment["GIT_TERMINAL_PROMPT"] = "0";
        start.Environment["GIT_OPTIONAL_LOCKS"] = "0";
        foreach ((string name, string value) in environment ?? new Dictionary<string, string>())
        {
            start.Environment[name] = value;
        }

        return ProcessRunner.RunAsync(start, input, cancellationToken);
    }

    /// <summary>Git's message without credentials that a remote URL may contain.</summary>
    public static string Describe(ProcessResult result) => UrlCredentials().Replace(result.Error.Trim(), "://***@");

    [GeneratedRegex(@"://[^/@\s]+@", RegexOptions.CultureInvariant)]
    private static partial Regex UrlCredentials();
}