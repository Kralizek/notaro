using System.Collections.Frozen;
using System.Globalization;
using System.Text;

namespace Notaro.Inputs;

/// <summary>
/// Finds names that a normalizing file system would treat as one. The framework's normalization needs ICU, which the
/// self-contained executable does not carry, and would silently do nothing there.
/// </summary>
internal static class PathCollision
{
    private static readonly Lazy<FrozenDictionary<int, Rune[]>> s_decompositions = new(Load);

    /// <summary>
    /// The canonical decomposition with each run of combining marks sorted. That can only report more collisions than
    /// normalization would, never fewer.
    /// </summary>
    public static string Key(string path)
    {
        if (Ascii.IsValid(path))
        {
            return path;
        }

        var runes = new List<Rune>();
        foreach (Rune rune in path.EnumerateRunes())
        {
            int hangul = rune.Value - 0xAC00;
            if (hangul is >= 0 and < 11172)
            {
                runes.Add(new Rune(0x1100 + (hangul / 588)));
                runes.Add(new Rune(0x1161 + (hangul % 588 / 28)));
                if (hangul % 28 != 0)
                {
                    runes.Add(new Rune(0x11A7 + (hangul % 28)));
                }
            }
            else if (s_decompositions.Value.TryGetValue(rune.Value, out Rune[]? parts))
            {
                runes.AddRange(parts);
            }
            else
            {
                runes.Add(rune);
            }
        }

        for (int start = 0; start < runes.Count; start++)
        {
            int end = start;
            while (end < runes.Count && IsMark(runes[end]))
            {
                end++;
            }

            if (end - start > 1)
            {
                runes.Sort(start, end - start, Comparer<Rune>.Default);
            }

            start = Math.Max(start, end - 1);
        }

        return string.Concat(runes);
    }

    private static bool IsMark(Rune rune) => Rune.GetUnicodeCategory(rune) is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark;

    private static FrozenDictionary<int, Rune[]> Load()
    {
        using var reader = new StreamReader(typeof(PathCollision).Assembly.GetManifestResourceStream("decompositions.txt")!);
        return reader.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries).Where(static l => l[0] != '#')
            .Select(static l => l.Split(' ').Select(static h => int.Parse(h, NumberStyles.HexNumber, CultureInfo.InvariantCulture)).ToArray())
            .ToFrozenDictionary(static c => c[0], static c => c[1..].Select(static v => new Rune(v)).ToArray());
    }
}