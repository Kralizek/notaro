using System.Collections.Immutable;
using System.Diagnostics;
using System.Runtime.InteropServices;

using Notaro.Invocations;
using Notaro.Processes;

namespace Notaro.Cli;

/// <summary>
/// Runs the wrapped command without a shell. It gets Notaro's own handles, not pipes: output keeps its order and terminal,
/// and a background process that survives the command cannot keep Notaro waiting.
/// </summary>
internal sealed class ChildProcess(SignalMonitor signals, bool outputToError) : IValidatorHost
{
    private static readonly TimeSpan s_grace = TimeSpan.FromSeconds(10);

    public async Task<ChildResult> RunAsync(ImmutableArray<string> arguments, string workingDirectory, IReadOnlyDictionary<string, string> environment, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ProcessStartInfo start = ProcessRunner.CreateStartInfo(arguments, workingDirectory);
        RejectUnsafeBatchArguments(start);
        foreach ((string name, string value) in environment)
        {
            start.Environment[name] = value;
        }

        using Microsoft.Win32.SafeHandles.SafeFileHandle error = Console.OpenStandardErrorHandle();
        if (outputToError)
        {
            start.StandardOutputHandle = error;
        }

        using Process process = ProcessRunner.Start(start);
        try
        {
            ProcessExitStatus status = await process.WaitForExitStatusAsync(cancellationToken);
            return status.Signal is { } signal ? new ChildResult(null, $"it was terminated by {signal}")
                // NTSTATUS errors, such as an access violation or Ctrl+C, are how Windows reports an abnormal end.
                : OperatingSystem.IsWindows() && (uint)status.ExitCode >= 0xC0000000 ? new ChildResult(null, $"it ended abnormally with 0x{status.ExitCode:X8}")
                : new ChildResult(status.ExitCode);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            await StopAsync(process);
            return new ChildResult(null, "it was cancelled");
        }
    }

    public Task<ICoordinatorEndpoint> ListenAsync(InvocationCoordinator coordinator, CancellationToken cancellationToken) => CoordinatorServer.StartAsync(coordinator, cancellationToken);

    private async Task StopAsync(Process process)
    {
        // A terminal has already sent Ctrl+C to the whole process group. Some validators abort hard when they get it twice.
        if (!OperatingSystem.IsWindows() && !(signals.Received == PosixSignal.SIGINT && !Console.IsInputRedirected))
        {
            process.Signal(signals.Received ?? PosixSignal.SIGTERM);
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(signals.Abort);
        timeout.CancelAfter(s_grace);
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            ProcessRunner.Kill(process);
            await process.WaitForExitAsync(CancellationToken.None);
        }
    }

    /// <summary>cmd.exe parses the arguments of batch files again, so these characters would not arrive as they were given.</summary>
    private static void RejectUnsafeBatchArguments(ProcessStartInfo start)
    {
        if (OperatingSystem.IsWindows() && Path.GetExtension(start.FileName).ToUpperInvariant() is ".CMD" or ".BAT"
            && start.ArgumentList.Any(static a => a.AsSpan().ContainsAny("\"%!&|<>^\r\n")))
        {
            throw new NotaroException(DiagnosticCodes.ProcessFailed, "A batch file cannot receive arguments with any of \" % ! & | < > ^ unchanged. Start the underlying program instead.");
        }
    }
}