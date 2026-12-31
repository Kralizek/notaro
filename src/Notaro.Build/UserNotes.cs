using Microsoft.Build.Framework;

using Notaro.Native;

namespace Notaro.Build;

/// <summary>
/// Tells the user of a standalone run what Notaro did. The lines are written to the console after the build and are no MSBuild
/// events: the terminal logger cannot hide them, and <c>-warnaserror</c> cannot turn them into a failure. Several processes
/// contribute through a folder, but only one that owns the console can print.
/// </summary>
internal sealed class UserNotes(string session) : NoteWriter(session)
{
    private static readonly HashSet<string> s_printing = [];

    /// <summary>Promises to print, if this process can.</summary>
    public void PrintAtEnd(IBuildEngine4? engine)
    {
        lock (s_printing)
        {
            if (!s_printing.Add(Folder))
            {
                return;
            }
        }

        if (DotnetTestCommand.OfThisProcess is not null)
        {
            Directory.CreateDirectory(Folder);
            AppDomain.CurrentDomain.ProcessExit += (_, _) => Print();
        }
        else if (engine is not null && Environment.GetCommandLineArgs().Any(static a => a.TrimStart('-', '/').Equals("nodemode:8", StringComparison.OrdinalIgnoreCase)))
        {
            // The MSBuild server forwards its console to the client until the build has ended.
            Directory.CreateDirectory(Folder);
            engine.RegisterTaskObject(Folder, new AtBuildEnd(this), RegisteredTaskObjectLifetime.Build, allowEarlyCollection: false);
        }
    }

    private void Print()
    {
        try
        {
            string[] Read(string kind) => [.. Directory.GetFiles(Folder, kind + "-*").Select(File.ReadAllText).Distinct().Order(StringComparer.Ordinal)];
            foreach (string warning in Read(Warning))
            {
                Console.WriteLine("Notaro: " + warning);
            }

            if (Read(Reused) is { Length: > 0 } reused)
            {
                Console.WriteLine($"Notaro: reused evidence for {string.Join(", ", reused)}. These tests were not executed.");
            }

            Directory.Delete(Folder, recursive: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // The tests are over. Their result must not depend on this.
        }
    }

    private sealed class AtBuildEnd(UserNotes notes) : IDisposable
    {
        public void Dispose() => notes.Print();
    }
}