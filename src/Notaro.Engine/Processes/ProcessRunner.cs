using System.ComponentModel;
using System.Diagnostics;
using System.Text;

namespace Notaro.Processes;

internal sealed record ProcessResult(int ExitCode, byte[] Output, string Error)
{
    public string OutputText => Encoding.UTF8.GetString(Output);
}

/// <summary>Runs a helper process to completion, without a shell.</summary>
internal static class ProcessRunner
{
    public static ProcessStartInfo CreateStartInfo(IReadOnlyList<string> command, string workingDirectory)
    {
        var start = new ProcessStartInfo(ExecutableResolver.Resolve(command[0], workingDirectory)) { UseShellExecute = false, WorkingDirectory = workingDirectory };
        foreach (string argument in command.Skip(1))
        {
            start.ArgumentList.Add(argument);
        }

        return start;
    }

    public static Process Start(ProcessStartInfo start)
    {
        try
        {
            return Process.Start(start)!;
        }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException or IOException)
        {
            throw new NotaroException(DiagnosticCodes.ProcessFailed, $"'{Path.GetFileName(start.FileName)}' could not be started: {e.Message}", e);
        }
    }

    public static async Task<ProcessResult> RunAsync(ProcessStartInfo start, ReadOnlyMemory<byte> input, CancellationToken cancellationToken)
    {
        start.RedirectStandardInput = start.RedirectStandardOutput = start.RedirectStandardError = true;
        start.CreateNoWindow = true;
        using Process process = Start(start);
        try
        {
            using var output = new MemoryStream();
            Task copy = process.StandardOutput.BaseStream.CopyToAsync(output, cancellationToken);
            Task<string> error = process.StandardError.ReadToEndAsync(cancellationToken);
            try
            {
                await process.StandardInput.BaseStream.WriteAsync(input, cancellationToken).ConfigureAwait(false);
                process.StandardInput.Close();
            }
            catch (IOException)
            {
                // The process does not have to read its input. Its exit code decides.
            }

            await Task.WhenAll(copy, error).ConfigureAwait(false);
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
            return new ProcessResult(process.ExitCode, output.ToArray(), await error.ConfigureAwait(false));
        }
        catch (OperationCanceledException)
        {
            Kill(process);
            throw;
        }
    }

    public static void Kill(Process process)
    {
        try
        {
            process.Kill(entireProcessTree: true);
        }
        catch (Exception e) when (e is InvalidOperationException or Win32Exception or AggregateException)
        {
            // It has already exited.
        }
    }
}