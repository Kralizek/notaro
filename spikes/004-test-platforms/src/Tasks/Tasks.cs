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

    // Conservative: anything that may select a subset of the project's tests is partial.
    public static string? VSTestPartialReason(ITaskItem item)
    {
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

    public override bool Execute()
    {
        var answered = Described.Select(d => d.GetMetadata("Project")).ToHashSet();
        string[] silent = [.. Projects.Select(p => p.GetMetadata("FullPath")).Where(p => !answered.Contains(p))];
        var tests = Described.Where(d => d.GetMetadata("Runner") != "none").ToArray();
        Channel.Send(new JsonObject
        {
            ["type"] = "scope", ["kind"] = Kind, ["path"] = Path,
            ["complete"] = QuerySucceeded && silent.Length == 0,
            ["parts"] = new JsonArray([.. tests.Select(Parts.ToJson)]),
            ["excluded"] = new JsonArray([.. Described.Except(tests).Select(d => (JsonNode)$"{System.IO.Path.GetFileName(d.GetMetadata("Project"))} [{d.GetMetadata("Tfm")}]")]),
            ["silent"] = new JsonArray([.. silent.Select(s => (JsonNode)s)]),
        });
        return true;
    }
}

/// <summary>Asks whether a VSTest part must execute.</summary>
public sealed class BeginVSTest : Microsoft.Build.Utilities.Task
{
    [Required] public ITaskItem Part { get; set; } = null!;
    [Output] public string PartId { get; set; } = "";
    [Output] public string Decision { get; set; } = "execute";

    public override bool Execute()
    {
        JsonObject? reply = Channel.Send(new JsonObject { ["type"] = "begin", ["part"] = Parts.ToJson(Part), ["partial"] = Parts.VSTestPartialReason(Part) });
        PartId = (string?)reply?["id"] ?? "";
        Decision = (string?)reply?["decision"] ?? "execute";
        return true;
    }
}

public sealed class CompleteVSTest : Microsoft.Build.Utilities.Task
{
    [Required] public string PartId { get; set; } = "";
    public override bool Execute()
    {
        Channel.Send(new JsonObject { ["type"] = "complete", ["id"] = PartId, ["processSucceeded"] = true });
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
    [Output] public string Encoded { get; set; } = "";
    [Output] public bool WillReuse { get; set; }

    public override bool Execute()
    {
        JsonObject part = Parts.ToJson(Part);
        // The SDK runs ComputeRunArguments inside the CLI process, so this is the dotnet test command line. Some options
        // (--minimum-expected-tests) are consumed there and never reach the module.
        string? foreign = Environment.GetCommandLineArgs().Skip(1)
            .FirstOrDefault(a => a.StartsWith('@') || (a.StartsWith('-') && !s_neutral.Contains(a.Split(':', '=')[0])));
        part["cliPartial"] = foreign;
        // SDK 11 fails a run that executed zero tests in total unless every module's RunArguments ignore exit code 8,
        // so the option must be visible here, and only on modules that will really be reused.
        WillReuse = foreign is null && (string?)Channel.Send(new JsonObject { ["type"] = "peek", ["part"] = part.DeepClone() })?["decision"] == "reuse";
        part["planted"] = WillReuse;
        Encoded = Convert.ToBase64String(Encoding.UTF8.GetBytes(part.ToJsonString()));
        return true;
    }
}
