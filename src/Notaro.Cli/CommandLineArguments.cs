using System.Collections.Immutable;

namespace Notaro.Cli;

/// <summary>
/// Notaro's own arguments and the wrapped command, separated at the first <c>--</c>. This happens before the framework
/// parses anything, because its remaining arguments leave out empty strings. The command is never parsed or changed.
/// </summary>
/// <param name="Command">Null when there is no <c>--</c>.</param>
internal sealed record CommandLineArguments(ImmutableArray<string> Own, ImmutableArray<string>? Command)
{
    public static CommandLineArguments Split(IReadOnlyList<string> arguments)
    {
        int boundary = arguments.TakeWhile(static a => a != "--").Count();
        return new CommandLineArguments([.. arguments.Take(boundary)], boundary == arguments.Count ? null : [.. arguments.Skip(boundary + 1)]);
    }
}