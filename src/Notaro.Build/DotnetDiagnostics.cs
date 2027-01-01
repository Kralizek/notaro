using Notaro.Invocations;
using Notaro.Native;

using Proto = Notaro.Protocols.Invocation.V1;

namespace Notaro.Build;

/// <summary>
/// What the .NET integrations tell about a run that gave no evidence or could not use it, standalone and under 'notaro run'.
/// The codes are stable and belong to these integrations: the engine and the CLI do not know them. A code names the cause. The
/// message names the remedy, and never the value of an option or a variable. The launcher contains this file as well.
/// </summary>
internal static class DotnetDiagnostics
{
    public const string HookMissing = "dotnet.hook.missing";
    public const string EntryUnproven = "dotnet.entry.unproven";
    public const string EnvironmentUnproven = "dotnet.msbuild.environment-unproven";
    public const string BuildSkipped = "dotnet.build.skipped";
    public const string WatchUnsupported = "dotnet.watch.unsupported";
    public const string SettingsChanged = "dotnet.settings.changed";
    public const string PreparationFailed = "dotnet.preparation.failed";
    public const string RunPartial = "dotnet.run.partial";
    public const string ReuseUnsafe = "dotnet.reuse.unsafe";
    public const string TestsSkipped = "dotnet.tests.skipped";
    public const string ForceIgnored = "dotnet.force.ignored";

    private const string AddHook = "Import Notaro.Build in Directory.Solution.targets";

    public static Diagnostic NotObserved { get; } = NoEvidence(HookMissing, $"the inputs were not observed before the build. {AddHook}");

    /// <summary>The evidence of the part is not affected.</summary>
    public static Diagnostic ScopeUnknown { get; } = new(HookMissing, DiagnosticSeverity.Info, $"Without the solution hook, Notaro does not know all projects of the run, so it cannot record the command as a whole. {AddHook}.");

    public static Diagnostic PlanMissing { get; } = NoReuse(HookMissing, $"SDK 11 judges the test projects together, so every decision must be known before the first one starts. Only the solution hook makes that possible. {AddHook}");

    public static Diagnostic ServerEnvironment { get; } = NoEvidence(EnvironmentUnproven,
        "the MSBuild server may build with the environment variables of an earlier command. To use an 'environment' input, set DOTNET_CLI_USE_MSBUILD_SERVER=0");

    public static Diagnostic BuilderUnknown { get; } = NoEvidence(EnvironmentUnproven,
        $"only the solution hook can tell whether the build used the environment variables that were observed. {AddHook}. With SDK 11, also set DOTNET_CLI_USE_MSBUILD_SERVER=0");

    public static Diagnostic NoBuild { get; } = NoEvidence(BuildSkipped, "'--no-build' does not show which inputs the tests were built from");

    public static Diagnostic Watch { get; } = NoEvidence(WatchUnsupported, "'dotnet watch' is not supported");

    public static Diagnostic Changed { get; } = NoEvidence(SettingsChanged, "the settings of its test run changed after the inputs were observed");

    public static Diagnostic Entry(string reason) => NoEvidence(EntryUnproven, reason);

    public static Diagnostic Failure(Exception exception) => new(PreparationFailed, DiagnosticSeverity.Warning, IntegrationDiagnostics.Clean($"No evidence is used or recorded: {exception.Message}"));

    /// <param name="reason">The name of an option or property, or a description.</param>
    public static Diagnostic Partial(string reason)
        => NoEvidence(RunPartial, $"{(reason.StartsWith('@') ? "a response file" : reason.Contains(' ') ? reason : $"'{reason}'")} can select tests or change their verdict", DiagnosticSeverity.Info);

    public static Diagnostic NoReuse(string code, string reason) => new(code, DiagnosticSeverity.Warning, $"Evidence cannot replace the execution of these tests, because {reason}.");

    /// <summary>At most one: a variable that the explicit invocation overrules.</summary>
    public static IEnumerable<Diagnostic> AboutForce(InvocationDescriptor? invocation)
        => NativeLink.GetOverruledForce(invocation) is { } value
            ? [new(ForceIgnored, DiagnosticSeverity.Warning, $"{value} has no effect here, because only the enclosing 'notaro run' decides about force. Set {NativeLink.ForceVariable} or '--force' for that command instead.")]
            : [];

    /// <summary>Why the result of a run that could have given evidence gives none.</summary>
    /// <param name="request">What is reported about it. It decides, and this only explains.</param>
    public static IEnumerable<Diagnostic> AboutResult(Proto.BeginResponse begun, TestCounts? counts, Proto.CompleteRequest request)
    {
        // Otherwise the reason is known since the beginning, and it is another one.
        bool eligible = begun.Reason is not (Proto.DecisionReason.AttestationDisabled or Proto.DecisionReason.Partial or Proto.DecisionReason.NotEligible);
        if (eligible && request is { Outcome: Proto.ExecutionOutcome.Succeeded, SuccessAttestationAllowed: false } && counts is { Skipped: > 0 and var skipped })
        {
            string tests = skipped == 1 ? "1 test was skipped" : FormattableString.Invariant($"{skipped} tests were skipped");
            yield return new(TestsSkipped, DiagnosticSeverity.Warning, counts.Passed == 0
                ? $"No evidence is recorded, because {tests} and none passed."
                : $"No evidence is recorded, because {tests}. Set the MSBuild property NotaroAllowSkippedTests=true for this project only if its inputs cover everything that decides whether a test is skipped.");
        }
    }

    private static Diagnostic NoEvidence(string code, string reason, DiagnosticSeverity severity = DiagnosticSeverity.Warning) => new(code, severity, IntegrationDiagnostics.Clean($"No evidence is used or recorded, because {reason}."));
}