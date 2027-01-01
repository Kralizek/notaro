using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;

using Notaro.Engine.IntegrationTests;

namespace Notaro.Cli.Tests;

/// <summary>Behavior of the built executable around a wrapped command.</summary>
[Parallelizable(ParallelScope.All)]
[FixtureLifeCycle(LifeCycle.InstancePerTestCase)]
public sealed partial class ExecutionTests : IDisposable
{
    private static readonly string[] s_none = [];
    private readonly CliSandbox _cli = new();

    public void Dispose() => _cli.Dispose();

    /// <summary>Starting a process is the largest part of the time of these operations on Windows.</summary>
    [Test]
    public async Task Everyday_operations_start_few_Git_processes()
    {
        GitSandbox.Git(_cli.Path("."), "init", "-q", "--bare", "remote.git");
        GitSandbox.Git(_cli.Repository, "remote", "add", "origin", _cli.Path("remote.git"));
        // The sandbox sets the attester, which would hide the process that asks Git for a name.
        Assert.That(_cli.Environment.Remove("NOTARO_ATTESTER"), Is.True);
        _ = await _cli.Json("run", s_none, "exit", "0");
        Assert.That((await _cli.Run("publish")).ExitCode, Is.Zero);

        Assert.That(await Commands(() => _cli.Json("run", s_none, "exit", "0")), Is.EquivalentTo((string[])["for-each-ref", "ls-files", "ls-files"]));
        Assert.That(await Commands(() => _cli.Json("verify", s_none, "exit", "0")), Is.EquivalentTo((string[])["for-each-ref", "ls-files", "ls-files"]));
        Assert.That(await Commands(() => _cli.Run("refresh")), Is.EquivalentTo((string[])["for-each-ref", "ls-remote", "ls-tree", "remote"]));
        _ = await _cli.Json("run", s_none, "exit", "0", "again");
        Assert.That(await Commands(() => _cli.Run("publish")), Is.EquivalentTo((string[])["fast-import", "for-each-ref", "ls-remote", "ls-tree", "push", "remote", "update-ref", "update-ref"]));

        async Task<string[]> Commands(Func<Task<CliResult>> action)
        {
            string trace = Directory.CreateDirectory(_cli.Path("trace-" + Guid.NewGuid().ToString("N"))).FullName;
            _cli.Environment["GIT_TRACE2_EVENT"] = trace;
            CliResult result = await action();
            _ = _cli.Environment.Remove("GIT_TRACE2_EVENT");
            Assert.That(result.ExitCode, Is.Zero, result.Output + result.Error);
            return [.. Directory.EnumerateFiles(trace).SelectMany(File.ReadLines).Select(static line => System.Text.Json.JsonElement.Parse(line))
                // Git starts other processes below its own; their session is a path.
                .Where(static e => e.GetProperty("event").GetString() == "cmd_name" && !e.GetProperty("sid").GetString()!.Contains('/', StringComparison.Ordinal))
                .Select(static e => e.GetProperty("name").GetString()!)];
        }
    }

    [Test]
    public async Task A_successful_command_is_executed_once()
    {
        CliResult cold = await _cli.Json("verify", s_none, "exit", "0");
        Assert.That((cold.ExitCode, cold.Text("outcome"), _cli.Executions), Is.EqualTo((1, "missing", 0)));

        CliResult first = await _cli.Json("run", s_none, "exit", "0");
        Assert.That((first.ExitCode, first.Node("execution"), first.Node("evidence"), _cli.Executions), Is.EqualTo((0, "succeeded", "created", 1)));

        _cli.Environment["NOTARO_ATTESTER"] = "someone else";
        CliResult warm = await _cli.Json("run", s_none, "exit", "0"), verified = await _cli.Json("verify", s_none, "exit", "0");
        Assert.That((warm.ExitCode, warm.Node("execution"), warm.Node("evidence"), _cli.Executions), Is.EqualTo((0, "reused", "unchanged", 1)));
        Assert.That(verified.ExitCode, Is.Zero);
        Assert.That(warm.Json.GetProperty("validation").GetProperty("attestation").GetProperty("attester").GetString(), Is.EqualTo("tester"));
        Assert.That(warm.Json.TryGetProperty("childExitCode", out _), Is.False);
    }

    [Test]
    public async Task Force_executes_again_and_a_failure_invalidates()
    {
        string flag = _cli.Path("flag");
        string[] command = ["touch", flag, "0"];
        await _cli.Json("run", s_none, command);
        Assert.That((await _cli.Json("run", ["--force"], command)).Node("execution"), Is.EqualTo("succeeded"));
        _cli.Environment["NOTARO_FORCE"] = "true";
        Assert.That((await _cli.Json("run", s_none, command)).Node("verification"), Is.EqualTo("notEvaluated"));
        Assert.That(_cli.Executions, Is.EqualTo(3));

        // The same command fails now, for a reason that is not one of its inputs.
        File.Delete(flag);
        Directory.CreateDirectory(flag);
        CliResult failed = await _cli.Json("run", s_none, command);
        Assert.That((failed.ExitCode, failed.Text("outcome"), failed.Node("evidence")), Is.EqualTo((1, "failed", "invalidated")));
        _cli.Environment.Remove("NOTARO_FORCE");
        Assert.That((await _cli.Json("verify", s_none, command)).ExitCode, Is.EqualTo(1));

        Directory.Delete(flag);
        Assert.That((await _cli.Json("run", s_none, command)).Node("evidence"), Is.EqualTo("created"));
        Assert.That((await _cli.Json("verify", s_none, command)).ExitCode, Is.Zero);
    }

    [TestCase("0", 3, "inputsChanged")]
    [TestCase("5", 1, "failed")]
    public async Task Changed_inputs_leave_no_evidence(string childExitCode, int exitCode, string outcome)
    {
        string[] command = ["touch", "source.txt", childExitCode];
        CliResult result = await _cli.Json("run", s_none, command);
        Assert.That((result.ExitCode, result.Text("outcome"), result.Node("evidence")), Is.EqualTo((exitCode, outcome, "inputsChanged")));

        Assert.That((await _cli.Json("verify", s_none, command)).ExitCode, Is.EqualTo(1));
        GitSandbox.Git(_cli.Repository, "checkout", "-q", "source.txt");
        Assert.That((await _cli.Json("verify", s_none, command)).ExitCode, Is.EqualTo(1));
    }

    [Test]
    public async Task Exit_codes_of_the_child_are_reported_and_optionally_returned()
    {
        CliResult mapped = await _cli.Json("run", s_none, "exit", "42"), preserved = await _cli.Json("run", ["--preserve-exit-code"], "exit", "42");
        Assert.That((mapped.ExitCode, mapped.Json.GetProperty("childExitCode").GetInt32()), Is.EqualTo((1, 42)));
        Assert.That((preserved.ExitCode, preserved.Json.GetProperty("exitCode").GetInt32()), Is.EqualTo((42, 42)));
    }

    [Test]
    public async Task Operational_errors_outrank_the_result_of_the_child()
    {
        CliResult start = await _cli.Run("run", "--format", "json", "--", "notaro-test-missing-executable");
        Assert.That((start.ExitCode, start.Node("execution")), Is.EqualTo((2, "notStarted")));
        Assert.That(start.Codes, Is.EqualTo(new[] { "process.start-failed" }));

        await _cli.Json("run", s_none, "exit", "0");
        CliResult broken = await _cli.Json("run", ["--preserve-exit-code"], "delete", Path.Combine(_cli.Repository, ".git", "notaro"));
        Assert.That((broken.ExitCode, broken.Node("execution"), broken.Node("evidence")), Is.EqualTo((2, "succeeded", "error")));
        Assert.That(broken.Json.GetProperty("childExitCode").GetInt32(), Is.Zero);
    }

    [Test]
    public async Task Invalid_configuration_stops_before_the_command()
    {
        GitSandbox.Write(_cli.Repository, "notaro.yaml", "version: 1\nroot: true\ninputz: {}\n");
        CliResult result = await _cli.Json("run", s_none, "exit", "0");
        Assert.That((result.ExitCode, result.Codes[0], _cli.Executions), Is.EqualTo((2, "configuration.invalid", 0)));
    }

    [Test]
    public async Task Integration_policies_control_generic_evidence()
    {
        await _cli.Json("run", s_none, "exit", "0");
        CliResult ignored = await _cli.Json("verify", ["--integration", "expected"], "exit", "0");
        Assert.That((ignored.ExitCode, ignored.Codes[0]), Is.EqualTo((1, "integration.generic-evidence-ignored")));

        CliResult expected = await _cli.Json("run", ["--integration", "expected"], "arguments");
        Assert.That((expected.ExitCode, expected.Node("evidence"), expected.Codes[0]), Is.EqualTo((0, "notAttempted", "integration.silent")));
        CliResult required = await _cli.Json("run", ["--integration", "required"], "arguments");
        Assert.That((required.ExitCode, required.Node("execution"), required.Node("evidence")), Is.EqualTo((2, "succeeded", "notAttempted")));
        Assert.That((await _cli.Json("verify", s_none, "arguments")).ExitCode, Is.EqualTo(1));
    }

    [Test]
    public async Task Aliases_must_match_exactly()
    {
        string command = string.Join(", ", CliSandbox.Validator("exit", "0").Select(static a => JsonSerializer.Serialize(a)));
        GitSandbox.Write(_cli.Repository, "notaro.yaml", $"version: 1\nroot: true\ninputs: {{source: {{kind: git}}}}\nstore: {{kind: git}}\naliases:\n  tests:\n    command: [{command}]\n");

        CliResult automatic = await _cli.Json("run", s_none, "exit", "0");
        Assert.That(automatic.ExitCode, Is.Zero, automatic.Output);
        Assert.That(automatic.Node("identity"), Does.StartWith("alias:tests:sha256:"));
        Assert.That((await _cli.Json("verify", ["--alias", "tests"], "exit", "0")).ExitCode, Is.Zero);
        CliResult mismatch = await _cli.Json("run", ["--alias", "tests"], "exit", "1");
        Assert.That((mismatch.ExitCode, mismatch.Codes[0]), Is.EqualTo((2, "alias.mismatch")));
    }

    [Test]
    public async Task Arguments_after_the_boundary_arrive_unchanged()
    {
        string[] arguments = ["", "a b", "--force", "--", "", "\"quoted\"", "it's", "\\", "a\\\"b", "new\nline", "--help", "-h", "--format=json", "$HOME", "*", "é", " "];
        CliResult result = await _cli.Run(["run", "--", .. CliSandbox.Validator(["arguments", .. arguments])]);

        Assert.That(result.ExitCode, Is.Zero, result.Error);
        Assert.That(JsonSerializer.Deserialize<string[]>(result.Output), Is.EqualTo(arguments), "standard output belongs to the command");
        Assert.That(result.Error, Does.Contain("child error output").And.Contain("notaro run: passed"));

        CliResult shorter = await _cli.Json("verify", s_none, ["arguments", .. arguments[1..]]);
        Assert.That(shorter.ExitCode, Is.EqualTo(1), "an empty argument is part of the identity");
    }

    [Test]
    public async Task Json_is_the_only_standard_output_and_never_styled()
    {
        // The framework turns styling on for some of these even when nothing is a terminal.
        foreach ((string name, string value) in (ReadOnlySpan<(string, string)>)[("GITHUB_ACTIONS", "true"), ("CI", "true"), ("TERM", "xterm-256color"), ("COLORTERM", "truecolor"), ("FORCE_COLOR", "1")])
        {
            _cli.Environment[name] = value;
        }

        CliResult json = await _cli.Json("run", s_none, "arguments", "x");
        Assert.That(json.Text("outcome"), Is.EqualTo("passed"));
        Assert.That(json.Error, Is.EqualTo("[\"x\"]child error output").Or.EqualTo("child error output[\"x\"]"));

        CliResult text = await _cli.Run(["verify", "--", .. CliSandbox.Validator("arguments", "x")]);
        CliResult refresh = await _cli.Run("refresh"), help = await _cli.Run("run", "--help");
        Assert.That(text.Output + text.Error + refresh.Output + refresh.Error + help.Output + help.Error, Does.Not.Contain('\u001b'));
        Assert.That(refresh.ExitCode, Is.EqualTo(2));
        Assert.That(refresh.Error, Does.Contain("sync.no-remote"));

        CliResult quiet = await _cli.Run(["verify", "--quiet", "--", .. CliSandbox.Validator("arguments", "x")]);
        Assert.That((quiet.ExitCode, quiet.Output + quiet.Error), Is.EqualTo((0, "")));
    }

    [Test]
    public async Task Reports_do_not_reveal_arguments_or_inputs()
    {
        CliResult result = await _cli.Json("run", ["--events-output", _cli.Path("events")], "arguments", "top-secret-value");
        Assert.That(result.Output + File.ReadAllText(_cli.Path("events")), Does.Not.Contain("top-secret-value").And.Not.Contain("revision"));
    }

    [Test]
    public async Task Events_describe_the_invocation_in_order()
    {
        string events = _cli.Path("events");
        string[] options = ["--events-output", events];
        CliResult first = await _cli.Json("run", options, "exit", "0");
        await _cli.Json("run", options, "exit", "0");
        await _cli.Json("run", options, "exit", "4");
        await _cli.Json("verify", options, "exit", "0");

        JsonElement[] all = [.. File.ReadAllLines(events).Select(static l => JsonElement.Parse(l))];
        Assert.That(all.Select(static e => e.GetProperty("type").GetString()), Is.EqualTo(new[]
        {
            "validation.verified", "validation.executed", "attestation.created", "invocation.completed",
            "validation.verified", "validation.reused", "invocation.completed",
            "validation.verified", "validation.executed", "attestation.invalidated", "invocation.completed",
            "validation.verified", "invocation.completed",
        }));
        Assert.That(all.Take(4).Select(static e => e.GetProperty("metadata").GetProperty("sequence").GetInt32()), Is.EqualTo(new[] { 1, 2, 3, 4 }));
        Assert.That(all[0].GetProperty("source").GetProperty("id").GetString(), Is.EqualTo(first.Text("invocationId")));
        Contracts.AssertMatches("event.schema.json", all[0]);
    }

    [Test]
    public async Task Concurrent_invocations_append_whole_events_to_one_file()
    {
        string events = _cli.Path("events");
        await File.WriteAllTextAsync(events, "{\"type\":\"earlier\"}\n");
        CliResult[] results = await Task.WhenAll(Enumerable.Range(0, 8).Select(i => _cli.Json("run", ["--events-output", events], "arguments", $"{i}")));
        // Another outcome has other events.
        Assert.That(results.Select(static r => (r.ExitCode, r.Node("evidence"))), Is.All.EqualTo((0, "created")), string.Join('\n', results.Select(static r => r.Output + r.Error)));

        JsonElement[] all = [.. File.ReadAllLines(events).Select(static l => JsonElement.Parse(l))];
        Assert.That(all[0].GetProperty("type").GetString(), Is.EqualTo("earlier"));
        var invocations = all.Skip(1).ToLookup(static e => e.GetProperty("metadata").GetProperty("invocationId").GetString());
        Assert.That(invocations.Select(static i => i.Key), Is.EquivalentTo(results.Select(static r => r.Text("invocationId"))));
        foreach (var invocation in invocations)
        {
            Assert.That(invocation.Select(static e => e.GetProperty("metadata").GetProperty("sequence").GetInt32()), Is.EqualTo(Enumerable.Range(1, 4)));
            Assert.That(invocation.Last().GetProperty("type").GetString(), Is.EqualTo("invocation.completed"));
        }
    }

    [Test]
    public async Task An_unusable_event_destination_stops_before_and_a_broken_one_only_warns()
    {
        CliResult unusable = await _cli.Json("run", ["--events-output", _cli.Path("missing/events")], "exit", "0");
        Assert.That((unusable.ExitCode, unusable.Codes[0], _cli.Executions), Is.EqualTo((2, "events.unavailable", 0)));
        if (OperatingSystem.IsLinux())
        {
            CliResult full = await _cli.Json("run", ["--events-output", "/dev/full"], "exit", "0");
            Assert.That((full.ExitCode, full.Node("evidence"), full.Codes[0]), Is.EqualTo((0, "created", "events.delivery")));
        }
    }

    [Test]
    public async Task A_child_that_is_killed_has_no_result()
    {
        CliResult result = await _cli.Json("run", ["--preserve-exit-code"], "kill");
        Assert.That((result.ExitCode, result.Node("execution"), result.Node("evidence")), Is.EqualTo((2, "aborted", "notAttempted")));
        Assert.That(result.Codes, Is.EqualTo(new[] { "child.aborted" }));
    }

    [TestCase(PosixSignal.SIGTERM)]
    [TestCase(PosixSignal.SIGINT)]
    public async Task Cancellation_ends_the_child_and_still_reports(PosixSignal signal)
    {
        using Process process = _cli.Start(["run", "--format", "json", "--", .. CliSandbox.Validator("wait")]);
        Assert.That(() => _cli.Executions, Is.EqualTo(1).After(20_000, 50));
        Cancel(process, signal);
        CliResult result = await CliSandbox.Complete(process);

        Assert.That((result.ExitCode, result.Node("execution"), result.Codes[0]), Is.EqualTo((2, "aborted", "invocation.cancelled")));
        int child = int.Parse(File.ReadAllText(_cli.Marker), System.Globalization.CultureInfo.InvariantCulture);
        Assert.That(Process.GetProcesses().Any(p => p.Id == child), Is.False);
        Assert.That((await _cli.Json("verify", s_none, "wait")).ExitCode, Is.EqualTo(1));
    }

    /// <summary>Several requests may share an input that does not depend on the validation. The end of the invocation still ends it.</summary>
    [TestCase("root")]
    [TestCase("current")]
    public async Task Cancellation_ends_the_program_of_an_input(string directory)
    {
        string started = _cli.Path("started"), command = string.Join(", ", CliSandbox.Validator("slow-input", started).Select(static a => JsonSerializer.Serialize(a)));
        GitSandbox.Write(_cli.Repository, "notaro.yaml", $"version: 1\nroot: true\ninputs: {{slow: {{kind: executable, settings: {{command: [{command}], workingDirectory: {directory}}}}}}}\nstore: {{kind: git}}\n");
        using Process process = _cli.Start(["run", "--format", "json", "--", .. CliSandbox.Validator("exit", "0")]);
        Assert.That(() => File.Exists(started) && File.ReadAllText(started).EndsWith('\n'), Is.True.After(20_000, 50));
        Cancel(process, PosixSignal.SIGTERM);
        CliResult result = await CliSandbox.Complete(process);

        Assert.That((result.ExitCode, result.Codes[0], _cli.Executions), Is.EqualTo((2, "invocation.cancelled", 0)));
        int[] inputs = [.. File.ReadAllLines(started).Select(static l => int.Parse(l, System.Globalization.CultureInfo.InvariantCulture))];
        Assert.That(() => Process.GetProcesses().Any(p => inputs.Contains(p.Id)), Is.False.After(5_000, 50));
    }

    [Test]
    public async Task Evidence_is_shared_through_publish_and_refresh()
    {
        GitSandbox.Git(_cli.Path("."), "init", "-q", "--bare", "remote.git");
        GitSandbox.Git(_cli.Repository, "remote", "add", "origin", _cli.Path("remote.git"));
        await _cli.Json("run", s_none, "exit", "0");
        CliResult published = await _cli.Run("publish", "--format", "json", "--events-output", _cli.Path("events"));
        Assert.That((published.ExitCode, published.Text("outcome")), Is.EqualTo((0, "completed")));
        Assert.That(File.ReadAllLines(_cli.Path("events"))[0], Does.Contain("store.published"));

        Directory.Delete(Path.Combine(_cli.Repository, ".git", "notaro"), recursive: true);
        CliResult lost = await _cli.Json("run", s_none, "exit", "0");
        Assert.That((lost.ExitCode, lost.Codes[0], _cli.Executions), Is.EqualTo((2, "store.recovery-required", 1)));
        CliResult refreshed = await _cli.Run("refresh", "--format", "json");
        Assert.That((refreshed.ExitCode, refreshed.Codes[0]), Is.EqualTo((0, "sync.warning")));
        Assert.That((await _cli.Json("verify", s_none, "exit", "0")).ExitCode, Is.Zero);
    }

    [Test]
    public async Task Synchronization_of_a_store_without_it_is_not_an_error()
    {
        GitSandbox.Write(_cli.Repository, "notaro.yaml", "version: 1\nroot: true\ninputs: {source: {kind: git}}\nstore: {kind: filesystem, settings: {path: ../evidence}}\n");
        CliResult result = await _cli.Run("publish", "--format", "json");
        Assert.That((result.ExitCode, result.Text("outcome")), Is.EqualTo((0, "notSupported")));
    }

    [Test]
    public async Task Reports_match_their_schema()
    {
        Contracts.AssertMatches("report.schema.json", (await _cli.Json("run", s_none, "exit", "0")).Json);
        Contracts.AssertMatches("report.schema.json", (await _cli.Json("run", s_none, "exit", "3")).Json);
        Contracts.AssertMatches("report.schema.json", (await _cli.Json("verify", s_none, "exit", "0")).Json);
    }

    /// <summary>Windows can send only Ctrl+Break to one process, and it reaches everything that the process started as well.</summary>
    private static void Cancel(Process process, PosixSignal signal)
        => Assert.That(OperatingSystem.IsWindows() ? SendConsoleEvent(1, process.Id) : process.Signal(signal), Is.True);

    [LibraryImport("kernel32.dll", EntryPoint = "GenerateConsoleCtrlEvent")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SendConsoleEvent(int kind, int group);
}