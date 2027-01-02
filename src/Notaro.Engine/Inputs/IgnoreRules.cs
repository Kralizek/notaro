using System.Collections.Immutable;
using System.Text;

namespace Notaro.Inputs;

/// <summary>
/// Ordered rules with the syntax and the meaning of a .gitignore file at the workspace root. The last rule that matches decides.
/// Names are compared as UTF-8 bytes and with their case on every system, whatever Git is configured to do: a fingerprint is portable.
/// A rule that Git would ignore, or that is probably meant differently, is an error instead. See docs/design/input-providers.md.
/// </summary>
internal sealed class IgnoreRules
{
    private readonly ImmutableArray<Rule> _rules;

    /// <param name="where">The setting, for messages.</param>
    public IgnoreRules(ImmutableArray<string> patterns, string where) => _rules = [.. patterns.Select(p => Parse(p, where))];

    /// <summary>
    /// Whether the rules leave out this path. The caller does not descend into a directory that is left out, so nothing below it can
    /// be included again.
    /// </summary>
    /// <param name="directory">False for a link to a directory, as for Git.</param>
    public bool IsIgnored(string path, bool directory)
    {
        if (_rules.Length == 0)
        {
            return false;
        }

        byte[][] names = [.. path.Split('/').Select(Encoding.UTF8.GetBytes)];
        for (int i = _rules.Length - 1; i >= 0; i--)
        {
            if ((directory || !_rules[i].DirectoryOnly) && Matches(_rules[i].Segments, names))
            {
                return !_rules[i].Include;
            }
        }

        return false;
    }

    /// <param name="Segments">Between slashes. Null is '**': any number of directories.</param>
    private sealed record Rule(bool Include, bool DirectoryOnly, ImmutableArray<Token[]?> Segments);

    /// <param name="Bytes">What one byte may be. Null is '*': any number of bytes.</param>
    private readonly record struct Token(bool[]? Bytes);

    private static Rule Parse(string pattern, string where)
    {
        string rest = pattern;
        bool include = rest.StartsWith('!');
        if (include)
        {
            rest = rest[1..];
        }
        else if (rest.StartsWith('#'))
        {
            throw Invalid("is a comment. Write '\\#' for a name that starts with '#'");
        }

        if (rest.AsSpan().ContainsAny('\0', '\r', '\n'))
        {
            throw Invalid("contains a line break or a null character");
        }

        int text = rest.AsSpan().TrimEnd(' ').Length;
        // Only the first of several spaces can be escaped, and a backslash that is escaped itself does not escape it.
        if (text < rest.Length && (text < rest.Length - 1 || (text - rest.AsSpan(0, text).TrimEnd('\\').Length) % 2 == 0))
        {
            throw Invalid("ends with a space, which Git would remove. Write '\\ ' if it belongs to the name");
        }

        bool directoryOnly = rest.EndsWith('/');
        rest = directoryOnly ? rest[..^1] : rest;
        bool anchored = rest.Contains('/', StringComparison.Ordinal);
        rest = rest.StartsWith('/') ? rest[1..] : rest;

        string[] segments = rest.Split('/');
        if (segments.Any(static s => s is "" or "." or ".."))
        {
            throw Invalid("can match nothing. It needs a name, and no segment may be empty, '.' or '..'");
        }

        ImmutableArray<Token[]?> parsed = [.. segments.Select(s => s == "**" ? null : ParseSegment(s))];
        if (parsed[^1] is null)
        {
            // At the end, '**' is everything inside, and not the directory itself.
            parsed = parsed.Add([new Token(null)]);
        }

        // Without a slash, the name counts at every level.
        return new Rule(include, directoryOnly, anchored ? parsed : parsed.Insert(0, null));

        Token[] ParseSegment(string segment)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(segment);
            var tokens = new List<Token>();
            for (int i = 0; i < bytes.Length; i++)
            {
                switch (bytes[i])
                {
                    case (byte)'*' when i + 1 < bytes.Length && bytes[i + 1] == '*':
                        throw Invalid("contains '**' next to other characters. It must stand alone between slashes");
                    case (byte)'*':
                        tokens.Add(new Token(null));
                        break;
                    case (byte)'?':
                        tokens.Add(new Token(Set(static _ => true)));
                        break;
                    case (byte)'[':
                        tokens.Add(new Token(ParseSet(bytes, ref i)));
                        break;
                    default:
                        byte literal = Literal(bytes, ref i);
                        tokens.Add(new Token(Set(b => b == literal)));
                        break;
                }
            }

            return [.. tokens];
        }

        byte Literal(byte[] bytes, ref int i)
        {
            if (bytes[i] != '\\')
            {
                return bytes[i];
            }

            // Git would read 'bin\Debug' as 'binDebug'.
            return ++i < bytes.Length && bytes[i] is >= 0x20 and < 0x7f && !char.IsAsciiLetterOrDigit((char)bytes[i])
                ? bytes[i]
                : throw Invalid("contains '\\' before something that needs no escape. Separate folders with '/', and write '\\\\' for a backslash");
        }

        // As in wildmatch.c of Git: ']' is literal at the start, '-' at the start and the end.
        bool[] ParseSet(byte[] bytes, ref int i)
        {
            bool[] set = new bool[256];
            bool negated = ++i < bytes.Length && bytes[i] is (byte)'!' or (byte)'^';
            i += negated ? 1 : 0;
            int first = i;
            int? previous = null;
            for (; ; i++)
            {
                if (i >= bytes.Length)
                {
                    throw Invalid("contains '[' without a matching ']' in the same segment. Write '\\[' for the character");
                }

                if (bytes[i] == ']' && i > first)
                {
                    return negated ? [.. set.Select(static b => !b)] : set;
                }

                if (bytes[i] > 0x7f)
                {
                    throw Invalid("contains a character outside ASCII in brackets, where Git compares single bytes");
                }

                if (bytes[i] == '[' && i + 1 < bytes.Length && bytes[i + 1] == ':')
                {
                    int end = bytes.AsSpan(i + 2).IndexOf(":]"u8);
                    Func<byte, bool> isMember = CharacterClass(end < 0 ? "" : Encoding.ASCII.GetString(bytes, i + 2, end))
                        ?? throw Invalid("contains an unknown character class");
                    Add(isMember);
                    i += end + 3;
                    previous = null;
                }
                else if (bytes[i] == '-' && previous is { } low && i + 1 < bytes.Length && bytes[i + 1] != ']')
                {
                    i++;
                    byte high = Literal(bytes, ref i);
                    if (high < low || high > 0x7f)
                    {
                        throw Invalid("contains a range in brackets that is empty or not ASCII");
                    }

                    Add(b => b >= low && b <= high);
                    previous = null;
                }
                else
                {
                    byte literal = Literal(bytes, ref i);
                    Add(b => b == literal);
                    previous = literal;
                }
            }

            void Add(Func<byte, bool> member)
            {
                for (int b = 0; b < set.Length; b++)
                {
                    set[b] |= member((byte)b);
                }
            }
        }

        NotaroException Invalid(string reason) => new(DiagnosticCodes.ConfigurationInvalid, $"The pattern '{pattern}' in '{where}' {reason}.");
    }

    private static bool[] Set(Func<byte, bool> member) => [.. Enumerable.Range(0, 256).Select(b => member((byte)b))];

    private static Func<byte, bool>? CharacterClass(string name) => name switch
    {
        "alnum" => static b => char.IsAsciiLetterOrDigit((char)b),
        "alpha" => static b => char.IsAsciiLetter((char)b),
        "blank" => static b => b is (byte)' ' or (byte)'\t',
        "cntrl" => static b => b is < 0x20 or 0x7f,
        "digit" => static b => char.IsAsciiDigit((char)b),
        "graph" => static b => b is > 0x20 and < 0x7f,
        "lower" => static b => char.IsAsciiLetterLower((char)b),
        "print" => static b => b is >= 0x20 and < 0x7f,
        "punct" => static b => b is > 0x20 and < 0x7f && !char.IsAsciiLetterOrDigit((char)b),
        "space" => static b => b is (byte)' ' or >= 0x09 and <= 0x0d,
        "upper" => static b => char.IsAsciiLetterUpper((char)b),
        "xdigit" => static b => char.IsAsciiHexDigit((char)b),
        _ => null,
    };

    private static bool Matches(ImmutableArray<Token[]?> segments, byte[][] names)
        => Matches(segments.Length, names.Length, s => segments[s] is null, (s, n) => Matches(segments[s]!, names[n]));

    private static bool Matches(Token[] tokens, byte[] name)
        => Matches(tokens.Length, name.Length, t => tokens[t].Bytes is null, (t, n) => tokens[t].Bytes![name[n]]);

    /// <summary>Only the last wildcard needs to be extended, so no pattern takes exponential time.</summary>
    private static bool Matches(int patterns, int items, Func<int, bool> isWildcard, Func<int, int, bool> matches)
    {
        int pattern = 0, wildcard = -1, resume = 0;
        for (int item = 0; item < items;)
        {
            if (pattern < patterns && isWildcard(pattern))
            {
                (wildcard, resume) = (pattern++, item);
            }
            else if (pattern < patterns && matches(pattern, item))
            {
                pattern++;
                item++;
            }
            else if (wildcard >= 0)
            {
                pattern = wildcard + 1;
                item = ++resume;
            }
            else
            {
                return false;
            }
        }

        while (pattern < patterns && isWildcard(pattern))
        {
            pattern++;
        }

        return pattern == patterns;
    }
}