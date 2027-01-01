using System.Text.Json;

using Notaro.Cli.Commands;
using Notaro.Cli.Presentation;
using Notaro.Invocations;

using Spectre.Console.Cli;

namespace Notaro.Cli.Tests;

/// <summary>Parsing, validation and dispatch, without starting a process.</summary>
[Parallelizable(ParallelScope.All)]
public sealed class CommandLineTests
{
    [Test]
    public void The_first_boundary_separates_the_command_and_keeps_every_argument()
    {
        CommandLineArguments split = CommandLineArguments.Split(["run", "--force", "--", "a", "", "--", "--root", ""]);
        Assert.That(split.Own, Is.EqualTo(new[] { "run", "--force" }));
        Assert.That(split.Command, Is.EqualTo(new[] { "a", "", "--", "--root", "" }));
        Assert.That(CommandLineArguments.Split(["run"]).Command, Is.Null);
        Assert.That(CommandLineArguments.Split(["run", "--"]).Command, Is.Empty);
    }

    [TestCase("")]
    [TestCase("bogus")]
    [TestCase("cli|opencli")]
    [TestCase("RUN|--|a")]
    [TestCase("run")]
    [TestCase("run|--")]
    [TestCase("run|--|")]
    [TestCase("run|a")]
    [TestCase("run|a|--|b")]
    [TestCase("run|--forse|--|a")]
    [TestCase("run|-x|--|a")]
    [TestCase("run|--FORCE|--|a")]
    [TestCase("run|--root|--|a")]
    [TestCase("run|--root|--force|--|a")]
    [TestCase("run|--root||--|a")]
    [TestCase("run|--alias||--|a")]
    [TestCase("run|--format|xml|--|a")]
    [TestCase("run|--format|JSON|--|a")]
    [TestCase("run|--integration|1|--|a")]
    [TestCase("run|--integration|Required|--|a")]
    [TestCase("verify|--force|--|a")]
    [TestCase("verify|--preserve-exit-code|--|a")]
    [TestCase("refresh|--|a")]
    [TestCase("refresh|--alias|a")]
    [TestCase("publish|--force")]
    [TestCase("publish|--integration|expected")]
    [TestCase("version|--quiet")]
    [TestCase("version|--|a")]
    public async Task Invalid_command_lines_exit_with_2(string line)
    {
        (int exitCode, string output, string error) = await Run(line.Length == 0 ? [] : line.Split('|'));
        Assert.That((exitCode, output), Is.EqualTo((2, "")), error);
        Assert.That(error, Does.Contain("error usage.invalid: "));
    }

    [TestCase("run|--format|json|--bogus|--|a")]
    [TestCase("run|--format=json|--")]
    [TestCase("bogus|--format|json")]
    public async Task Invalid_command_lines_still_produce_a_requested_json_report(string line)
    {
        (int exitCode, string output, string error) = await Run(line.Split('|'));
        Assert.That((exitCode, error), Is.EqualTo((2, "")));
        JsonElement report = JsonElement.Parse(output);
        Contracts.AssertMatches("report.schema.json", report);
        Assert.That(report.GetProperty("diagnostics")[0].GetProperty("code").GetString(), Is.EqualTo("usage.invalid"));
    }

    [TestCase("--help")]
    [TestCase("-h")]
    [TestCase("help")]
    [TestCase("help|run")]
    [TestCase("run|--help")]
    [TestCase("run|--help|--|a")]
    public async Task Help_goes_to_standard_output(string line)
    {
        (int exitCode, string output, string error) = await Run(line.Split('|'));
        Assert.That((exitCode, error), Is.EqualTo((0, "")));
        Assert.That(output, Does.Contain("USAGE:"));
    }

    [TestCase("version")]
    [TestCase("--version")]
    [TestCase("-v")]
    public async Task The_version_is_one_plain_line(string argument)
        => Assert.That(await Run([argument]), Is.EqualTo((0, EngineVersion.Current + Environment.NewLine, "")));

    [Test]
    public async Task The_documented_command_line_is_the_implemented_one()
    {
        using var output = new StringWriter();
        using var signals = new SignalMonitor();
        await new CliApplication(output, TextWriter.Null, signals).Create(new Terminal(output, TextWriter.Null), null).RunAsync(["cli", "opencli"]);

        string[] documented = Describe(Contracts.Load("opencli/notaro.json"));
        // Not a framework command: "help" is translated to the "--help" option.
        Assert.That(Describe(JsonElement.Parse(output.ToString()).GetProperty("command")), Is.EquivalentTo(documented.Where(static d => d != "help: ")));

        static string[] Describe(JsonElement root) => [.. root.GetProperty("commands").EnumerateArray().Select(static c => c.GetProperty("name").GetString() + ": "
            + string.Join(' ', (c.TryGetProperty("options", out JsonElement options) ? options.EnumerateArray() : default)
                .Select(static o => o.GetProperty("name").GetString() + (o.TryGetProperty("arguments", out JsonElement a) ? "=" + a[0].GetProperty("name").GetString() : "")).Order(StringComparer.Ordinal)))];
    }

    /// <summary>For other types, the framework needs converters or generic types that are missing in the published executable.</summary>
    [Test]
    public void Options_have_types_that_work_without_runtime_code_generation()
    {
        Type[] options = [.. typeof(OperationSettings).Assembly.GetTypes().Where(static t => t.IsAssignableTo(typeof(CommandSettings)))
            .SelectMany(static t => t.GetProperties()).Where(static p => p.IsDefined(typeof(CommandOptionAttribute), true) || p.IsDefined(typeof(CommandArgumentAttribute), true))
            .Select(static p => p.PropertyType).Distinct()];
        Assert.That(options, Is.EquivalentTo(new[] { typeof(string), typeof(bool) }));
    }

    [Test]
    public void Every_reported_state_is_documented()
    {
        JsonElement schema = Contracts.Load("json/report.schema.json"), node = schema.GetProperty("$defs").GetProperty("node").GetProperty("properties");
        Check<InvocationOutcome>(schema.GetProperty("properties").GetProperty("outcome"));
        Check<VerificationStatus>(node.GetProperty("verification"));
        Check<ExecutionStatus>(node.GetProperty("execution"));
        Check<EvidenceStatus>(node.GetProperty("evidence"));
        Check<CompositionStatus>(node.GetProperty("composition"));

        static void Check<T>(JsonElement property)
            where T : struct, Enum
            => Assert.That(Enum.GetValues<T>().Select(InvocationReport.Name), Is.EquivalentTo(property.GetProperty("enum").EnumerateArray().Select(static v => v.GetString())));
    }

    [Test]
    public void The_engine_does_not_know_the_presentation_framework()
        => Assert.That(typeof(INotaro).Assembly.GetReferencedAssemblies().Select(static a => a.Name), Has.None.StartsWith("Spectre"));

    private static async Task<(int ExitCode, string Output, string Error)> Run(string[] arguments)
    {
        using StringWriter output = new(), error = new();
        using var signals = new SignalMonitor();
        int exitCode = await new CliApplication(output, error, signals).RunAsync(arguments);
        return (exitCode, output.ToString(), error.ToString());
    }

    /// <summary>On Windows, redirected output is written in the code page of the console, which cannot show most characters.</summary>
    [Test]
    public async Task The_json_report_survives_every_code_page()
    {
        using var cli = new CliSandbox();
        const string name = "grün✓🎉.yaml";
        CliResult result = await cli.Json("verify", ["--config", name], "pass");
        Assert.That(result.Output.Where(static c => !char.IsAscii(c)), Is.Empty);
        Assert.That(result.Json.GetProperty("diagnostics")[0].GetProperty("message").GetString(), Does.Contain(name));
    }
}