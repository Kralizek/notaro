using System.Diagnostics;
using System.Text.Json;

using Notaro.Engine.IntegrationTests;

namespace Notaro.Cli.Tests;

internal sealed record CliResult(int ExitCode, string Output, string Error)
{
    public JsonElement Json => JsonElement.Parse(Output);

    public string Text(string property) => Json.GetProperty(property).GetString()!;

    public string Node(string property) => Json.GetProperty("validation").GetProperty(property).GetString()!;

    public string[] Codes => [.. Json.GetProperty("diagnostics").EnumerateArray().Select(static d => d.GetProperty("code").GetString()!)];
}

/// <summary>The built executable, with its environment.</summary>
internal sealed class CliProcess(string directory)
{
    public Dictionary<string, string> Environment { get; init; } = [];

    public Process Start(string[] arguments)
    {
        var start = new ProcessStartInfo("dotnet") { WorkingDirectory = directory, RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true };
        if (OperatingSystem.IsWindows())
        {
            // So that a test can cancel it without cancelling itself.
            start.CreateNewProcessGroup = true;
        }

        foreach (string argument in (string[])["exec", Path.Combine(AppContext.BaseDirectory, "notaro.dll"), .. arguments])
        {
            start.ArgumentList.Add(argument);
        }

        foreach ((string name, string value) in Environment)
        {
            start.Environment[name] = value;
        }

        return Process.Start(start)!;
    }
}

/// <summary>A repository, and the built executable run in it.</summary>
internal sealed class CliSandbox : IDisposable
{
    private readonly GitSandbox _git = new();

    public CliSandbox()
    {
        Repository = _git.CreateRepository("repository");
        GitSandbox.Write(Repository, "source.txt", "1");
        GitSandbox.Commit(Repository);
    }

    public string Repository { get; }

    public Dictionary<string, string> Environment { get; } = new() { ["NOTARO_ATTESTER"] = "tester" };

    public string Marker => _git.Path("marker");

    public int Executions => File.Exists(Marker) ? File.ReadAllLines(Marker).Length : 0;

    public string Path(string name) => _git.Path(name);

    public static string[] Validator(params string[] arguments) => ["dotnet", "exec", typeof(CliSandbox).Assembly.Location, .. arguments];

    public Task<CliResult> Json(string operation, string[] options, params string[] command) => Run([operation, "--format", "json", .. options, "--", .. Validator(command)]);

    public async Task<CliResult> Run(params string[] arguments)
    {
        using Process process = Start(arguments);
        return await Complete(process);
    }

    public Process Start(params string[] arguments) => new CliProcess(Repository) { Environment = new(Environment) { ["MARKER"] = Marker, ["NOTARO_FORCE"] = Environment.GetValueOrDefault("NOTARO_FORCE", "") } }.Start(arguments);

    /// <summary>Runs the scripted integration, always as the same command, and returns what it was told.</summary>
    public async Task<(CliResult Result, string[] Log)> Native(string script, params string[] options)
    {
        string log = Marker + ".log";
        File.Delete(log);
        Environment["SCRIPT"] = script;
        CliResult result = await Json("run", options, "native");
        return (result, File.Exists(log) ? File.ReadAllLines(log) : []);
    }

    public static async Task<CliResult> Complete(Process process)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        Task<string> output = process.StandardOutput.ReadToEndAsync(timeout.Token), error = process.StandardError.ReadToEndAsync(timeout.Token);
        await process.WaitForExitAsync(timeout.Token);
        return new CliResult(process.ExitCode, await output, await error);
    }

    public void Dispose() => _git.Dispose();
}