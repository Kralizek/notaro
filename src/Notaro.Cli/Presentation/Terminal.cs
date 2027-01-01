using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

using Notaro.Invocations;

using Spectre.Console;

namespace Notaro.Cli.Presentation;

/// <summary>
/// The only place that writes to the terminal. JSON goes to standard output through the plain writer, so no styling can get
/// into it. The text report of <c>run</c> goes to standard error, because standard output belongs to the wrapped command.
/// </summary>
internal sealed class Terminal(TextWriter output, TextWriter error)
{
    private static readonly JsonSerializerOptions s_json = new() { WriteIndented = true, NewLine = "\n", Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private readonly IAnsiConsole _error = CreateConsole(error, Console.IsErrorRedirected || error != Console.Error);

    public IAnsiConsole Output { get; } = CreateConsole(output, Console.IsOutputRedirected || output != Console.Out);

    public void WriteProviderOutput(string text)
    {
        lock (error)
        {
            error.Write(text);
        }
    }

    public void WriteVersion(string version) => output.WriteLine(version);

    /// <summary>Progress is only shown to a person: never in a pipe, a log or together with a JSON report.</summary>
    public Task<T> WithProgressAsync<T>(string description, bool enabled, Func<Task<T>> action)
        => enabled && _error.Profile.Capabilities.Interactive ? _error.Status().StartAsync(Markup.Escape(description), _ => action()) : action();

    public void Write(InvocationReport report, bool json, bool quiet)
    {
        if (json)
        {
            output.WriteLine(ToAscii(report.ToJson().ToJsonString(s_json)));
            output.Flush();
            return;
        }

        IAnsiConsole console = report.Operation is "verify" or "refresh" or "publish" && report.Outcome != InvocationOutcome.Error ? Output : _error;
        if (!quiet && report.Operation != "unknown")
        {
            WriteSummary(console, report);
        }

        // What applies to several parts is said once. The JSON report has one diagnostic for each of them.
        Dictionary<string, string> parts = report.Validation?.Parts.Where(static p => p.OccurrenceId is not null).ToDictionary(static p => p.OccurrenceId!, static p => p.Target?.Value ?? p.Identity.Value) ?? [];
        foreach (IGrouping<(DiagnosticSeverity Severity, string Code, string Message), Diagnostic> same in report.Diagnostics.Where(d => !quiet || d.Severity != DiagnosticSeverity.Info).GroupBy(static d => (d.Severity, d.Code, d.Message)))
        {
            (DiagnosticSeverity severity, string code, string message) = same.Key;
            string color = severity switch { DiagnosticSeverity.Error => "red", DiagnosticSeverity.Warning => "yellow", _ => "grey" };
            string[] about = [.. same.Select(d => d.PartId is { } id ? parts.GetValueOrDefault(id) : null).OfType<string>().Select(IntegrationDiagnostics.Clean).Distinct().Order(StringComparer.Ordinal)];
            string scope = about.Length == 0 ? "" : $" [{string.Join(", ", about)}]";
            _error.MarkupLine($"[{color}]{InvocationReport.Name(severity)}[/] {Markup.Escape($"{code}: {message}{scope}")}");
        }
    }

    /// <summary>
    /// Standard output has the encoding of the console, which on Windows is rarely UTF-8, and the reader may expect another one.
    /// ASCII is the same in all of them. Anything else occurs only within JSON strings, where it can be escaped.
    /// </summary>
    private static string ToAscii(string json)
    {
        var ascii = new StringBuilder(json.Length);
        foreach (char c in json)
        {
            _ = char.IsAscii(c) ? ascii.Append(c) : ascii.Append(CultureInfo.InvariantCulture, $"\\u{(int)c:x4}");
        }

        return ascii.ToString();
    }

    private static void WriteSummary(IAnsiConsole console, InvocationReport report)
    {
        string color = report.Outcome switch
        {
            InvocationOutcome.Passed or InvocationOutcome.Completed or InvocationOutcome.NotSupported => "green",
            InvocationOutcome.Missing or InvocationOutcome.InputsChanged => "yellow",
            _ => "red",
        };
        string duration = report.Duration.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture);
        string title = $"notaro {Markup.Escape(report.Operation)}: [{color}]{InvocationReport.Name(report.Outcome)}[/] in {duration} s";
        if (report.Validation is not { } validation)
        {
            console.MarkupLine(title);
            return;
        }

        var tree = new Tree(title) { Guide = TreeGuide.Ascii };
        Add(tree, validation);
        console.Write(tree);
    }

    private static void Add(IHasTreeNodes parent, ValidationNode node)
    {
        List<string> facts = [$"verification {InvocationReport.Name(node.Verification)}", $"execution {InvocationReport.Name(node.Execution)}", $"evidence {InvocationReport.Name(node.Evidence)}"];
        if (node.Composition is { } composition)
        {
            facts.Add($"composition {InvocationReport.Name(composition)}");
        }

        if (node.Attestation is { } attestation)
        {
            facts.Add($"by {attestation.Attester} at {RecordJson.FormatTimestamp(attestation.ExecutedAt)}");
        }

        TreeNode added = parent.AddNode($"{Markup.Escape(node.Target?.Value ?? node.Identity.Value)}: {Markup.Escape(string.Join(", ", facts))}");
        foreach (ValidationNode part in node.Parts)
        {
            Add(added, part);
        }
    }

    private static IAnsiConsole CreateConsole(TextWriter writer, bool redirected)
    {
        IAnsiConsole console = AnsiConsole.Create(new AnsiConsoleSettings
        {
            Out = new AnsiConsoleOutput(writer),
            Ansi = redirected ? AnsiSupport.No : AnsiSupport.Detect,
            ColorSystem = redirected ? ColorSystemSupport.NoColors : ColorSystemSupport.Detect,
            Interactive = redirected ? InteractionSupport.No : InteractionSupport.Detect,
            // On known CI systems, the framework's enrichers turn styling on again although it was just turned off.
            Enrichment = new ProfileEnrichment { UseDefaultEnrichers = !redirected },
        });
        if (redirected)
        {
            // Logs and pipes have no width at which a line should be broken.
            console.Profile.Width = 100_000;
        }

        return console;
    }
}