using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Build.Framework;
using Microsoft.Build.Utilities;
using Notaro.Spike;

namespace Notaro.Spike.Tasks;

internal static class Parts
{
    // The described item is the single source of a part's identity, for both the manifest and the execution.
    public static JsonObject ToJson(ITaskItem item)
    {
        string M(string name) => item.GetMetadata(name);
        bool mtp = M("Runner") == "mtp";
        var settings = mtp
            ? new JsonObject { ["projectArguments"] = M("ProjectArguments"), ["arguments"] = "" }
            : new JsonObject
            {
                ["filter"] = M("Filter"), ["runsettings"] = M("RunSettings"), ["cli"] = M("CliRunSettings"),
                ["listTests"] = M("ListTests"), ["rid"] = M("Rid"),
            };
        var part = new JsonObject
        {
            ["project"] = M("Project"), ["tfm"] = M("Tfm"), ["configuration"] = M("Configuration"), ["platform"] = M("Platform"),
            ["runner"] = M("Runner"),
            ["attest"] = !string.Equals(M("Attest"), "false", StringComparison.OrdinalIgnoreCase),
            ["instrumented"] = M("Instrumented") == "true",
            ["settings"] = settings,
        };
        if (mtp) part["settingsPending"] = true;
        return part;
    }

    // dotnet test turns its options into VSTest* global properties. These neither select tests nor change the verdict, or are
    // examined below, or (VSTestSetting, VSTestCLIRunSettings) are part of the identity.
    private static readonly HashSet<string> s_neutral = new(StringComparer.OrdinalIgnoreCase)
    {
        "VSTestNoBuild", "VSTestNoLogo", "VSTestVerbosity", "VSTestSessionCorrelationId", "VSTestArtifactsProcessingMode",
        "VSTestResultsDirectory", "VSTestLogger", "VSTestUseMSBuildOutput", "VSTestSetting", "VSTestCLIRunSettings",
        "VSTestTestCaseFilter", "VSTestListTests",
    };

    // Conservative: anything that may select a subset of the project's tests, and any option not known, is partial.
    public static string? VSTestPartialReason(ITaskItem item, IReadOnlyDictionary<string, string> globalProperties)
    {
        string? unknown = globalProperties.FirstOrDefault(p => p.Key.StartsWith("VSTest", StringComparison.OrdinalIgnoreCase)
            && p.Value != "" && !s_neutral.Contains(p.Key)).Key;
        if (unknown is not null) return "unrecognised option " + unknown;
        if (item.GetMetadata("Filter") != "") return "filter";
        if (item.GetMetadata("ListTests") is not ("" or "false")) return "list-tests";
        if (Regex.IsMatch(item.GetMetadata("CliRunSettings"), "filter|where", RegexOptions.IgnoreCase)) return "inline runsettings filter";
        string file = item.GetMetadata("RunSettings");
        if (file != "" && File.Exists(file) && Regex.IsMatch(File.ReadAllText(file), "<(TestCaseFilter|Where|Filter)\\b", RegexOptions.IgnoreCase))
            return "runsettings filter";
        return null;
    }
}

/// <summary>Declares everything one entry point (solution or project) will validate. Incomplete answers are reported as such.</summary>
public sealed class DeclareScope : Microsoft.Build.Utilities.Task
{
    [Required] public string Kind { get; set; } = "";
    [Required] public string Path { get; set; } = "";
    public bool QuerySucceeded { get; set; } = true;
    public ITaskItem[] Projects { get; set; } = [];
    public ITaskItem[] Described { get; set; } = [];

    public string Route { get; set; } = "";
    public string StartupDirectory { get; set; } = "";

    public override bool Execute()
    {
        var route = new Notaro.Spike.Route(Route);
        var answered = Described.Select(d => d.GetMetadata("Project")).ToHashSet();
        string[] silent = [.. Projects.Select(p => p.GetMetadata("FullPath")).Where(p => !answered.Contains(p))];
        var tests = Described.Where(d => d.GetMetadata("Runner") != "none").ToArray();
        var scope = new JsonObject
        {
            ["type"] = "scope", ["kind"] = Kind, ["path"] = Path,
            ["complete"] = QuerySucceeded && silent.Length == 0,
            ["parts"] = new JsonArray([.. tests.Select(Parts.ToJson)]),
            ["excluded"] = new JsonArray([.. Described.Except(tests).Select(d => (JsonNode)$"{System.IO.Path.GetFileName(d.GetMetadata("Project"))} [{d.GetMetadata("Tfm")}]")]),
            ["silent"] = new JsonArray([.. silent.Select(s => (JsonNode)s)]),
        };
        if (route.Delegated) route.Send(scope);
        else if (route.Standalone)
        {
            // Standalone, a scope is an observation for the report. It never becomes a composition.
            scope["commandLine"] = new JsonArray([.. Environment.GetCommandLineArgs().Skip(1).Select(a => (JsonNode)a)]);
            scope["startupDirectory"] = StartupDirectory;
            try { Files.Replace(System.IO.Path.Combine(route.State, "observed", Guid.NewGuid().ToString("N") + ".json"), scope); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        return true;
    }
}

/// <summary>Asks whether a VSTest part must execute.</summary>
public sealed class BeginVSTest : Microsoft.Build.Utilities.Task
{
    [Required] public ITaskItem Part { get; set; } = null!;
    public string Route { get; set; } = "";
    public bool Force { get; set; }
    [Output] public string PartId { get; set; } = "";
    [Output] public string Decision { get; set; } = "execute";
    [Output] public string EncodedRoute { get; set; } = "";

    public override bool Execute()
    {
        var route = new Notaro.Spike.Route(Route);
        JsonObject? reply = route.Send(new JsonObject { ["type"] = "begin", ["part"] = Parts.ToJson(Part), ["partial"] = Parts.VSTestPartialReason(Part, BuildEngine6.GetGlobalProperties()), ["force"] = Force });
        if (reply is null && route.Error is { } why)
            Log.LogWarning(null, "NOTARO001", null, Part.GetMetadata("Project"), 0, 0, 0, 0, "Tests run without Notaro, no evidence is recorded ({0})", why);
        EncodedRoute = route.Encode();
        PartId = (string?)reply?["id"] ?? "";
        Decision = (string?)reply?["decision"] ?? "execute";
        // MSBuild disposes this when the build ends, also after a failure, when no later target of this project runs.
        if (route.Standalone && Decision == "execute" && PartId != "")
            BuildEngine4.RegisterTaskObject("notaro-spike-" + PartId, new Abandon(route, PartId), RegisteredTaskObjectLifetime.Build, allowEarlyCollection: false);
        return true;
    }

    private sealed class Abandon(Notaro.Spike.Route route, string id) : IDisposable
    {
        // A no-op when the part was completed. Otherwise it only clears the unfinished part: false never records evidence.
        public void Dispose() => route.Send(new JsonObject { ["type"] = "complete", ["id"] = id, ["processSucceeded"] = false });
    }
}

public sealed class CompleteVSTest : Microsoft.Build.Utilities.Task
{
    [Required] public string PartId { get; set; } = "";
    public string Route { get; set; } = "";
    public override bool Execute()
    {
        var route = new Notaro.Spike.Route(Route);
        JsonObject? reply = route.Send(new JsonObject { ["type"] = "complete", ["id"] = PartId, ["processSucceeded"] = true });
        string? why = reply is null ? route.Error : (string?)reply["outcome"] == "incomplete" ? "the results were not observed" : null;
        if (why is not null) Log.LogWarning(null, "NOTARO002", null, BuildEngine.ProjectFileOfTaskNode, 0, 0, 0, 0, "The outcome could not be recorded ({0})", why);
        return true;
    }
}

/// <summary>MTP decisions need the arguments the SDK appends at launch, so only prepare what the launcher needs.</summary>
public sealed class EncodeMtpPart : Microsoft.Build.Utilities.Task
{
    // dotnet test options that neither select tests nor change the verdict. Anything else disables reuse.
    private static readonly HashSet<string> s_neutral =
    [
        "--project", "--solution", "-c", "--configuration", "-f", "--framework", "-r", "--runtime", "--no-build", "--no-restore",
        "-p", "--property", "-v", "--verbosity", "-bl", "--results-directory", "--no-ansi", "--no-progress", "--output", "--max-parallel-test-modules",
    ];

    [Required] public ITaskItem Part { get; set; } = null!;
    public string Route { get; set; } = "";
    public bool Force { get; set; }
    [Output] public string Encoded { get; set; } = "";
    [Output] public bool Wrap { get; set; } = true;
    [Output] public bool WillReuse { get; set; }

    public override bool Execute()
    {
        var route = new Notaro.Spike.Route(Route);
        JsonObject part = Parts.ToJson(Part);
        // The SDK runs ComputeRunArguments inside the CLI process, so this is the dotnet test command line. Some options
        // (--minimum-expected-tests) are consumed there and never reach the module.
        string[] commandLine = [.. Environment.GetCommandLineArgs().Skip(1)];
        // "dotnet run" uses the same target. Without a parent, somebody starting a test project that way wants it to run.
        if (!route.Delegated && commandLine.FirstOrDefault() != "test") { Wrap = false; return true; }
        string? foreign = commandLine.FirstOrDefault(a => a.StartsWith('@') || (a.StartsWith('-') && !s_neutral.Contains(a.Split(':', '=')[0])));
        // SDK 11 fails a run that executed zero tests in total unless every module's RunArguments ignore exit code 8,
        // so the option must be visible here, and only on modules that will really be reused.
        WillReuse = foreign is null && (string?)route.Send(new JsonObject { ["type"] = "peek", ["part"] = part.DeepClone(), ["force"] = Force })?["decision"] == "reuse";
        var envelope = new JsonObject
        {
            ["part"] = part, ["cliPartial"] = foreign, ["planted"] = WillReuse, ["force"] = Force, ["route"] = Route,
            ["notes"] = route.Standalone || route.Error is not null ? Notes.Folder : null,
        };
        Encoded = Convert.ToBase64String(Encoding.UTF8.GetBytes(envelope.ToJsonString()));
        return true;
    }
}

/// <summary>Prints what the launchers did after the SDK's own summary, which cannot tell reuse from an empty run.</summary>
internal static class Notes
{
    private static readonly Lazy<string> s_folder = new(() =>
    {
        string folder = Directory.CreateTempSubdirectory("notaro-spike-notes-").FullName;
        AppDomain.CurrentDomain.ProcessExit += (_, _) => Print(folder);
        return folder;
    });

    public static string Folder => s_folder.Value;

    private static void Print(string folder)
    {
        string[] Read(string kind) => [.. Directory.GetFiles(folder, kind + "-*").Select(File.ReadAllText).Order()];
        foreach (string warning in Read("warning")) Console.WriteLine("Notaro: warning: " + warning);
        if (Read("reused") is { Length: > 0 } reused)
            Console.WriteLine($"Notaro: reused attestation for {string.Join(", ", reused)}; tests were not executed.");
        Directory.Delete(folder, recursive: true);
    }
}
