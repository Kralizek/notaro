using System.Collections.Immutable;
using System.Text.RegularExpressions;

using Microsoft.Build.Framework;

using Notaro.Configuration;
using Notaro.Invocations;
using Notaro.Native;

namespace Notaro.Build;

/// <summary>
/// Puts the launcher in front of an MTP module. The SDK runs this target inside the CLI process, so the exact command is known
/// here, but the arguments that the SDK appends are not. The launcher sees those and begins the part.
/// </summary>
public sealed partial class PrepareModule : NativeTask
{
    private static readonly Lock s_lock = new();
    private static (NativeSession? Session, string Directory, string? Obstacle)? s_run;

    [Required]
    public ITaskItem Part { get; set; } = null!;

    /// <summary>A file with everything the launcher needs. Empty when the module runs without it.</summary>
    [Output]
    public string Envelope { get; set; } = "";

    /// <summary>For the SDK only. The module never receives it.</summary>
    [Output]
    public string IgnoredExitCodes { get; set; } = "";

    private protected override async Task RunAsync()
    {
        var test = new PartDescription(Part, GlobalProperties);
        if (DotnetTestCommand.OfThisProcess is not { } command)
        {
            // 'dotnet run' uses the same target. Whoever starts a module that way wants it to run, but it is no silence either.
            if (NativeLink.HasInvocation)
            {
                NativeLink announcement = await NativeLink.OpenAsync(StartupDirectory).ConfigureAwait(false);
                await using (announcement.ConfigureAwait(false))
                {
                    await announcement.DeclareAsync(complete: false, []).ConfigureAwait(false);
                }
            }

            return;
        }

        (NativeSession? session, string directory, string? noSession) = FindRun(command);
        SessionPart? declared = session?.Find(test.Key);
        bool wrapped = NativeLink.HasInvocation;
        var notes = new UserNotes(directory);
        if (!wrapped)
        {
            // First of all, so that whatever fails below is told as well.
            notes.PrintAtEnd(null);
        }

        // Not before it is needed: the obstacle of a session may be that there is no valid configuration.
        ValidationPart Describe() => test.ToPart(wrapped ? InvocationDescriptor.FromEnvironment()!.Root : ConfigurationResolver.Resolve(StartupDirectory).Root);
        string? partial = command.HasPassedArguments ? "arguments for the test platform" : command.Foreign ?? test.GetPartialReason();
        string? obstacle = command.NoBuild ? "'--no-build' does not show which inputs the tests were built from" : IsWatching ? "'dotnet watch' is not supported"
            : session is not null ? session.Obstacle ?? (declared is null ? "the project was not declared before the build" : declared.Part != Describe() ? PartDescription.Changed : null)
            // The coordinator observed the inputs itself, but only the hook can tell whether the MSBuild server built with the same variables.
            : wrapped && !UsesEnvironment() ? null : noSession;

        // SDK 11 fails a run in which no test was executed, unless every module ignores that. Evidence exists only for a part
        // that executed tests, so without Notaro this run would have executed some. That argument needs every decision in advance.
        string? planObstacle = !test.HasWholeRunVerdict ? null : session is null ? noSession ?? "the modules of the run are not known" : session.PlanObstacle ?? GetExitCodeObstacle();
        bool planned = test.HasWholeRunVerdict && partial is null && planObstacle is null && command.Foreign is null && session!.Parts.Any(static p => p.Reuse);
        if (planned)
        {
            IgnoredExitCodes = string.Join(';', ["8", .. IgnoredExitCode().Matches(test.PlatformArguments).Take(1).Select(static m => m.Groups[1].Value)]);
        }

        bool useful = wrapped || (test.AttestationEnabled && partial is null && obstacle is null);
        if (!wrapped && test.AttestationEnabled && partial is null && (obstacle ?? (declared?.Reuse == true ? planObstacle : null)) is { } reason)
        {
            notes.AddWarning(obstacle is null ? $"evidence exists but is not used, because {reason}." : $"no evidence is used or recorded, because {reason}.");
        }

        if (!useful && !planned)
        {
            return;
        }

        // The module runs with the settings of now, whatever was declared.
        var envelope = new ModuleEnvelope(test.Name, session?.StartupDirectory ?? StartupDirectory, directory, declared is null ? new SessionPart(test.Key, Guid.NewGuid().ToString("N"), Describe(), null, false) : declared with { Part = Describe() },
            useful, partial is not null, obstacle is null, planObstacle is null && (!test.HasWholeRunVerdict || declared?.Reuse == true), test.AllowSkippedTests);
        Envelope = envelope.Write(directory);
    }

    /// <summary>
    /// Finds what the entry of this command left before the build. It is stored under the name of this process, because
    /// a concurrent run of the same command may have observed other inputs.
    /// </summary>
    private (NativeSession? Session, string Directory, string? Obstacle) FindRun(DotnetTestCommand command)
    {
        lock (s_lock)
        {
            if (s_run is { } known)
            {
                return known;
            }

            string directory = NativeSession.CreateDirectory(TestRun.Find()), startup = PhysicalPath.Resolve(StartupDirectory);
            NativeSession[] entries = command.NoBuild ? []
                : [.. NativeSession.ReadAll(directory).Where(s => PhysicalPath.Resolve(s.StartupDirectory) == startup && command.IsEntry(s.Entry, StartupDirectory))];
            s_run = entries.Length == 1 ? (entries[0], directory, null)
                : (null, directory, entries.Length > 0 ? "the command was declared more than once" : "the inputs were not observed before the build by this command. Import Notaro.Build in Directory.Solution.targets");
            return s_run.Value;
        }
    }

    /// <summary>The variable takes precedence over arguments, so Notaro cannot add anything to it.</summary>
    private static string? GetExitCodeObstacle()
        => Environment.GetEnvironmentVariable("TESTINGPLATFORM_EXITCODE_IGNORE") is { Length: > 0 } ignored && !ignored.Split(';').Contains("8") ? "TESTINGPLATFORM_EXITCODE_IGNORE is set" : null;

    private protected override void Report(string text)
    {
        if (s_run is { } run && !NativeLink.HasInvocation && new UserNotes(run.Directory) is { WillBePrinted: true } notes)
        {
            notes.AddWarning(text);
        }
        else
        {
            base.Report(text);
        }
    }

    [GeneratedRegex("--ignore-exit-code[ =:]+\"?([\\d;]+)", RegexOptions.CultureInvariant)]
    private static partial Regex IgnoredExitCode();
}