using System.Collections.Immutable;
using System.ComponentModel;

using Notaro.Configuration;
using Notaro.Invocations;

using Spectre.Console;
using Spectre.Console.Cli;

namespace Notaro.Cli.Commands;

/// <summary>Options of every operation. Choices are strings, because the framework would also accept enum numbers.</summary>
internal class OperationSettings : CommandSettings
{
    [CommandOption("--config <FILE>")]
    [Description("Use this configuration instead of searching for notaro.yaml.")]
    public string? Config { get; init; }

    [CommandOption("--root <DIRECTORY>")]
    [Description("Use this workspace root.")]
    public string? Root { get; init; }

    [CommandOption("--format <FORMAT>")]
    [Description("Report format: text or json.")]
    public string Format { get; init; } = "text";

    [CommandOption("--quiet")]
    [Description("Leave out informational text. Warnings and errors are still printed.")]
    public bool Quiet { get; init; }

    [CommandOption("--events-output <FILE>")]
    [Description("Append Hooksmith events as newline-delimited JSON to this file or pipe.")]
    public string? EventsOutput { get; init; }

    public bool Json => Format == "json";

    public override ValidationResult Validate()
    {
        foreach ((string name, string? value) in Values)
        {
            if (value is "")
            {
                return ValidationResult.Error($"Option '{name}' needs a value.");
            }
        }

        return Format is "text" or "json" ? ValidationResult.Success() : ValidationResult.Error("Option '--format' must be 'text' or 'json'.");
    }

    protected virtual IEnumerable<(string Name, string? Value)> Values => [("--config", Config), ("--root", Root), ("--events-output", EventsOutput)];
}

internal class ValidatorSettings : OperationSettings
{
    [CommandOption("--alias <NAME>")]
    [Description("Require the command to match this alias.")]
    public string? Alias { get; init; }

    [CommandOption("--integration <POLICY>")]
    [Description("Native integration: optional, expected or required.")]
    public string? Integration { get; init; }

    /// <summary>The wrapped command. It does not come from the framework, see <see cref="CommandLineArguments"/>.</summary>
    public ImmutableArray<string> Command { get; set; } = [];

    public IntegrationPolicy? Policy => Integration switch
    {
        "optional" => IntegrationPolicy.Optional,
        "expected" => IntegrationPolicy.Expected,
        "required" => IntegrationPolicy.Required,
        _ => null,
    };

    protected override IEnumerable<(string Name, string? Value)> Values => [.. base.Values, ("--alias", Alias)];

    public override ValidationResult Validate()
        => Integration is not null && Policy is null ? ValidationResult.Error("Option '--integration' must be 'optional', 'expected' or 'required'.") : base.Validate();
}

internal sealed class RunSettings : ValidatorSettings
{
    [CommandOption("--force")]
    [Description("Execute even when evidence exists. NOTARO_FORCE=true does the same.")]
    public bool Force { get; init; }

    [CommandOption("--preserve-exit-code")]
    [Description("Return the exit code of a failed validator instead of 1.")]
    public bool PreserveExitCode { get; init; }
}

/// <summary>Hands over the wrapped command, and rejects everything the framework would silently ignore.</summary>
internal sealed class BoundaryInterceptor(ImmutableArray<string>? command) : ICommandInterceptor
{
    public void Intercept(CommandContext context, CommandSettings settings)
    {
        if (context.Remaining.Parsed.FirstOrDefault() is { Key: { } unknown })
        {
            throw new CliUsageException($"Unknown option '{unknown}'.");
        }

        if (settings is ValidatorSettings validator)
        {
            validator.Command = command is [{ Length: > 0 }, ..] given ? given : throw new CliUsageException($"The command to {context.Name} is missing. Write it after '--'.");
        }
        else if (command is not null)
        {
            throw new CliUsageException($"'{context.Name}' does not take a command.");
        }
    }
}