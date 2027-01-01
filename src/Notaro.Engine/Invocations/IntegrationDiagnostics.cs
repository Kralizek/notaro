using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

using Proto = Notaro.Protocols.Invocation.V1;

namespace Notaro.Invocations;

/// <summary>
/// Diagnostics between an integration and the coordinator. The coordinator does not know what their codes mean. It treats them as
/// data of another program, which must not disturb a terminal or a log.
/// </summary>
internal static partial class IntegrationDiagnostics
{
    /// <summary>For the invocation, and for each part.</summary>
    public const int Limit = 20;
    private const int CodeLength = 100, MessageLength = 1000;

    /// <summary>Never fails: whatever an integration tells cannot make a good run an error.</summary>
    public static Diagnostic Read(Proto.Diagnostic diagnostic, string? partId) => new(
        diagnostic.Code.Length <= CodeLength && ValidCode().IsMatch(diagnostic.Code) ? diagnostic.Code : DiagnosticCodes.IntegrationDiagnostic,
        diagnostic.Severity switch
        {
            Proto.DiagnosticSeverity.Info => DiagnosticSeverity.Info,
            Proto.DiagnosticSeverity.Error => DiagnosticSeverity.Error,
            // Also an unknown one: nobody misses it, and nobody takes it for a failure.
            _ => DiagnosticSeverity.Warning,
        },
        Clean(diagnostic.Message),
        partId)
    { FromIntegration = true };

    public static Proto.Diagnostic Write(Diagnostic diagnostic) => new()
    {
        Code = diagnostic.Code,
        Severity = diagnostic.Severity switch
        {
            DiagnosticSeverity.Info => Proto.DiagnosticSeverity.Info,
            DiagnosticSeverity.Warning => Proto.DiagnosticSeverity.Warning,
            _ => Proto.DiagnosticSeverity.Error,
        },
        Message = Clean(diagnostic.Message),
    };

    /// <summary>One line of bounded length, without terminal sequences or anything else that is invisible but has an effect.</summary>
    public static string Clean(string text)
    {
        // Far more than is kept, but not unlimited work.
        text = TerminalSequence().Replace(text.Length > 8 * MessageLength ? text[..(8 * MessageLength)] : text, "");
        var clean = new StringBuilder();
        foreach (Rune rune in text.EnumerateRunes())
        {
            UnicodeCategory category = Rune.GetUnicodeCategory(rune);
            if (category == UnicodeCategory.Format)
            {
                continue;
            }

            if (category is not (UnicodeCategory.Control or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator or UnicodeCategory.SpaceSeparator))
            {
                clean.Append(rune);
            }
            else if (clean.Length > 0 && clean[^1] != ' ')
            {
                clean.Append(' ');
            }

            if (clean.Length >= MessageLength)
            {
                return clean.Append("...").ToString();
            }
        }

        return clean.ToString().TrimEnd();
    }

    [GeneratedRegex(@"^[a-z][a-z0-9-]*(\.[a-z0-9][a-z0-9-]*)+\z", RegexOptions.CultureInvariant)]
    private static partial Regex ValidCode();

    // CSI, then the strings that end with BEL or ST (OSC, DCS and others), then every other escape sequence.
    [GeneratedRegex(@"(\x1B\[|\x9B)[0-?]*[ -/]*[@-~]?|(\x1B[\]PX^_]|[\x90\x98\x9D-\x9F])[^\x07\x1B\x9C]*(\x07|\x1B\\|\x9C)?|\x1B[ -/]*[0-~]?", RegexOptions.CultureInvariant)]
    private static partial Regex TerminalSequence();
}