using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;

using Notaro;
using Notaro.Build;
using Notaro.Invocations;
using Notaro.MTP.Launcher;
using Notaro.Native;

using Proto = Notaro.Protocols.Invocation.V1;

// Takes the place of a test module in 'dotnet test':
//   [--ignore-exit-code CODES] ENVELOPE DIGEST COMMAND ARGUMENT... --notaro-end ARGUMENT-OF-THE-SDK...
// It starts the module unchanged, or answers the SDK in its place when evidence replaces the execution.
if (args[0] == "--ignore-exit-code")
{
    // Addressed to the SDK, which reads it from this command line.
    args = args[2..];
}

ModuleEnvelope envelope = ModuleEnvelope.Read(args[0]);
int end = Array.LastIndexOf(args, "--notaro-end");
string[] own = args[3..end], appended = args[(end + 1)..];
var notes = new NoteWriter(envelope.Session);

NativeLink? link = null;
Proto.BeginResponse? begun = null;
if (envelope.TakesPart)
{
    try
    {
        link = await NativeLink.OpenAsync(envelope.StartupDirectory);
        link.Restore(envelope.Part);
        string? foreign = SdkArguments.FindForeign(appended);
        bool isChanged = ModuleCommand.Digest([args[2], .. own]) != args[1];
        Diagnostic? reason = envelope.Partial || !envelope.Part.Part.AttestationEnabled ? null
            : foreign is not null ? DotnetDiagnostics.Partial(foreign)
            : isChanged && envelope.EvidenceEligible ? DotnetDiagnostics.Changed
            : null;
        IEnumerable<Diagnostic> reasons = reason is null ? envelope.Diagnostics : envelope.Diagnostics.Append(reason);
        begun = await link.BeginAsync(envelope.Part.PartId, envelope.Part.Part, envelope.Partial || foreign is not null, envelope.ReuseAllowed, envelope.EvidenceEligible && !isChanged, reasons);
        if (begun.Decision == Proto.ExecutionDecision.Reuse)
        {
            await link.CompleteAsync(new Proto.CompleteRequest { ExecutionId = begun.ExecutionId, Outcome = Proto.ExecutionOutcome.Reused, SuccessAttestationAllowed = false });
            await link.DisposeAsync();
            notes.AddReused(envelope.Name);
            return await ReusedModule.RunAsync(SdkArguments.GetPipe(appended));
        }
    }
    catch (Exception e)
    {
        Warn($"no evidence is used or recorded: {e.Message}");
    }
}

string result = Path.Combine(envelope.Session, $"result-{Guid.NewGuid():N}.json");
(int exitCode, int module) = await ModuleProcess.RunAsync(args[2], [.. own, .. appended], begun is null ? null : result);
if (begun is not null)
{
    try
    {
        NativeProcess process = exitCode switch { 0 => NativeProcess.Succeeded, 2 or 8 => NativeProcess.Failed, _ => NativeProcess.Unexplained };
        TestCounts? counts = ReadCounts(string.Create(CultureInfo.InvariantCulture, $"{result}.{module}"));
        Proto.CompleteRequest request = TestCounts.Conclude(begun.ExecutionId, counts, process, envelope.AllowSkippedTests);
        await link!.CompleteAsync(request, [.. DotnetDiagnostics.AboutResult(begun, counts, request), .. DotnetDiagnostics.AboutMissingResult(begun, counts, exitCode, process)]);
        foreach (string note in link.Notes)
        {
            Warn(note);
        }
    }
    catch (Exception e)
    {
        Warn($"the result was not recorded: {e.Message}");
    }
}

if (link is not null)
{
    await link.DisposeAsync();
}

// The SDK was told to ignore 8 because this part has evidence of executed tests. If it was executed after all and has none,
// that is an error which must not disappear.
return exitCode == 8 && envelope is { ReuseAllowed: true, Part.Reuse: true } ? 1 : exitCode;

static TestCounts? ReadCounts(string path)
{
    try
    {
        return TestCounts.Read(path);
    }
    catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or NotaroException or InvalidOperationException or FormatException)
    {
        // Whatever is in it, it is no result.
        return null;
    }
}

void Warn(string text) => notes.AddWarning($"{envelope.Name}: {text}");

namespace Notaro.MTP.Launcher
{
    /// <summary>What the SDK appends to the command of every module, and what a user may add without selecting tests.</summary>
    internal static class SdkArguments
    {
        private const string Pipe = "--dotnet-test-pipe";

        private static readonly Dictionary<string, int> s_neutral = new(StringComparer.Ordinal)
        {
            ["--server"] = 1,
            [Pipe] = 1,
            ["--results-directory"] = 1,
            ["--diagnostic"] = 0,
            ["--diagnostic-output-directory"] = 1,
            ["--no-banner"] = 0,
            ["--no-ansi"] = 0,
            ["--no-progress"] = 0,
            ["--output"] = 1,
            ["--report-trx"] = 0,
            ["--report-trx-filename"] = 1,
            // They matter only after a crash, which is never a success. '--hangdump' is different: its timeout ends a slow run.
            ["--crashdump"] = 0,
            ["--crashdump-filename"] = 1,
            ["--crashdump-type"] = 1,
        };

        /// <summary>Names the first argument that is unknown, without its value, or returns null. It may select tests. This includes response files.</summary>
        public static string? FindForeign(string[] arguments)
        {
            for (int i = 0; i < arguments.Length; i++)
            {
                // '--option value', '--option=value' and '--option:value' are the same.
                int separator = arguments[i].AsSpan().IndexOfAny('=', ':');
                if (!s_neutral.TryGetValue(separator < 0 ? arguments[i] : arguments[i][..separator], out int values) || (separator >= 0 && values == 0))
                {
                    return arguments[i] is ['-' or '@', ..] ? arguments[i].Split('=', ':')[0] : "an argument for the test platform";
                }

                i += separator < 0 ? values : 0;
            }

            return null;
        }

        public static string? GetPipe(string[] arguments) => Array.IndexOf(arguments, Pipe) is >= 0 and var i && i + 1 < arguments.Length ? arguments[i + 1] : null;
    }

    internal static partial class ModuleProcess
    {
        private const int Terminate = 15;

        /// <param name="result">Null when nobody needs the counts.</param>
        /// <returns>The process ID tells the file of this module from those of other processes.</returns>
        public static async Task<(int ExitCode, int ProcessId)> RunAsync(string command, string[] arguments, string? result)
        {
            var start = new ProcessStartInfo(command, arguments) { UseShellExecute = false };
            if (result is not null)
            {
                start.Environment["NOTARO_MTP_RESULT"] = result;
            }

            // Ctrl+C reaches the module directly. It decides how to stop, and this process must still be there to report it.
            Console.CancelKeyPress += static (_, e) => e.Cancel = true;
            using Process module = Process.Start(start)!;
            using PosixSignalRegistration termination = PosixSignalRegistration.Create(PosixSignal.SIGTERM, signal =>
            {
                signal.Cancel = true;
                if (OperatingSystem.IsWindows())
                {
                    module.Kill(entireProcessTree: true);
                }
                else
                {
                    _ = Kill(module.Id, Terminate);
                }
            });
            await module.WaitForExitAsync();
            return (module.ExitCode, module.Id);
        }

        [LibraryImport("libc", EntryPoint = "kill")]
        private static partial int Kill(int process, int signal);
    }
}