using System;
using System.IO;
using System.Reflection;
using System.Threading;

// Every executed test leaves its own file on disk: the objective proof that it ran (or did not).
// One file per execution, because concurrent appends to a shared file can overwrite each other.
internal static class Fixture
{
    public static void Run(string test)
    {
        string name = System.Reflection.Assembly.GetExecutingAssembly().GetName().Name!;
        string dir = Environment.GetEnvironmentVariable("FIXTURE_MARKERS") ?? throw new InvalidOperationException("FIXTURE_MARKERS not set");
        // The target framework the assembly was compiled for, not the runtime it rolled forward to.
        string target = System.Reflection.Assembly.GetExecutingAssembly().GetCustomAttribute<System.Runtime.Versioning.TargetFrameworkAttribute>()!.FrameworkName;
        string module = Path.Combine(dir, $"{name}@net{target[(target.LastIndexOf('v') + 1)..]}");
        Directory.CreateDirectory(module);
        File.WriteAllText(Path.Combine(module, $"{test}-{Guid.NewGuid():N}"), "");
        switch (Environment.GetEnvironmentVariable("FIXTURE_" + name.ToUpperInvariant()))
        {
            case "fail": throw new Exception("deliberate failure");
            case "crash": Environment.FailFast("deliberate crash"); break;
            case "exit0": Environment.Exit(0); break;
            case "hang": Thread.Sleep(TimeSpan.FromSeconds(20)); break;
        }
    }
}
