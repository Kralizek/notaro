using System.Collections.Immutable;
using System.Diagnostics;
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
    private const string Ambiguous = "the command was declared more than once";
    private static readonly Lock s_lock = new();
    private static (NativeSession? Session, string Directory, bool IsAmbiguous, bool IsUnnamed)? s_run;

    [Required]
    public ITaskItem Part { get; set; } = null!;

    /// <summary>A file with everything the launcher needs. Empty when the module runs without it.</summary>
    [Output]
    public string Envelope { get; set; } = "";

    /// <summary>The command that starts the module.</summary>
    public string Command { get; set; } = "";

    public string Arguments { get; set; } = "";

    /// <summary>Of the command, for the launcher to compare with the one that it gets.</summary>
    [Output]
    public string CommandDigest { get; set; } = "";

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

        (NativeSession? session, string directory, bool isAmbiguous, bool isUnnamed) = FindRun(command);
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
        Diagnostic? partial = (command.HasPassedArguments ? "an argument for the test platform" : command.Foreign ?? test.GetPartialReason()) is { } selection ? DotnetDiagnostics.Partial(selection) : null;
        Diagnostic? obstacle = command.NoBuild ? DotnetDiagnostics.NoBuild : IsWatching ? DotnetDiagnostics.Watch
            : session is not null ? session.Obstacle ?? (declared is null ? DotnetDiagnostics.Entry("the project was not declared before the build") : declared.Part != Describe() ? DotnetDiagnostics.Changed : null)
            // The coordinator observed the inputs itself, but only the hook can tell whether the MSBuild server built with the same variables.
            : wrapped && !UsesEnvironment() ? null
            : isAmbiguous ? DotnetDiagnostics.Entry(Ambiguous)
            : isUnnamed ? DotnetDiagnostics.CommandUnknown
            : wrapped ? DotnetDiagnostics.BuilderUnknown
            : DotnetDiagnostics.NotObserved;

        // SDK 11 fails a run in which no test was executed, unless every module ignores that. Evidence exists only for a part
        // that executed tests, so without Notaro this run would have executed some. That argument needs every decision in advance.
        Diagnostic? planObstacle = !test.HasWholeRunVerdict ? null
            : session is not null ? session.PlanObstacle ?? GetExitCodeObstacle()
            : isAmbiguous ? DotnetDiagnostics.NoReuse(DotnetDiagnostics.EntryUnproven, Ambiguous)
            : isUnnamed ? DotnetDiagnostics.PlanUnknown
            : DotnetDiagnostics.PlanMissing;
        bool planned = test.HasWholeRunVerdict && partial is null && planObstacle is null && command.Foreign is null && session!.Parts.Any(static p => p.Reuse);
        if (planned)
        {
            IgnoredExitCodes = string.Join(';', ["8", .. IgnoredExitCode().Matches(test.PlatformArguments).Take(1).Select(static m => m.Groups[1].Value)]);
        }

        bool useful = wrapped || (test.AttestationEnabled && partial is null && obstacle is null);
        ImmutableArray<Diagnostic> reasons = test.AttestationEnabled ? [.. Explain()] : [];
        if (!wrapped)
        {
            foreach (Diagnostic reason in reasons)
            {
                notes.AddWarning(reason.Message);
            }
        }

        if (!useful && !planned)
        {
            return;
        }

        // The module runs with the settings of now, whatever was declared.
        var envelope = new ModuleEnvelope(test.Name, session?.StartupDirectory ?? StartupDirectory, directory, declared is null ? new SessionPart(test.Key, Guid.NewGuid().ToString("N"), Describe(), null, false) : declared with { Part = Describe() },
            useful, partial is not null, obstacle is null, planObstacle is null && (!test.HasWholeRunVerdict || declared?.Reuse == true), test.AllowSkippedTests, wrapped ? reasons : []);
        Envelope = envelope.Write(directory);
        CommandDigest = ModuleCommand.Digest([Command, .. ModuleCommand.Split(Arguments)]);

        IEnumerable<Diagnostic> Explain()
        {
            InvocationDescriptor? invocation = wrapped ? InvocationDescriptor.FromEnvironment() : null;
            if ((partial ?? obstacle) is { } reason)
            {
                yield return reason;
            }
            else if (planObstacle is not null && (session is null ? invocation is { Force: false } : declared!.Reuse))
            {
                yield return planObstacle;
            }
            else if (session is null)
            {
                yield return isUnnamed ? DotnetDiagnostics.ScopeUnnamed : DotnetDiagnostics.ScopeUnknown;
            }

            // Otherwise the entry has told it for all projects.
            foreach (Diagnostic force in declared is null ? DotnetDiagnostics.AboutForce(invocation) : [])
            {
                yield return force;
            }
        }
    }

    /// <summary>
    /// Finds what the entry of this command left before the build. It is stored under the name of this process, because
    /// a concurrent run of the same command may have observed other inputs.
    /// </summary>
    private (NativeSession? Session, string Directory, bool IsAmbiguous, bool IsUnnamed) FindRun(DotnetTestCommand command)
    {
        lock (s_lock)
        {
            if (s_run is { } known)
            {
                return known;
            }

            string directory = NativeSession.CreateDirectory(TestRun.Find()), startup = PhysicalPath.Resolve(StartupDirectory);
            NativeSession? unreadable = null;
            NativeSession[] entries = command.NoBuild ? []
                : [.. ReadSessions(directory, out unreadable).Where(IsOfThisCommand)];
            s_run = unreadable is not null ? (unreadable, directory, false, false) : entries.Length == 1 ? (entries[0], directory, false, false)
                : (null, directory, entries.Length > 1, entries.Length == 0 && !command.NoBuild && HasUnnamed());
            return s_run.Value;

            bool IsOfThisCommand(NativeSession s) => PhysicalPath.Resolve(s.StartupDirectory) == startup && command.IsEntry(s.Entry, StartupDirectory);

            // It may belong to a concurrent run of the same command. Either way, there is a hook.
            bool HasUnnamed()
            {
                try
                {
                    using var own = Process.GetCurrentProcess();
                    return NativeSession.ReadUnnamed(own.StartTime.ToUniversalTime()).Any(IsOfThisCommand);
                }
                catch (Exception e) when (e is NotaroException or IOException or UnauthorizedAccessException)
                {
                    return false;
                }
            }
        }
    }

    /// <summary>The variable takes precedence over arguments, so Notaro cannot add anything to it.</summary>
    private static Diagnostic? GetExitCodeObstacle()
        => Environment.GetEnvironmentVariable("TESTINGPLATFORM_EXITCODE_IGNORE") is { Length: > 0 } ignored && !ignored.Split(';').Contains("8")
            ? DotnetDiagnostics.NoReuse(DotnetDiagnostics.ReuseUnsafe, "TESTINGPLATFORM_EXITCODE_IGNORE is set") : null;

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