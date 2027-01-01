using System.Diagnostics;
using System.Globalization;

namespace Notaro.Build;

/// <summary>
/// Names the <c>dotnet test</c> that a task works for. MTP has no identification of its own: its projects are prepared in the
/// process of the command, but SDK 11 builds them in an MSBuild server, which works for one command after another.
/// </summary>
internal static class TestRun
{
    /// <summary>The name of the run, equal in both processes, or null when the command is not known for certain.</summary>
    public static string? Find()
    {
        if (DotnetTestCommand.OfThisProcess is not null)
        {
            return NameOf(Environment.ProcessId);
        }

        int[] clients = [.. ClientProcesses.Find().Distinct().Where(static p => p != Environment.ProcessId && DotnetTestCommand.OfProcess(p) is not null)];
        return clients.Length == 1 ? NameOf(clients[0]) : null;
    }

    /// <summary>The ID of a process alone is used again after it has ended.</summary>
    private static string? NameOf(int process)
    {
        try
        {
            if (!OperatingSystem.IsLinux())
            {
                using var other = Process.GetProcessById(process);
                return string.Create(CultureInfo.InvariantCulture, $"run-{process}-{other.StartTime.ToUniversalTime().Ticks}");
            }

            // The start time is field 22. The name before it may contain anything, but ends with the last parenthesis.
            string status = File.ReadAllText($"/proc/{process}/stat");
            string started = status[(status.LastIndexOf(')') + 2)..].Split(' ')[19];
            return $"run-{process}-{started}-{File.ReadAllText("/proc/sys/kernel/random/boot_id").Trim()}";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
        {
            return null;
        }
    }
}