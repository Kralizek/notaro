using System.Collections.Immutable;

using Microsoft.Build.Framework;

using Notaro.Configuration;
using Notaro.Invocations;
using Notaro.Native;

using MSBuildTask = Microsoft.Build.Utilities.Task;

namespace Notaro.Build;

/// <summary>A task that never fails a build. Whatever goes wrong in Notaro, the tests run as they would without it.</summary>
public abstract class NativeTask : MSBuildTask
{
    public string StartupDirectory { get; set; } = "";

    /// <summary>VSTest's own identification of one <c>dotnet test</c>. MTP has none.</summary>
    public string CorrelationId { get; set; } = "";

    private protected IReadOnlyDictionary<string, string> GlobalProperties => BuildEngine6.GetGlobalProperties();

    /// <summary>Under <c>dotnet watch</c>, a session does not end with a build.</summary>
    private protected static bool IsWatching => Environment.GetEnvironmentVariable("DOTNET_WATCH") == "1";

    /// <summary>In SDK 11, one process builds for one command after another.</summary>
    internal static bool IsServer { get; } = Environment.GetCommandLineArgs().Any(static a => a.TrimStart('-', '/').ToUpperInvariant() is "NODEMODE:8" or "NODEMODE:OUTOFPROCSERVERNODE");

    public sealed override bool Execute()
    {
        try
        {
            // MSBuild gives its nodes a synchronization context of their own.
            Task.Run(RunAsync).GetAwaiter().GetResult();
        }
        catch (Exception e)
        {
            // Not a warning: -warnaserror would turn it into a failure.
            Report($"no evidence is used or recorded: {e.Message}");
        }

        return true;
    }

    /// <summary>True when variables are inputs, so the build must be proven to use the observed values.</summary>
    private protected bool UsesEnvironment()
    {
        WorkspaceConfiguration configuration = InvocationDescriptor.FromEnvironment() is { } invocation
            ? ConfigurationResolver.Resolve(invocation.WorkingDirectory, invocation.ConfigurationPath, invocation.Root) : ConfigurationResolver.Resolve(StartupDirectory);
        return configuration.Inputs.Values.Any(static i => i.Kind == "environment");
    }

    /// <param name="unreadable">A session whose obstacle is that the real ones cannot be read, or null.</param>
    private protected ImmutableArray<NativeSession> ReadSessions(string directory, out NativeSession? unreadable)
    {
        try
        {
            unreadable = null;
            return NativeSession.ReadAll(directory);
        }
        catch (NotaroException e)
        {
            unreadable = new NativeSession("", StartupDirectory, DotnetDiagnostics.Failure(e), null, []);
            return [];
        }
    }

    private protected abstract Task RunAsync();

    private protected virtual void Report(string text) => Log.LogMessage(MessageImportance.High, "Notaro: " + text);
}