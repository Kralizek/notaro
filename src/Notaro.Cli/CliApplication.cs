using System.Collections.Immutable;

using Notaro.Cli.Commands;
using Notaro.Cli.Presentation;
using Notaro.Invocations;

using Spectre.Console.Cli;

namespace Notaro.Cli;

/// <summary>Configures the command framework and maps everything it reports to the documented output and exit codes.</summary>
internal sealed class CliApplication(TextWriter output, TextWriter error, SignalMonitor signals)
{
    private static readonly string[] s_operations = ["run", "verify", "refresh", "publish"];

    public async Task<int> RunAsync(IReadOnlyList<string> arguments)
    {
        CommandLineArguments line = CommandLineArguments.Split(arguments);
        var terminal = new Terminal(output, error);
        try
        {
            ImmutableArray<string> own = line.Own switch
            {
                [] => throw new CliUsageException("A command is required."),
                // Diagnostic commands of the framework are not part of Notaro's contract.
                ["cli", ..] => throw new CliUsageException("Unknown command 'cli'."),
                ["help"] => ["--help"],
                ["help", var topic] when !topic.StartsWith('-') => [topic, "--help"],
                _ => line.Own,
            };
            return await Create(terminal, line.Command).RunAsync(own, signals.Token);
        }
        catch (Exception e) when (e is CommandAppException or CliUsageException)
        {
            string operation = s_operations.FirstOrDefault(o => line.Own.FirstOrDefault() == o) ?? "unknown";
            var report = new InvocationReport(operation, Guid.CreateVersion7().ToString("D"))
            {
                Outcome = InvocationOutcome.Error,
                ExitCode = ExitCodes.Error,
                Diagnostics = [new Diagnostic(DiagnosticCodes.UsageInvalid, DiagnosticSeverity.Error, $"{e.Message.TrimEnd('.')}. See 'notaro {(operation == "unknown" ? "" : operation + " ")}--help'.")],
            };
            terminal.Write(report, WantsJson(line.Own), quiet: false);
            return report.ExitCode;
        }
    }

    internal CommandApp Create(Terminal terminal, ImmutableArray<string>? command)
    {
        var app = new CommandApp();
        app.Configure(configuration =>
        {
            configuration.SetApplicationName("notaro");
            configuration.SetApplicationVersion(EngineVersion.Current);
            configuration.ConfigureConsole(terminal.Output);
            configuration.PropagateExceptions();
            configuration.SetInterceptor(new BoundaryInterceptor(command));
            configuration.Settings.Registrar.RegisterInstance(terminal);
            configuration.Settings.Registrar.RegisterInstance(signals);
            configuration.AddCommand<RunCommand>("run")
                .WithDescription("Run a validator unless equivalent evidence exists. The command follows '--' and is started exactly as given.")
                .WithExample("run", "--", "dotnet", "test")
                .WithExample("run", "--force", "--", "dotnet", "test");
            configuration.AddCommand<VerifyCommand>("verify")
                .WithDescription("Check whether evidence exists for a validator. The command follows '--' and is never started.")
                .WithExample("verify", "--", "dotnet", "test");
            configuration.AddCommand<RefreshCommand>("refresh").WithDescription("Import shared evidence into the local store.");
            configuration.AddCommand<PublishCommand>("publish").WithDescription("Share local evidence through the store's remote.");
            configuration.AddCommand<VersionCommand>("version").WithDescription("Print the version.");
        });
        return app;
    }

    /// <summary>Invalid arguments still produce a JSON report when one was asked for.</summary>
    private static bool WantsJson(ImmutableArray<string> own)
        => own.Contains("--format=json") || own.Zip(own.Skip(1)).Contains(("--format", "json"));
}

internal sealed class CliUsageException(string message) : Exception(message);