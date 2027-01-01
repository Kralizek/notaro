using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;

using Notaro.Engine.IntegrationTests;

namespace Notaro.Cli.Tests;

/// <summary>Explicit invocations of a command in which a native integration takes part.</summary>
[Parallelizable(ParallelScope.All)]
[FixtureLifeCycle(LifeCycle.InstancePerTestCase)]
public sealed class ParticipationTests : IDisposable
{
    private const string Both = "declare:all:a,b begin:a begin:b end:a:auto end:b:auto";
    private readonly CliSandbox _cli = new();

    public void Dispose() => _cli.Dispose();

    [Test]
    public async Task Parts_get_their_own_evidence_and_the_command_only_a_structure()
    {
        (CliResult first, string[] log) = await _cli.Native(Both);
        Assert.That(log, Is.EqualTo(new[] { "plan a=NotVerified,b=NotVerified", "begin a NotVerified", "begin b NotVerified", "end a Attested", "end b Attested" }));
        Assert.That((first.ExitCode, first.Node("evidence"), first.Node("composition")), Is.EqualTo((0, "notAttempted", "registered")));
        Assert.That(first.Json.GetProperty("integration").GetProperty("participation").GetString(), Is.EqualTo("observed"));
        Contracts.AssertMatches("report.schema.json", first.Json);

        CliResult verify = await _cli.Json("verify", [], "native");
        Assert.That((verify.ExitCode, verify.Codes), Is.EqualTo((0, Array.Empty<string>())));
        Assert.That(Parts(verify).Select(static p => p.Verification), Is.All.EqualTo("verified"));

        // One part loses its evidence, so the structure alone proves nothing and the command starts.
        await _cli.Native("begin:b:noreuse end:b:Failed exit:1", "--force");
        Assert.That((await _cli.Json("verify", [], "native")).ExitCode, Is.EqualTo(1));
        (CliResult second, log) = await _cli.Native(Both);
        Assert.That(log[^4..], Is.EquivalentTo(new[] { "begin a Verified", "begin b NotVerified", "end a NoMutation", "end b Attested" }));
        Assert.That((second.Node("composition"), _cli.Executions), Is.EqualTo(("registered", 3)));
        Assert.That(Parts(second).Select(static p => (p.Execution, p.Evidence)), Is.EqualTo(new[] { ("reused", "unchanged"), ("succeeded", "created") }));
    }

    [Test]
    public async Task An_integration_without_processor_time_is_not_disconnected()
    {
        // Kestrel's default allows a pause of 5 seconds.
        (_, string[] log) = await _cli.Native("stall:8");
        Assert.That(log, Is.EqualTo(new[] { "stall 0" }));
    }

    [Test]
    public async Task A_fully_verified_structure_replaces_the_command_under_every_policy()
    {
        await _cli.Native("declare:all:a,b begin:a begin:b end:a:auto end:b:NoTests");
        Assert.That((await _cli.Json("verify", [], "native")).ExitCode, Is.EqualTo(1));
        Assert.That((await _cli.Native(Both)).Result.Node("composition"), Is.EqualTo("registered"));

        foreach (string policy in (string[])["optional", "expected", "required"])
        {
            CliResult reused = await _cli.Json("run", ["--integration", policy], "native");
            Assert.That((reused.ExitCode, reused.Node("execution"), _cli.Executions), Is.EqualTo((0, "reused", 2)));
        }

        Assert.That((await _cli.Json("verify", [], "native")).ExitCode, Is.Zero);

        Assert.That((await _cli.Native("declare:all:a begin:a begin:b end:a:auto end:b:auto", "--force")).Result.Node("composition"), Is.EqualTo("incomplete"), "b was not declared");
    }

    [Test]
    public async Task A_disabled_part_stays_in_the_structure_and_prevents_verification()
    {
        (CliResult result, string[] log) = await _cli.Native("declare:all:a,b! begin:a begin:b! end:a:auto end:b!:auto");
        Assert.That(log, Does.Contain("begin b! AttestationDisabled").And.Contain("end b! EvidenceNotEligible"));
        Assert.That((result.ExitCode, result.Node("composition")), Is.EqualTo((0, "registered")));

        CliResult verify = await _cli.Json("verify", [], "native");
        Assert.That((verify.ExitCode, verify.Node("verification")), Is.EqualTo((1, "missing")));
        Assert.That(Parts(verify).Select(static p => p.Verification), Is.EqualTo(new[] { "verified", "disabled" }));
    }

    [Test]
    public async Task A_failing_command_keeps_the_evidence_of_its_successful_parts()
    {
        await _cli.Native(Both);
        CliResult failed = (await _cli.Native(Both + " exit:3", "--force")).Result;
        Assert.That((failed.ExitCode, failed.Node("evidence"), failed.Node("composition")), Is.EqualTo((1, "invalidated", "notAttempted")));
        Assert.That(Parts(failed).Select(static p => p.Evidence), Is.All.EqualTo("created"));

        CliResult verify = await _cli.Json("verify", [], "native");
        Assert.That((verify.ExitCode, Parts(verify).Length), Is.EqualTo((1, 0)));
        Assert.That((await _cli.Native(Both)).Log, Does.Contain("begin a Verified"));
    }

    [TestCase("declare:all:a begin:a:ineligible end:a:Succeeded", "begin a NotEligible", "end a EvidenceNotEligible")]
    [TestCase("declare:all:a begin:a:partial end:a:Succeeded", "begin a Partial", "end a EvidenceNotEligible")]
    [TestCase("declare:all:a begin:a:ineligible end:a:Failed", "begin a NotEligible", "end a EvidenceNotEligible")]
    [TestCase("declare:all:a begin:a end:a:skipped", "begin a NotVerified", "end a EvidenceNotEligible")]
    [TestCase("declare:all:a begin:a end:a:NoTests", "begin a NotVerified", "end a NoMutation")]
    [TestCase("declare:all:a begin:a end:a:Aborted", "begin a NotVerified", "end a NoMutation")]
    public async Task Unproven_parts_never_create_any_evidence(string script, string begun, string ended)
    {
        (CliResult result, string[] log) = await _cli.Native(script);
        Assert.That(log[^2..], Is.EqualTo(new[] { begun, ended }));
        Assert.That((result.ExitCode, result.Node("evidence"), result.Node("composition")), Is.EqualTo((0, "notAttempted", "incomplete")));
        Assert.That((await _cli.Native("begin:a")).Log, Does.Contain("begin a NotVerified"));
        Assert.That((await _cli.Json("verify", [], "native")).ExitCode, Is.EqualTo(1), "no generic fallback");
    }

    [Test]
    public async Task Skips_and_ineligible_failures_keep_earlier_evidence_but_real_failures_remove_it()
    {
        const string Probe = "begin:a";
        await _cli.Native("begin:a end:a:auto");
        await _cli.Native("begin:a:noreuse end:a:skipped");
        await _cli.Native("begin:a:ineligible end:a:Failed exit:1");
        Assert.That((await _cli.Native(Probe)).Log, Does.Contain("begin a Verified"));
        (_, string[] log) = await _cli.Native("begin:a:noreuse end:a:Failed exit:1");
        Assert.That(log, Is.EqualTo(new[] { "begin a ReuseNotSupported", "end a Invalidated" }));
        Assert.That((await _cli.Native(Probe)).Log, Does.Contain("begin a NotVerified"));
    }

    [Test]
    public async Task Obsolete_evidence_for_the_whole_command_is_removed()
    {
        await _cli.Native("");
        Assert.That((await _cli.Json("verify", [], "native")).ExitCode, Is.Zero);
        CliResult incomplete = (await _cli.Native("begin:a:ineligible end:a:Succeeded", "--force", "--events-output", _cli.Path("events"))).Result;
        Assert.That((incomplete.ExitCode, incomplete.Node("evidence")), Is.EqualTo((0, "invalidated")));
        Assert.That(File.ReadAllText(_cli.Path("events")), Does.Contain("\"reason\":\"structural\""));
        Assert.That((await _cli.Json("verify", [], "native")).ExitCode, Is.EqualTo(1));

        await _cli.Native("");
        CliResult replaced = (await _cli.Native(Both, "--force")).Result;
        Assert.That((replaced.Node("evidence"), replaced.Node("composition")), Is.EqualTo(("notAttempted", "registered")));
    }

    [Test]
    public async Task Obsolete_evidence_is_removed_even_when_inputs_change_or_the_run_is_cancelled()
    {
        await _cli.Native("");
        CliResult changed = (await _cli.Native("begin:a touch:source.txt end:a:Succeeded", "--force")).Result;
        Assert.That((changed.ExitCode, changed.Node("evidence"), Parts(changed)[0].Evidence), Is.EqualTo((3, "invalidated", "inputsChanged")));
        GitSandbox.Git(_cli.Repository, "checkout", "-q", "source.txt");
        Assert.That((await _cli.Json("verify", [], "native")).ExitCode, Is.EqualTo(1));

        if (!OperatingSystem.IsWindows())
        {
            await _cli.Native("");
            File.Delete(_cli.Marker + ".log");
            _cli.Environment["SCRIPT"] = "begin:a wait";
            using Process process = _cli.Start(["run", "--force", "--format", "json", "--", .. CliSandbox.Validator("native")]);
            Assert.That(() => File.Exists(_cli.Marker + ".log"), Is.True.After(20_000, 50));
            process.Signal(PosixSignal.SIGTERM);
            CliResult cancelled = await CliSandbox.Complete(process);
            Assert.That((cancelled.ExitCode, cancelled.Node("evidence"), Parts(cancelled)[0].Execution), Is.EqualTo((2, "invalidated", "incomplete")));
        }
    }

    [Test]
    public async Task Inputs_that_changed_before_a_part_started_disable_its_evidence()
    {
        (CliResult result, string[] log) = await _cli.Native("declare:all:a touch:source.txt begin:a end:a:auto");
        Assert.That(log[^2..], Is.EqualTo(new[] { "begin a NotEligible", "end a InputsChanged" }));
        Assert.That(result.ExitCode, Is.EqualTo(3));
    }

    [TestCase("begin:a", 0, 2)]
    [TestCase("begin:a exit:1", 1, 1)]
    [TestCase("begin:a end:a:Reused", 0, 2)]
    [TestCase("begin:a begin:a:partial end:a:auto", 0, 2)]
    [TestCase("begin:a end:a:Succeeded end:a:Failed", 0, 2)]
    [TestCase("version:9 begin:a", 0, 2)]
    [TestCase("declare:all:a,a", 0, 2)]
    public async Task Protocol_violations_fail_the_invocation_but_not_the_child(string script, int child, int exitCode)
    {
        CliResult result = (await _cli.Native(script)).Result;
        Assert.That((result.ExitCode, result.Json.GetProperty("childExitCode").GetInt32()), Is.EqualTo((exitCode, child)), result.Output);
        Assert.That((await _cli.Json("verify", [], "native")).ExitCode, Is.EqualTo(1), "no generic fallback");
    }

    [Test]
    public async Task Retried_requests_are_idempotent()
    {
        (CliResult result, string[] log) = await _cli.Native("declare:all:a declare:all:a begin:a begin:a end:a:Succeeded end:a:Succeeded");
        Assert.That(log.Count(static l => l == "end a Attested"), Is.EqualTo(2));
        Assert.That((result.ExitCode, Parts(result).Length, result.Node("composition")), Is.EqualTo((0, 1, "registered")));
    }

    [Test]
    public async Task A_retried_later_declaration_gets_its_first_answer()
    {
        await _cli.Native("begin:a end:a:Succeeded");
        (_, string[] log) = await _cli.Native("declare:all:b declare:all:a#2 begin:a#3:noreuse end:a#3:Failed declare:all:a#2 declare:all:a#4");
        Assert.That(log.Where(static l => l.StartsWith("plan a", StringComparison.Ordinal)), Is.EqualTo(new[] { "plan a#2=Verified", "plan a#2=Verified", "plan a#4=NotVerified" }));
    }

    [Test]
    public async Task Repeated_executions_are_separate_and_a_later_failure_counts()
    {
        (CliResult result, _) = await _cli.Native("declare:all:a#1 begin:a#1 end:a#1:Succeeded declare:all:a#2 begin:a#2:noreuse end:a#2:Failed");
        Assert.That(Parts(result).Select(static p => p.Evidence), Is.EqualTo(new[] { "created", "invalidated" }));
        Assert.That((result.ExitCode, result.Node("composition")), Is.EqualTo((0, "incomplete")));
        Assert.That((await _cli.Native("begin:a")).Log, Does.Contain("begin a NotVerified"));
    }

    [Test]
    public async Task A_nested_wrapper_is_rejected_and_prevents_evidence_for_the_outer_command()
    {
        (CliResult result, string[] log) = await _cli.Native("nested");
        Assert.That(log, Is.EqualTo(new[] { "nested 2" }));
        Assert.That((result.ExitCode, result.Node("evidence"), result.Node("composition"), _cli.Executions), Is.EqualTo((0, "notAttempted", "incomplete", 1)));
        Assert.That((await _cli.Json("verify", [], "native")).ExitCode, Is.EqualTo(1));
    }

    [Test]
    public async Task Inputs_that_depend_on_the_validation_need_an_early_declaration()
    {
        UsePlugin();
        (CliResult result, string[] log) = await _cli.Native("declare:all:a begin:a end:a:auto begin:late end:late:auto");
        Assert.That(log, Does.Contain("end a Attested").And.Contain("begin late NotEligible"), result.Output);
        Assert.That((await _cli.Native("declare:all:a begin:a")).Log, Does.Contain("plan a=Verified").And.Contain("begin a Verified"));
    }

    [Test]
    public async Task A_provider_that_breaks_during_the_command_fails_only_the_invocation()
    {
        UsePlugin();
        (CliResult result, string[] log) = await _cli.Native("declare:all:a break begin:a end:a:Succeeded");
        Assert.That(log[^2..], Is.EqualTo(new[] { "begin a NotEligible", "end a EvidenceNotEligible" }));
        Assert.That((result.ExitCode, result.Node("execution"), result.Codes[0], Parts(result)[0].Verification), Is.EqualTo((2, "succeeded", "provider.failed", "error")));

        CliResult before = (await _cli.Native("begin:a")).Result;
        Assert.That((before.ExitCode, before.Codes[0], _cli.Executions), Is.EqualTo((2, "provider.failed", 1)), "it is found before the command starts");
    }

    private void UsePlugin()
    {
        string command = string.Join(", ", CliSandbox.Validator("plugin-input").Select(static a => JsonSerializer.Serialize(a)));
        GitSandbox.Write(_cli.Repository, "notaro.yaml", $"version: 1\nroot: true\ninputs: {{source: {{kind: git}}, custom: {{kind: plugin, settings: {{command: [{command}]}}}}}}\nstore: {{kind: git}}\n");
    }

    [Test]
    public async Task The_endpoint_is_private()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Ignore("Windows protects the temporary folder of the user instead.");
        }

        Assert.That((await _cli.Native("mode")).Log, Is.EqualTo(new[] { "mode UserExecute, UserWrite, UserRead" }));
    }

    private static (string Identity, string Verification, string Execution, string Evidence)[] Parts(CliResult result) =>
        [.. result.Json.GetProperty("validation").GetProperty("parts").EnumerateArray().Select(static p => (Get(p, "identity"), Get(p, "verification"), Get(p, "execution"), Get(p, "evidence")))];

    private static string Get(JsonElement element, string name) => element.GetProperty(name).GetString()!;
}