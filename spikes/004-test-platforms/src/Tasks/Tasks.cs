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

/// <summary>
/// The dotnet test command line, visible only to tasks that run inside the CLI process itself. SDK 11 builds in the MSBuild
/// server by default, so build targets must not rely on it. MTP's ComputeRunArguments still runs inside the CLI process.
/// </summary>
internal static class Cli
{
    // dotnet test options that neither select tests nor change the verdict. Anything else disables reuse.
    private static readonly HashSet<string> s_neutral =
    [
        "--project", "--solution", "-c", "--configuration", "-f", "--framework", "-r", "--runtime", "--no-build", "--no-restore",
        "-p", "--property", "-v", "--verbosity", "-bl", "--results-directory", "--no-ansi", "--no-progress", "--output", "--max-parallel-test-modules",
    ];

    public static string[] Arguments { get; } = [.. Environment.GetCommandLineArgs().Skip(1)];
    public static bool IsTest => Arguments.FirstOrDefault() == "test";
    /// <summary>The MSBuild server's entry node. Its console output is forwarded to the client while a build runs.</summary>
    public static bool IsServer { get; } = Environment.GetCommandLineArgs().Any(a => a.TrimStart('-', '/').Equals("nodemode:8", StringComparison.OrdinalIgnoreCase));
    public static string? Foreign => Arguments.FirstOrDefault(a => a.StartsWith('@') || (a.StartsWith('-') && !s_neutral.Contains(a.Split(':', '=')[0])));

    /// <summary>Is this project or solution what the command named (or, without a name, what it found in the start directory)?</summary>
    public static bool IsEntry(string project, string startupDirectory)
    {
        string folder = Path.GetDirectoryName(project)!;
        string start = Path.TrimEndingDirectorySeparator(startupDirectory);
        string[] named = [.. Arguments.Skip(1).Where(a => !a.StartsWith('-')).Select(a => Path.GetFullPath(a, start)).Where(a => File.Exists(a) || Directory.Exists(a))];
        return named.Length == 0 ? folder == start : named.Any(a => a == project || Path.TrimEndingDirectorySeparator(a) == folder);
    }
}

/// <summary>
/// What will happen in one MTP run, decided before any module starts. SDK 11 fails a run without executed tests (exit code 8)
/// unless every module ignores that code. When at least one part is reused, its evidence proves that the run would have executed
/// tests without Notaro, so 8 could not have been the verdict and every module may ignore it. That needs the complete list of
/// modules up front, and a hook in each of them.
/// </summary>
internal sealed record RunPlan(string Entry, string StartupDirectory, string[] Reuse, string? Obstacle)
{
    private const string Slot = "notaro-spike-plan"; // shared by the copies of this assembly that each package loads
    private static readonly string s_folder = Path.Combine(Path.GetTempPath(), "notaro-spike-plans");

    public static string Key(JsonObject part) => $"{part["project"]}|{part["tfm"]}|{part["configuration"]}";

    /// <summary>Build side, possibly in another process than the CLI.</summary>
    public static void Write(Notaro.Spike.Route route, string entry, string startupDirectory, ITaskItem[] tests, bool complete, bool force)
    {
        string? obstacle = !complete ? "not every project could be examined"
            : tests.FirstOrDefault(t => t.GetMetadata("Instrumented") != "true") is { } foreign ? Path.GetFileNameWithoutExtension(foreign.GetMetadata("Project")) + " does not use the integration"
            : tests.Any(t => LaunchProfileSetsPolicy(t.GetMetadata("Project"))) ? "a launch profile sets TESTINGPLATFORM_EXITCODE_IGNORE"
            : null;
        string[] reuse = obstacle is not null ? []
            : [.. tests.Select(Parts.ToJson).Where(p => (string?)route.Send(new JsonObject { ["type"] = "peek", ["part"] = p.DeepClone(), ["force"] = force })?["decision"] == "reuse").Select(Key)];
        if (route.Error is { } why) (reuse, obstacle) = ([], $"the plan could not be made ({why})");
        Files.Replace(Path.Combine(s_folder, Guid.NewGuid().ToString("N") + ".json"),
            JsonNode.Parse(System.Text.Json.JsonSerializer.Serialize(new RunPlan(entry, startupDirectory, reuse, obstacle)))!.AsObject());
    }

    /// <summary>
    /// CLI side. The SDK offers MTP no invocation id, so the plan is recognised by what it was made for and when: the command's own
    /// entry point, the same start directory, and after this process started. Two candidates mean two concurrent runs: use neither.
    /// </summary>
    public static RunPlan Read(string startupDirectory)
    {
        if (AppDomain.CurrentDomain.GetData(Slot) is string known) return Parse(known);
        RunPlan plan = Find(startupDirectory);
        AppDomain.CurrentDomain.SetData(Slot, System.Text.Json.JsonSerializer.Serialize(plan));
        return plan;
    }

    private static RunPlan Parse(string text) => System.Text.Json.JsonSerializer.Deserialize<RunPlan>(text)!;

    private static RunPlan Find(string startupDirectory)
    {
        RunPlan None(string why) => new("", startupDirectory, [], why);
        string? ignored = Environment.GetEnvironmentVariable("TESTINGPLATFORM_EXITCODE_IGNORE");
        if (!string.IsNullOrEmpty(ignored) && !ignored.Split(';').Contains("8")) return None("TESTINGPLATFORM_EXITCODE_IGNORE is set");
        if (Cli.Arguments.Contains("--no-build") || !Directory.Exists(s_folder)) return None("the modules of this run are not known in advance");
        DateTime started = System.Diagnostics.Process.GetCurrentProcess().StartTime.ToUniversalTime();
        var mine = new List<(string File, RunPlan Plan)>();
        foreach (string file in Directory.GetFiles(s_folder, "*.json"))
            try
            {
                if (File.GetLastWriteTimeUtc(file) < DateTime.UtcNow.AddHours(-1)) { File.Delete(file); continue; } // its run never got this far
                if (File.GetLastWriteTimeUtc(file) < started) continue;
                RunPlan plan = Parse(File.ReadAllText(file));
                if (plan.StartupDirectory == startupDirectory && Cli.IsEntry(plan.Entry, startupDirectory)) mine.Add((file, plan));
            }
            catch (IOException) { } // consumed by another run
        if (mine.Count == 0) return None("the modules of this run are not known in advance");
        if (mine.Count > 1) return None("another run of the same command is active");
        File.Delete(mine[0].File);
        return mine[0].Plan;
    }

    private static bool LaunchProfileSetsPolicy(string project)
    {
        string path = Path.Combine(Path.GetDirectoryName(project)!, "Properties", "launchSettings.json");
        return File.Exists(path) && File.ReadAllText(path).Contains("TESTINGPLATFORM_EXITCODE_IGNORE", StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>
/// Reports to the user on the console: no MSBuild event, so no logger can hide it and -warnaserror does not apply. In the CLI
/// process this happens at exit, in the MSBuild server when the build ends. Other processes hand over lines through a folder.
/// </summary>
internal static class Notes
{
    private const string Slot = "notaro-spike-notes";
    private static string FolderOf(string session) => Path.Combine(Path.GetTempPath(), "notaro-spike-notes-" + session);

    /// <summary>For VSTest in the MSBuild server, where the process outlives the run.</summary>
    public static void OpenForBuild(string session, IBuildEngine4 engine)
    {
        if (session == "") return;
        string folder = Directory.CreateDirectory(FolderOf(session)).FullName;
        if (engine.GetRegisteredTaskObject(folder, RegisteredTaskObjectLifetime.Build) is null)
            engine.RegisterTaskObject(folder, new AtBuildEnd(folder), RegisteredTaskObjectLifetime.Build, allowEarlyCollection: false);
    }

    private sealed class AtBuildEnd(string folder) : IDisposable
    {
        public void Dispose() => Print(folder);
    }

    /// <summary>Call only inside the CLI process. VSTest's correlation id is a global property, so every node can derive the folder.</summary>
    public static string Open(string session)
    {
        lock (typeof(AppDomain))
        {
            if (AppDomain.CurrentDomain.GetData(Slot) is string open) return open;
            string folder = FolderOf(session == "" ? Guid.NewGuid().ToString("N") : session);
            Directory.CreateDirectory(folder);
            AppDomain.CurrentDomain.SetData(Slot, folder);
            AppDomain.CurrentDomain.ProcessExit += (_, _) => Print(folder);
            return folder;
        }
    }

    /// <summary>Null when no CLI process has promised to print.</summary>
    public static string? Find(string session) => session != "" && Directory.Exists(FolderOf(session)) ? FolderOf(session) : null;

    public static void Add(string folder, string kind, string text) => File.WriteAllText(Path.Combine(folder, $"{kind}-{Guid.NewGuid():N}"), text);

    private static void Print(string folder)
    {
        string[] Read(string kind) => [.. Directory.GetFiles(folder, kind + "-*").Select(File.ReadAllText).Distinct().Order()];
        foreach (string warning in Read("warning")) Console.WriteLine("Notaro: warning: " + warning);
        foreach (string note in Read("note")) Console.WriteLine("Notaro: " + note);
        if (Read("reused") is { Length: > 0 } reused)
            Console.WriteLine($"Notaro: reused attestation for {string.Join(", ", reused)}; tests were not executed.");
        Directory.Delete(folder, recursive: true);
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
    public string Session { get; set; } = "";
    public bool Force { get; set; }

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
        // SDK 10 judges each module alone and needs no plan.
        if (tests.Any(t => t.GetMetadata("Runner") == "mtp" && Version.TryParse(t.GetMetadata("SdkVersion").Split('-')[0], out Version? sdk) && sdk.Major >= 11)) RunPlan.Write(route, Path, StartupDirectory, tests, (bool)scope["complete"]!, Force);
        else if (tests.All(t => t.GetMetadata("Runner") == "mtp")) { } // reported by the CLI process itself
        else if (Cli.IsTest) Notes.Open(Session);
        else if (Cli.IsServer) Notes.OpenForBuild(Session, BuildEngine4);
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
    public string Session { get; set; } = "";
    /// <summary>Can an ordinary message be seen? Not under the terminal logger, nor with quiet verbosity.</summary>
    public bool MessagesVisible { get; set; } = true;
    /// <summary>"exit" is the integration's behaviour; "message" and "extended" reproduce the alternatives for comparison.</summary>
    public string Reporting { get; set; } = "exit";
    [Output] public bool ReportByMessage { get; set; }

    public override bool Execute()
    {
        var route = new Notaro.Spike.Route(Route);
        string? notes = Reporting == "exit" ? Notes.Find(Session) : null;
        JsonObject? reply = route.Send(new JsonObject
        {
            ["type"] = "begin", ["part"] = Parts.ToJson(Part), ["partial"] = Parts.VSTestPartialReason(Part, BuildEngine6.GetGlobalProperties()), ["force"] = Force,
            // A parent reports reuse itself. Alone, reuse that nobody would see does not happen.
            ["mayReuse"] = route.Delegated || Reporting != "exit" || notes is not null || MessagesVisible, ["obstacle"] = "reuse could not be shown",
        });
        string name = $"{Path.GetFileNameWithoutExtension(Part.GetMetadata("Project"))} [{Part.GetMetadata("Tfm")}]";
        if (reply is null && route.Error is { } why) Report.Warning(Log, notes, $"{name}: tests run without Notaro, no evidence is recorded ({why})");
        ReportByMessage = route.Delegated || notes is null;
        if (!ReportByMessage && (string?)reply?["decision"] == "reuse") Notes.Add(notes!, "reused", name);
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

internal static class Report
{
    // Never an MSBuild warning: -warnaserror would turn "ran normally, but without Notaro" into a failure.
    public static void Warning(TaskLoggingHelper log, string? notes, string text)
    {
        if (notes is not null) Notes.Add(notes, "warning", text);
        else log.LogMessage(MessageImportance.High, "Notaro: warning: " + text);
    }
}

/// <summary>Candidate only: the message type that the terminal logger prints for test projects. Its name is not documented.</summary>
public sealed class LogTestOutput : Microsoft.Build.Utilities.Task
{
    [Required] public string Text { get; set; } = "";
    public override bool Execute()
    {
        BuildEngine.LogMessageEvent(new ExtendedBuildMessageEventArgs("TLTESTOUTPUT", Text, null, nameof(LogTestOutput), MessageImportance.High));
        return true;
    }
}

public sealed class CompleteVSTest : Microsoft.Build.Utilities.Task
{
    [Required] public string PartId { get; set; } = "";
    [Required] public string Name { get; set; } = "";
    public string Route { get; set; } = "";
    public string Session { get; set; } = "";
    public override bool Execute()
    {
        var route = new Notaro.Spike.Route(Route);
        JsonObject? reply = route.Send(new JsonObject { ["type"] = "complete", ["id"] = PartId, ["processSucceeded"] = true });
        string? why = reply is null ? route.Error : (string?)reply["outcome"] == "incomplete" ? "the results were not observed" : null;
        if (why is not null) Report.Warning(Log, Notes.Find(Session), $"{Name}: the outcome could not be recorded ({why})");
        return true;
    }
}

/// <summary>MTP decisions need the arguments the SDK appends at launch, so only prepare what the launcher needs.</summary>
public sealed class EncodeMtpPart : Microsoft.Build.Utilities.Task
{
    [Required] public ITaskItem Part { get; set; } = null!;
    public string Route { get; set; } = "";
    public bool Force { get; set; }
    [Output] public string Encoded { get; set; } = "";
    [Output] public bool Wrap { get; set; } = true;
    /// <summary>SDK 11 judges "zero tests" for the whole run, SDK 10 for each module.</summary>
    public bool WholeRunVerdict { get; set; }
    public string StartupDirectory { get; set; } = "";
    [Output] public string IgnoredExitCodes { get; set; } = "";

    public override bool Execute()
    {
        var route = new Notaro.Spike.Route(Route);
        JsonObject part = Parts.ToJson(Part);
        // The SDK runs ComputeRunArguments inside the CLI process, so this is the dotnet test command line. Some options
        // (--minimum-expected-tests) are consumed there and never reach the module.
        // "dotnet run" uses the same target. Without a parent, somebody starting a test project that way wants it to run.
        if (!route.Delegated && !Cli.IsTest) { Wrap = false; return true; }
        bool evidence = Cli.Foreign is null && (string?)route.Send(new JsonObject { ["type"] = "peek", ["part"] = part.DeepClone(), ["force"] = Force })?["decision"] == "reuse";
        bool reuse = evidence, ignore = evidence;
        string? obstacle = null;
        if (WholeRunVerdict && Cli.IsTest)
        {
            RunPlan plan = RunPlan.Read(StartupDirectory);
            obstacle = plan.Obstacle;
            reuse = evidence && obstacle is null && plan.Reuse.Contains(RunPlan.Key(part));
            ignore = Cli.Foreign is null && plan.Reuse.Length > 0;
            if (evidence && !reuse && obstacle is not null && !route.Delegated)
                Notes.Add(Notes.Open(""), "note", $"existing attestations were not used and tests ran, because {obstacle}.");
        }
        // The SDK takes the first occurrence, so a value the project already passes has to be included in ours.
        if (ignore) IgnoredExitCodes = string.Join(';', ["8", .. Regex.Matches(Part.GetMetadata("ProjectArguments"), @"--ignore-exit-code[ =:]+""?([\d;]+)").Take(1).Select(m => m.Groups[1].Value)]);
        var envelope = new JsonObject
        {
            ["part"] = part, ["cliPartial"] = Cli.Foreign, ["mayReuse"] = reuse, ["obstacle"] = obstacle, ["force"] = Force, ["route"] = Route,
            ["notes"] = Cli.IsTest && (route.Standalone || route.Error is not null) ? Notes.Open("") : null,
        };
        Encoded = Convert.ToBase64String(Encoding.UTF8.GetBytes(envelope.ToJsonString()));
        return true;
    }
}
