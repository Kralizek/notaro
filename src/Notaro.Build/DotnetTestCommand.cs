using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json;

using Notaro.Configuration;

namespace Notaro.Build;

/// <summary>
/// The command line of a <c>dotnet test</c>. It decides whether a solution or project is what the command names, and
/// whether the command consists of options that neither select tests nor change their verdict.
/// </summary>
internal sealed class DotnetTestCommand
{
    private static readonly HashSet<string> s_flags = new(StringComparer.OrdinalIgnoreCase)
    {
        "--no-build", "--no-restore", "--nologo", "--interactive", "--no-ansi", "--no-progress", "--blame", "--blame-crash", "--blame-hang", "--tl", "-tl", "--terminallogger", "-terminallogger",
        "-bl", "--bl", "-binarylogger", "-m", "-maxcpucount", "-nr", "-nodereuse", "-clp", "-consoleloggerparameters", "-warnaserror", "-nologo",
        "--report-trx", "--crashdump",
    };

    private static readonly HashSet<string> s_values = new(StringComparer.Ordinal)
    {
        "-c", "--configuration", "-f", "--framework", "-r", "--runtime", "-v", "--verbosity", "-p", "--property", "-a", "--arch", "--os", "-o", "--output", "--artifacts-path", "--results-directory",
        "-l", "--logger", "--collect", "--blame-crash-dump-type", "--blame-hang-dump-type", "--blame-hang-timeout", "-d", "--diag", "--max-parallel-test-modules",
        "--report-trx-filename", "--crashdump-filename", "--crashdump-type",
    };

    private readonly List<string> _entries = [];

    private DotnetTestCommand(IEnumerable<string> arguments)
    {
        using IEnumerator<string> argument = arguments.GetEnumerator();
        while (argument.MoveNext())
        {
            string text = argument.Current;
            if (text == "--")
            {
                HasPassedArguments = argument.MoveNext();
                return;
            }

            int separator = text.StartsWith('-') ? text.AsSpan().IndexOfAny(':', '=') : -1;
            string name = separator < 0 ? text : text[..separator];
            bool isEntry = name is "--project" or "--solution";
            if (!text.StartsWith('-') && !text.StartsWith('@'))
            {
                _entries.Add(text);
            }
            else if (isEntry || s_values.Contains(name))
            {
                string? value = separator >= 0 ? text[(separator + 1)..] : argument.MoveNext() ? argument.Current : null;
                if (value is null)
                {
                    Foreign ??= name;
                }
                else if (isEntry)
                {
                    _entries.Add(value);
                }
            }
            else if (s_flags.Contains(name))
            {
                NoBuild |= name == "--no-build";
            }
            else
            {
                Foreign ??= name;
            }
        }
    }

    /// <summary>The first option that is not known to be harmless.</summary>
    public string? Foreign { get; private set; }

    /// <summary>True when arguments follow a "--". They reach the test platform.</summary>
    public bool HasPassedArguments { get; private set; }

    public bool NoBuild { get; private set; }

    /// <summary>The command of this process, or null when it is not <c>dotnet test</c>.</summary>
    public static DotnetTestCommand? OfThisProcess { get; } = Parse(Environment.GetCommandLineArgs());

    /// <param name="arguments">The first one is the executable.</param>
    public static DotnetTestCommand? Parse(IReadOnlyList<string> arguments) => arguments.Count > 1 && arguments[1] == "test" ? new DotnetTestCommand(arguments.Skip(2)) : null;

    /// <summary>The command that an explicit invocation wraps, or null when that is not <c>dotnet test</c> itself.</summary>
    public static DotnetTestCommand? OfInvocation(ImmutableArray<string> arguments)
        => Path.GetFileNameWithoutExtension(arguments[0]).Equals("dotnet", StringComparison.OrdinalIgnoreCase) ? Parse(arguments) : null;

    /// <summary>
    /// The MSBuild server does not know the command it works for, but VSTest's correlation ID starts with the process ID of
    /// the client.
    /// </summary>
    public static DotnetTestCommand? OfCorrelation(string correlationId)
        => int.TryParse(correlationId.Split('_')[0], NumberStyles.None, CultureInfo.InvariantCulture, out int client) ? OfProcess(client) : null;

    public static DotnetTestCommand? OfProcess(int process)
    {
        try
        {
            return ClientProcesses.ReadArguments(process) is { } arguments ? Parse(arguments) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Is this what the command names, or what it finds in the start directory when it names nothing?</summary>
    public bool IsEntry(string path, string startupDirectory)
    {
        if (_entries.Count > 1)
        {
            return false;
        }

        string named = ResolveFilter(PhysicalPath.Resolve(Path.GetFullPath(_entries.Count == 0 ? "." : _entries[0], startupDirectory))), entry = ResolveFilter(PhysicalPath.Resolve(path));
        return named == entry || named == Path.GetDirectoryName(entry);
    }

    /// <summary>Depending on the SDK and the test platform, MSBuild names a filter or only the solution that it filters.</summary>
    private static string ResolveFilter(string path)
    {
        if (!path.EndsWith(".slnf", StringComparison.OrdinalIgnoreCase) || !File.Exists(path))
        {
            return path;
        }

        try
        {
            using JsonDocument filter = JsonDocument.Parse(File.ReadAllText(path), new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
            string solution = filter.RootElement.GetProperty("solution").GetProperty("path").GetString()!;
            return PhysicalPath.Resolve(Path.GetFullPath(solution.Replace('\\', Path.DirectorySeparatorChar), Path.GetDirectoryName(path)!));
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException or ArgumentException)
        {
            return path;
        }
    }
}