using Notaro.Configuration;
using Notaro.Processes;

namespace Notaro.Invocations;

internal static class Attester
{
    public const string Variable = "NOTARO_ATTESTER";

    /// <summary>Who is recorded as the source of new evidence. It is a claim, not an authenticated identity.</summary>
    public static async Task<string> ResolveAsync(string workspaceRoot, CancellationToken cancellationToken)
    {
        if (Read(Variable) is { } configured)
        {
            return configured;
        }

        if (ConfigurationResolver.FindGitRoot(workspaceRoot) is { } repository)
        {
            if (Read("GIT_AUTHOR_NAME") is { } author)
            {
                return author;
            }

            string name = (await new GitCli(repository).TryRunAsync(["config", "user.name"], cancellationToken).ConfigureAwait(false)).OutputText.Trim();
            if (name.Length > 0)
            {
                return name;
            }
        }

        return Environment.UserName is { Length: > 0 } user ? user : "unknown";
    }

    private static string? Read(string variable) => Environment.GetEnvironmentVariable(variable)?.Trim() is { Length: > 0 } value ? value : null;
}