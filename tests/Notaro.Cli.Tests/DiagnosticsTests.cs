using System.Text.Json;

namespace Notaro.Cli.Tests;

/// <summary>What an integration tells is shown, and decides nothing.</summary>
[Parallelizable(ParallelScope.All)]
[FixtureLifeCycle(LifeCycle.InstancePerTestCase)]
public sealed class DiagnosticsTests : IDisposable
{
    private readonly CliSandbox _cli = new();

    public void Dispose() => _cli.Dispose();

    [Test]
    public async Task Diagnostics_of_integrations_belong_to_the_invocation_or_to_one_occurrence()
    {
        (CliResult result, _) = await _cli.Native("declare:all:a#1,a#2:tell=x.scope/2/Everything begin:a#1:tell=x.part/1/First begin:a#2:tell=x.part/1/First end:a#1:auto:tell=x.end/3/Done end:a#2:auto");
        Assert.That(Told(result), Is.EqualTo(new[]
        {
            ("x.scope", "warning", "Everything", null), ("x.part", "info", "First", "a#1"), ("x.part", "info", "First", "a#2"), ("x.end", "error", "Done", "a#1"),
        }));
        Contracts.AssertMatches("report.schema.json", result.Json);
        Assert.That(result.Json.GetProperty("validation").GetProperty("parts").EnumerateArray().Select(static p => p.GetProperty("partId").GetString()), Is.EqualTo(new[] { "a#1", "a#2" }), "a diagnostic creates no part");
    }

    /// <summary>The same script with and without diagnostics, whose worst content is an error.</summary>
    [TestCase("declare:all:a{0} begin:a{0} end:a:auto{0}")]
    [TestCase("declare:all:a{0} begin:a:ineligible{0} end:a:Succeeded{0}")]
    [TestCase("declare:all:a{0} begin:a:partial{0} end:a:Failed{0} exit:1")]
    [TestCase("declare:all:a{0} begin:a{0} end:a:skipped{0}")]
    [TestCase("declare:all:a!{0} begin:a!{0} end:a!:auto{0}")]
    [TestCase("declare:all:a{0} begin:a:noreuse{0} end:a:Failed{0} exit:3")]
    [TestCase("declare:some:{0}")]
    public async Task Diagnostics_of_integrations_change_no_outcome(string script)
    {
        using var other = new CliSandbox();
        (CliResult silent, string[] expected) = await other.Native(script.Replace("{0}", "", StringComparison.Ordinal));
        (CliResult telling, string[] log) = await _cli.Native(script.Replace("{0}", ":tell=provider.failed/3/Broken:tell=x.y/0/Odd", StringComparison.Ordinal));
        Assert.That(log, Is.EqualTo(expected));
        Assert.That(Facts(telling), Is.EqualTo(Facts(silent)));
        Assert.That(Told(telling).Select(static t => t.Severity), Does.Contain("error"));

        static object Facts(CliResult r) => (r.ExitCode, r.Text("outcome"), r.Node("execution"), r.Node("evidence"), r.Node("composition"),
            string.Join(';', r.Json.GetProperty("validation").GetProperty("parts").EnumerateArray().Select(static p => $"{p.GetProperty("verification")} {p.GetProperty("execution")} {p.GetProperty("evidence")}")));
    }

    [Test]
    public async Task Retries_repeat_no_diagnostic_and_may_differ_in_them()
    {
        (CliResult result, string[] log) = await _cli.Native(
            "declare:all:a:tell=x.a/1/One declare:all:a:tell=x.a/1/One declare:all:a declare:all:a:tell=x.a/2/Two "
            + "begin:a:tell=x.b/1/One begin:a:tell=x.b/1/One begin:a begin:a:tell=x.b/1/Two "
            + "end:a:Succeeded:tell=x.c/1/One end:a:Succeeded:tell=x.c/1/One end:a:Succeeded end:a:Succeeded:tell=x.c/3/Two");
        Assert.That(log, Is.EqualTo(new[] { "plan a=NotVerified", "begin a NotVerified", "end a Attested" }.SelectMany(static l => Enumerable.Repeat(l, 4))));
        Assert.That(Told(result).Select(static t => (t.Code, t.Message, t.Part)), Is.EqualTo(new[]
        {
            ("x.a", "One", null), ("x.a", "Two", null), ("x.b", "One", "a"), ("x.b", "Two", "a"), ("x.c", "One", "a"), ("x.c", "Two", "a"),
        }));
        Assert.That((result.ExitCode, result.Node("composition")), Is.EqualTo((0, "registered")));
        Assert.That((await _cli.Json("verify", [], "native")).ExitCode, Is.Zero);
    }

    [Test]
    public async Task A_rejected_request_tells_nothing()
    {
        (CliResult result, _) = await _cli.Native("begin:a begin:a:partial:tell=x.a/1/One end:a:Succeeded end:a:Failed:tell=x.b/1/Two");
        Assert.That(result.ExitCode, Is.EqualTo(2));
        Assert.That(result.Codes, Is.All.EqualTo("invocation.protocol"));
    }

    [Test]
    public async Task Odd_diagnostics_are_bounded_and_cannot_disturb_a_terminal()
    {
        string odd = Uri.EscapeDataString("[red]a[/]\u001b[31mb\u001b]0;title\ac\r\n\u009b2Jd\u202ee\0 \u2028f"), many = string.Concat(Enumerable.Range(0, 30).Select(static i => $":tell=x.many/1/{i}"));
        string script = $"declare:some::tell=x.odd/1/{odd}:tell=x.severity/7/Unknown:tell=x.severity/0/None:tell=Not%20a%20code/1/Code:tell=x.long/1/{new string('x', 3000)}:tell=x.empty/1/ begin:a{many} end:a:auto";
        (CliResult result, _) = await _cli.Native(script);
        var told = Told(result);
        Assert.That(result.ExitCode, Is.Zero);
        Assert.That(told[0].Message, Is.EqualTo("[red]a[/]bc de f"));
        Assert.That(told[1..4].Select(static t => (t.Code, t.Severity)), Is.EqualTo(new[] { ("x.severity", "warning"), ("x.severity", "warning"), ("integration.diagnostic", "info") }));
        Assert.That(told[4].Message, Is.EqualTo(new string('x', 1000) + "..."));
        Assert.That(told[5].Message, Is.Empty);
        Assert.That(told.Count(static t => t.Code == "x.many"), Is.EqualTo(20));
        Assert.That(told.Count(static t => t is { Code: "integration.diagnostics-dropped", Part: "a" }), Is.EqualTo(1));

        _cli.Environment["SCRIPT"] = script;
        CliResult text = await _cli.Run(["run", "--force", "--", .. CliSandbox.Validator("native")]);
        Assert.That((text.ExitCode, text.Error.Contains('\u001b'), text.Error.Contains('\a')), Is.EqualTo((0, false, false)), text.Error);
        Assert.That(text.Error, Does.Contain("info x.odd: [red]a[/]bc de f"));
    }

    [Test]
    public async Task Text_names_the_parts_of_one_diagnostic_once()
    {
        _cli.Environment["SCRIPT"] = "begin:a:tell=x.why/2/Because:tell=x.other/1/Detail begin:b:tell=x.why/2/Because end:a:auto end:b:auto";
        CliResult text = await _cli.Run(["run", "--", .. CliSandbox.Validator("native")]), quiet = await _cli.Run(["run", "--quiet", "--", .. CliSandbox.Validator("native")]);
        Assert.That(text.Error, Does.Contain("warning x.why: Because [tests/a.csproj, tests/b.csproj]").And.Contain("info x.other: Detail [tests/a.csproj]"));
        Assert.That(quiet.Error.Trim(), Is.EqualTo("warning x.why: Because [tests/a.csproj, tests/b.csproj]"));
    }

    private static (string Code, string Severity, string Message, string? Part)[] Told(CliResult result) =>
        [.. result.Json.GetProperty("diagnostics").EnumerateArray().Select(static d => (Get(d, "code")!, Get(d, "severity")!, Get(d, "message")!, Get(d, "partId"))).Where(static d => d.Item1 != "composition.incomplete")];

    private static string? Get(JsonElement element, string name) => element.TryGetProperty(name, out JsonElement value) ? value.GetString() : null;
}