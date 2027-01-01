using System.Text;

using Microsoft.Build.Framework;

using Notaro.Invocations;
using Notaro.Native;

using Proto = Notaro.Protocols.Invocation.V1;

namespace Notaro.Build;

/// <summary>Decides, after the project was built, whether VSTest must run it.</summary>
public sealed class BeginVSTest : NativeTask
{
    [Required]
    public ITaskItem Part { get; set; } = null!;

    public bool NoBuild { get; set; }

    /// <summary>Whether an ordinary message reaches the user. The terminal logger and quiet verbosity hide it.</summary>
    public bool MessagesVisible { get; set; }

    [Output]
    public bool Reuse { get; set; }

    /// <summary>Where the logger writes its counts, encoded for a logger parameter. Empty when nobody needs them.</summary>
    [Output]
    public string Result { get; set; } = "";

    private protected override async Task RunAsync()
    {
        var test = new PartDescription(Part, GlobalProperties);
        if (!NativeLink.HasInvocation && !test.AttestationEnabled)
        {
            return;
        }

        string directory = NativeSession.PathOf(CorrelationId.Length > 0 ? CorrelationId : Guid.NewGuid().ToString("N"));
        NativeSession? session = ReadSessions(directory, out NativeSession? unreadable).FirstOrDefault(s => s.Parts.IsEmpty || s.Find(test.Key) is not null) ?? unreadable;
        SessionPart? declared = session?.Find(test.Key);
        Diagnostic? partial = test.GetPartialReason() is { } reason ? DotnetDiagnostics.Partial(reason) : null;
        Diagnostic? obstacle = session is not null ? session.Obstacle
            : NoBuild ? DotnetDiagnostics.NoBuild
            : IsWatching ? DotnetDiagnostics.Watch
            : NativeLink.HasInvocation ? null
            : DotnetDiagnostics.NotObserved;
        if (!NativeLink.HasInvocation && (partial ?? obstacle) is { } known)
        {
            // Without an invocation, nothing could be recorded.
            Report(known.Message);
            return;
        }

        var notes = new UserNotes(directory);
        NativeLink link = await NativeLink.OpenAsync(session?.StartupDirectory ?? StartupDirectory).ConfigureAwait(false);
        try
        {
            // VSTest runs with the settings of now, whatever was declared.
            ValidationPart actual = test.ToPart(link.Root);
            if (declared is not null && declared.Part != actual)
            {
                obstacle ??= DotnetDiagnostics.Changed;
            }

            if (!NativeLink.HasInvocation && obstacle is not null)
            {
                await link.DisposeAsync().ConfigureAwait(false);
                Report(obstacle.Message);
                return;
            }

            if (declared is not null)
            {
                link.Restore(declared);
            }

            // An opted-out project needs no other reason. Unknown options can also hide what the command names, so they come first.
            Diagnostic? explanation = partial ?? obstacle ?? (NativeLink.HasInvocation && session is null ? DotnetDiagnostics.ScopeUnknown : null);
            IEnumerable<Diagnostic> reasons = !test.AttestationEnabled ? []
                : [.. explanation is null ? [] : new[] { explanation }, .. declared is null ? DotnetDiagnostics.AboutForce(link.Invocation) : []];
            string partId = declared?.PartId ?? Guid.NewGuid().ToString("N");
            Proto.BeginResponse begun = await link.BeginAsync(partId, actual, partial is not null,
                reuseAllowed: NativeLink.HasInvocation || notes.WillBePrinted || MessagesVisible, evidenceEligible: obstacle is null, reasons).ConfigureAwait(false);
            if (begun.Decision == Proto.ExecutionDecision.Reuse)
            {
                await link.CompleteAsync(new Proto.CompleteRequest { ExecutionId = begun.ExecutionId, Outcome = Proto.ExecutionOutcome.Reused, SuccessAttestationAllowed = false }).ConfigureAwait(false);
                await link.DisposeAsync().ConfigureAwait(false);
                Reuse = true;
                if (notes.WillBePrinted)
                {
                    notes.AddReused(test.Name);
                }
                else
                {
                    Report($"reused evidence for {test.Name}. Its tests were not executed.");
                }

                return;
            }

            StartedSettings described = test.ToStartedSettings();
            string result = Path.Combine(NativeSession.CreateDirectory(Path.GetFileName(directory)), $"result-{Guid.NewGuid():N}.json");
            var execution = new VSTestExecution(link, begun, result, test, described, notes);

            // MSBuild disposes it when the build ends. That is the only notice of a failed test run, because MSBuild runs no
            // later target of the project then. It waits for this before it reports the end of the build.
            BuildEngine4.RegisterTaskObject(result, execution, RegisteredTaskObjectLifetime.Build, allowEarlyCollection: false);
            Result = Convert.ToHexString(Encoding.UTF8.GetBytes(result));
        }
        catch
        {
            await link.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    private protected override void Report(string text)
    {
        var notes = new UserNotes(NativeSession.PathOf(CorrelationId));
        if (CorrelationId.Length > 0 && notes.WillBePrinted)
        {
            notes.AddWarning(text);
        }
        else
        {
            base.Report(text);
        }
    }
}

/// <summary>Runs only when VSTest reported a success.</summary>
public sealed class CompleteVSTest : NativeTask
{
    [Required]
    public string Result { get; set; } = "";

    private protected override async Task RunAsync()
    {
        if (BuildEngine4.GetRegisteredTaskObject(Encoding.UTF8.GetString(Convert.FromHexString(Result)), RegisteredTaskObjectLifetime.Build) is VSTestExecution execution
            && await execution.ConcludeAsync(NativeProcess.Succeeded).ConfigureAwait(false) is { } problem)
        {
            Report(problem);
        }
    }
}

/// <summary>A test project that is being executed.</summary>
internal sealed class VSTestExecution(NativeLink link, Proto.BeginResponse begun, string result, PartDescription test, StartedSettings described, UserNotes notes) : IDisposable
{
    private int _concluded;

    /// <summary>Returns what the user should know, if it could not tell them itself.</summary>
    public async Task<string?> ConcludeAsync(NativeProcess process)
    {
        if (Interlocked.Exchange(ref _concluded, 1) != 0)
        {
            return null;
        }

        string? problem = null;
        try
        {
            await using (link.ConfigureAwait(false))
            {
                var counts = TestCounts.Read(result);
                Proto.CompleteRequest request = TestCounts.Conclude(begun.ExecutionId, counts, process, test.AllowSkippedTests);
                // A target that ran after the decision may have changed the settings. Without counts, nothing is concluded anyway.
                bool isChanged = counts is not null && DotnetDiagnostics.IsEligible(begun) && StartedSettings.Read(result) != described;
                if (isChanged)
                {
                    request.SuccessAttestationAllowed = false;
                    if (request.Outcome == Proto.ExecutionOutcome.Failed)
                    {
                        // A failure would remove the evidence of settings that did not fail. This is the outcome that concludes nothing.
                        request.Outcome = Proto.ExecutionOutcome.Aborted;
                    }
                }

                await link.CompleteAsync(request, isChanged ? [DotnetDiagnostics.Changed] : DotnetDiagnostics.AboutResult(begun, counts, request)).ConfigureAwait(false);
            }

            problem = link.Notes is { Length: > 0 } known ? string.Join(" ", known) : null;
            File.Delete(result);
        }
        catch (Exception e)
        {
            problem = $"the result was not recorded: {e.Message}";
        }

        if (problem is null || !notes.WillBePrinted)
        {
            return problem is null ? null : $"{test.Name}: {problem}";
        }

        notes.AddWarning($"{test.Name}: {problem}");
        return null;
    }

    public void Dispose() => Task.Run(() => ConcludeAsync(NativeProcess.Failed)).GetAwaiter().GetResult();
}