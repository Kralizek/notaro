using Notaro.Cli.Presentation;
using Notaro.Invocations;

using Spectre.Console.Cli;

namespace Notaro.Cli.Commands;

/// <summary>Translates settings into one engine invocation, and its report into output and exit code.</summary>
internal abstract class OperationCommand<TSettings>(Terminal terminal) : AsyncCommand<TSettings>
    where TSettings : OperationSettings
{
    protected Terminal Terminal => terminal;

    public sealed override async Task<int> ExecuteAsync(CommandContext context, TSettings settings, CancellationToken cancellationToken)
    {
        var options = new InvocationOptions(Environment.CurrentDirectory, settings.Config, settings.Root, settings.EventsOutput, settings.Quiet ? null : terminal.WriteProviderOutput);
        InvocationReport report = await InvokeAsync(options, settings, cancellationToken);
        terminal.Write(report, settings.Json, settings.Quiet);
        return report.ExitCode;
    }

    protected abstract Task<InvocationReport> InvokeAsync(InvocationOptions options, TSettings settings, CancellationToken cancellationToken);
}

internal sealed class RunCommand(Terminal terminal, SignalMonitor signals) : OperationCommand<RunSettings>(terminal)
{
    public const string ForceVariable = Native.NativeLink.ForceVariable;

    protected override Task<InvocationReport> InvokeAsync(InvocationOptions options, RunSettings settings, CancellationToken cancellationToken)
    {
        bool force = settings.Force || Environment.GetEnvironmentVariable(ForceVariable) switch
        {
            null or "" or "false" => false,
            "true" => true,
            _ => throw new CliUsageException($"{ForceVariable} must be 'true' or 'false'."),
        };
        var child = new ChildProcess(signals, outputToError: settings.Json);
        return CommandInvocation.RunAsync(new CommandOptions(options, settings.Command, settings.Alias, settings.Policy, force, settings.PreserveExitCode), child, cancellationToken);
    }
}

internal sealed class VerifyCommand(Terminal terminal) : OperationCommand<ValidatorSettings>(terminal)
{
    protected override Task<InvocationReport> InvokeAsync(InvocationOptions options, ValidatorSettings settings, CancellationToken cancellationToken)
        => CommandInvocation.VerifyAsync(new CommandOptions(options, settings.Command, settings.Alias, settings.Policy), cancellationToken);
}

internal sealed class RefreshCommand(Terminal terminal) : OperationCommand<OperationSettings>(terminal)
{
    protected override Task<InvocationReport> InvokeAsync(InvocationOptions options, OperationSettings settings, CancellationToken cancellationToken)
        => Terminal.WithProgressAsync("Refreshing evidence", !settings.Json && !settings.Quiet, () => SynchronizationInvocation.RefreshAsync(options, cancellationToken));
}

internal sealed class PublishCommand(Terminal terminal) : OperationCommand<OperationSettings>(terminal)
{
    protected override Task<InvocationReport> InvokeAsync(InvocationOptions options, OperationSettings settings, CancellationToken cancellationToken)
        => Terminal.WithProgressAsync("Publishing evidence", !settings.Json && !settings.Quiet, () => SynchronizationInvocation.PublishAsync(options, cancellationToken));
}

internal sealed class VersionCommand(Terminal terminal) : Command
{
    public override int Execute(CommandContext context, CancellationToken cancellationToken)
    {
        terminal.WriteVersion(EngineVersion.Current);
        return ExitCodes.Success;
    }
}