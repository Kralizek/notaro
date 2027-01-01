using System.Collections.Immutable;

using Microsoft.Build.Framework;

using Notaro.Configuration;
using Notaro.Inputs;
using Notaro.Invocations;
using Notaro.Native;

namespace Notaro.Build;

/// <summary>
/// Runs before anything is built. It announces every test project of a solution or project, observes the inputs, and leaves
/// both to the tasks and processes that run the tests later.
/// </summary>
public sealed class DeclareEntry : NativeTask
{
    public bool IsSolution { get; set; }

    [Required]
    public string Entry { get; set; } = "";

    /// <summary>False when some project could not be evaluated.</summary>
    public bool QuerySucceeded { get; set; } = true;

    public ITaskItem[] Projects { get; set; } = [];

    public ITaskItem[] Described { get; set; } = [];

    public bool NoBuild { get; set; }

    private protected override async Task RunAsync()
    {
        ImmutableArray<PartDescription> tests = PartDescription.ReadTests(Described, GlobalProperties);
        // Without a name, no process that runs a test can know that this observation was made for it.
        string? run = CorrelationId.Length > 0 ? CorrelationId : TestRun.Find();
        if (run is not null && !IsSolution && NativeSession.ReadAll(NativeSession.PathOf(run)).Any(s => tests.All(t => s.Find(t.Key) is not null)))
        {
            // The target frameworks of one project, whose outer build has declared them already.
            return;
        }

        string directory = NativeSession.CreateDirectory(run);
        if (!NativeLink.HasInvocation && tests.Any(static t => !t.IsMtp))
        {
            new UserNotes(directory).PrintAtEnd(BuildEngine4);
        }

        try
        {
            await DeclareAsync(tests, directory).ConfigureAwait(false);
        }
        catch (Exception e)
        {
            // Whoever runs the tests later tells the user, with the reason. This build may not even be visible.
            new NativeSession(PhysicalPath.Resolve(Entry), StartupDirectory, e.Message.TrimEnd('.'), null, []).Write(directory);
        }
    }

    private async Task DeclareAsync(ImmutableArray<PartDescription> tests, string directory)
    {
        NativeLink link = await NativeLink.OpenAsync(StartupDirectory).ConfigureAwait(false);
        await using (link.ConfigureAwait(false))
        {
            string occurrence = Guid.NewGuid().ToString("N");
            var parts = tests.Select((test, i) => (Test: test, Id: $"{occurrence}/{i}", Part: test.ToPart(link.Root))).ToImmutableArray();
            string? obstacle = GetObstacle(tests);
            bool complete = IsWholeInvocation(link.Invocation) && QuerySucceeded && GetSilentProjects().IsEmpty;

            // A descriptor asks for an observation now. Too late, it would describe other inputs than those that were built.
            IReadOnlyDictionary<string, (bool Reuse, InputObservation? Captured)> planned = await link.DeclareAsync(complete,
                parts.Select(p => (p.Id, obstacle is null ? p.Part : null))).ConfigureAwait(false);
            string? planObstacle = !QuerySucceeded || !GetSilentProjects().IsEmpty ? "not every project of the run could be examined"
                : tests.FirstOrDefault(static t => !t.IsInstrumented) is { } foreign ? $"{foreign.Name} does not use Notaro"
                : tests.Any(static t => SetsExitCodePolicy(t.Project)) ? "a launch profile sets TESTINGPLATFORM_EXITCODE_IGNORE"
                : null;
            new NativeSession(PhysicalPath.Resolve(Entry), StartupDirectory, obstacle, planObstacle,
                [.. parts.Select(p => new SessionPart(p.Test.Key, p.Id, p.Part, planned.GetValueOrDefault(p.Id).Captured, planned.GetValueOrDefault(p.Id).Reuse))]).Write(directory);
        }
    }

    /// <summary>Why an observation made now does not prove what the tests will run, or null.</summary>
    private string? GetObstacle(ImmutableArray<PartDescription> tests)
    {
        if (NoBuild || IsWatching)
        {
            return NoBuild ? "'--no-build' does not show which inputs the tests were built from" : "'dotnet watch' is not supported";
        }

        if (IsServer && UsesEnvironment())
        {
            // Its worker processes can keep the variables of an earlier command. Then the tests are built with other values than those observed here.
            return "the MSBuild server may build with the environment variables of an earlier command. To use an 'environment' input, set DOTNET_CLI_USE_MSBUILD_SERVER=0";
        }

        DotnetTestCommand? command = DotnetTestCommand.OfThisProcess ?? DotnetTestCommand.OfCorrelation(CorrelationId)
            ?? (NativeLink.HasInvocation && InvocationDescriptor.FromEnvironment() is { } invocation && IsSameDirectory(invocation.WorkingDirectory) ? DotnetTestCommand.OfInvocation(invocation.Arguments) : null);
        return command is not null ? command.IsEntry(Entry, StartupDirectory) ? null : "the project is only a part of what is built, and something may have been built before it"
            // An MTP module is compared with the command when it is prepared for its launch, which happens in the CLI process.
            : IsSolution || tests.All(static t => t.IsMtp) ? null : "the project is not proven to be all that is built. Use a solution with the Notaro.Build hook, or 'notaro run'";
    }

    private bool UsesEnvironment()
    {
        WorkspaceConfiguration configuration = InvocationDescriptor.FromEnvironment() is { } invocation
            ? ConfigurationResolver.Resolve(invocation.WorkingDirectory, invocation.ConfigurationPath, invocation.Root) : ConfigurationResolver.Resolve(StartupDirectory);
        return configuration.Inputs.Values.Any(static i => i.Kind == "environment");
    }

    /// <summary>True only if the explicit invocation wraps this command itself, not a script that contains it.</summary>
    private bool IsWholeInvocation(InvocationDescriptor? invocation)
        => invocation is not null && IsSameDirectory(invocation.WorkingDirectory) && DotnetTestCommand.OfInvocation(invocation.Arguments) is { Foreign: null } command && command.IsEntry(Entry, StartupDirectory);

    private bool IsSameDirectory(string directory) => PhysicalPath.Resolve(directory) == PhysicalPath.Resolve(StartupDirectory);

    private ImmutableArray<string> GetSilentProjects()
    {
        HashSet<string> answered = [.. Described.Select(static d => d.GetMetadata("Project"))];
        return [.. Projects.Select(static p => p.GetMetadata("FullPath")).Where(p => !answered.Contains(p))];
    }

    private static bool SetsExitCodePolicy(string project)
    {
        string path = Path.Combine(Path.GetDirectoryName(project)!, "Properties", "launchSettings.json");
        return File.Exists(path) && File.ReadAllText(path).Contains("TESTINGPLATFORM_EXITCODE_IGNORE", StringComparison.OrdinalIgnoreCase);
    }
}