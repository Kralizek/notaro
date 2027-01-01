using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;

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
        string? operation = s_operations.FirstOrDefault(o => line.Own.FirstOrDefault() == o);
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
            return s_operations.Contains(own[0]) && !own.Contains("--help") && !own.Contains("-h") && !HasCryptography()
                ? Fail(DiagnosticCodes.EnvironmentUnsupported, "The OpenSSL library 'libssl' is missing, which .NET needs to compute hashes. Install it, for example with 'apt-get install libssl3'.")
                : await Create(terminal, line.Command).RunAsync(own, signals.Token);
        }
        catch (Exception e) when (e is CommandAppException or CliUsageException)
        {
            return Fail(DiagnosticCodes.UsageInvalid, $"{e.Message.TrimEnd('.')}. See 'notaro {(operation is { } known ? known + " " : "")}--help'.");
        }

        int Fail(string code, string message)
        {
            var report = new InvocationReport(operation ?? "unknown", Guid.CreateVersion7().ToString("D"))
            {
                Outcome = InvocationOutcome.Error,
                ExitCode = ExitCodes.Error,
                Diagnostics = [new Diagnostic(code, DiagnosticSeverity.Error, message)],
            };
            terminal.Write(report, WantsJson(line.Own), quiet: false);
            return report.ExitCode;
        }
    }

    [UnconditionalSuppressMessage("AOT", "IL3050", Justification = "The framework creates generic types only for branches, lookups and flags with values. Notaro has none, and NUnit checks that.")]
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

    /// <summary>On Linux, .NET ends the whole process at the first hash when it finds no OpenSSL. That would look like a crash.</summary>
    private static bool HasCryptography()
    {
        string[] versions = [".4", ".3", ".1.1", ".1.0.2", ".1.0.0", ".10", ""];
        return !OperatingSystem.IsLinux() || Environment.GetEnvironmentVariable("CLR_OPENSSL_VERSION_OVERRIDE") is { Length: > 0 }
            || versions.Any(static v => NativeLibrary.TryLoad("libssl.so" + v, out _));
    }

    /// <summary>Invalid arguments still produce a JSON report when one was asked for.</summary>
    private static bool WantsJson(ImmutableArray<string> own)
        => own.Contains("--format=json") || own.Zip(own.Skip(1)).Contains(("--format", "json"));
}

internal sealed class CliUsageException(string message) : Exception(message);