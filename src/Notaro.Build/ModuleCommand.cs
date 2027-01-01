using System.Security.Cryptography;
using System.Text;

namespace Notaro.Build;

/// <summary>
/// The command of an MTP module, when it is prepared and when it starts. The launcher contains this file as well. A target that
/// runs in between can change the command line, but not the digest in it, which only matches the original.
/// </summary>
internal static class ModuleCommand
{
    public static string Digest(IEnumerable<string> command) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\0', command))));

    /// <summary>Splits like <see cref="System.Diagnostics.ProcessStartInfo.Arguments"/>, which is how the SDK starts the command.</summary>
    public static IReadOnlyList<string> Split(string arguments)
    {
        var result = new List<string>();
        var current = new StringBuilder();
        for (int i = 0; i < arguments.Length;)
        {
            if (arguments[i] is ' ' or '\t')
            {
                i++;
                continue;
            }

            bool quoted = false;
            for (; i < arguments.Length && (quoted || arguments[i] is not (' ' or '\t')); i++)
            {
                int backslashes = 0;
                for (; i < arguments.Length && arguments[i] == '\\'; i++)
                {
                    backslashes++;
                }

                bool beforeQuote = i < arguments.Length && arguments[i] == '"';
                current.Append('\\', beforeQuote ? backslashes / 2 : backslashes);
                if (!beforeQuote)
                {
                    if (backslashes > 0)
                    {
                        // The character behind them is looked at again.
                        i--;
                    }
                    else
                    {
                        current.Append(arguments[i]);
                    }
                }
                else if (backslashes % 2 == 1)
                {
                    current.Append('"');
                }
                else if (quoted && i + 1 < arguments.Length && arguments[i + 1] == '"')
                {
                    current.Append('"');
                    i++;
                }
                else
                {
                    quoted = !quoted;
                }
            }

            result.Add(current.ToString());
            current.Clear();
        }

        return result;
    }
}