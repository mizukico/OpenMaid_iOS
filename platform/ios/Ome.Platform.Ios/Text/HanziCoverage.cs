namespace Ome.Platform.Ios;

/// <summary>What one font covers of the game's character set.</summary>
/// <param name="FontName">The font the coverage was measured on.</param>
/// <param name="Total">Characters in the game set.</param>
/// <param name="Covered">Characters the font has.</param>
/// <param name="Missing">Missing characters, in the game set's order (frequency first).</param>
public sealed record FontCoverageReport(string FontName, int Total, int Covered, IReadOnlyList<string> Missing)
{
    /// <summary>Missing count.</summary>
    public int MissingCount => Missing.Count;

    /// <summary>Covered fraction, 0..1.</summary>
    public double Coverage => Total == 0 ? 0 : (double)Covered / Total;
}

/// <summary>
/// The game's CJK set and per-font coverage, used by the diagnostics page that renders every character the game
/// uses. Pure data: the page supplies the "does the font have this character" test, so the same code serves the
/// device's system font and a bundled TTF.
/// </summary>
public static class HanziCoverage
{
    /// <summary>Reads a character list file: every non-whitespace character, first occurrence wins (order kept).</summary>
    /// <param name="text">The file's text.</param>
    /// <returns>Unique characters in encounter order.</returns>
    public static IReadOnlyList<string> ParseList(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var seen = new HashSet<char>();
        var list = new List<string>();
        foreach (char ch in text)
        {
            if (char.IsWhiteSpace(ch) || ch == '\uFEFF')
            {
                continue;
            }
            if (seen.Add(ch))
            {
                list.Add(ch.ToString());
            }
        }
        return list;
    }

    /// <summary>Measures coverage of <paramref name="characters"/> by the given "has character" test.</summary>
    /// <param name="fontName">Name to show in the header.</param>
    /// <param name="characters">The game's character set.</param>
    /// <param name="hasCharacter">Whether the font maps the character.</param>
    /// <returns>Counts and the missing characters in game order.</returns>
    public static FontCoverageReport Measure(string fontName, IReadOnlyList<string> characters, Func<char, bool> hasCharacter)
    {
        ArgumentNullException.ThrowIfNull(characters);
        ArgumentNullException.ThrowIfNull(hasCharacter);
        var missing = new List<string>();
        int covered = 0;
        foreach (string text in characters)
        {
            if (text.Length == 1 && hasCharacter(text[0]))
            {
                covered++;
            }
            else
            {
                missing.Add(text);
            }
        }
        return new FontCoverageReport(fontName, characters.Count, covered, missing);
    }

    /// <summary>Measures coverage against a parsed cmap; characters outside the BMP are always covered by definition.</summary>
    /// <param name="fontName">Name to show in the header.</param>
    /// <param name="characters">The game's character set.</param>
    /// <param name="codePoints">The font's cmap.</param>
    /// <returns>Counts and the missing characters in game order.</returns>
    public static FontCoverageReport Measure(string fontName, IReadOnlyList<string> characters, IReadOnlySet<int> codePoints)
    {
        ArgumentNullException.ThrowIfNull(codePoints);
        return Measure(fontName, characters, ch => codePoints.Contains(ch));
    }

    /// <summary>The characters of one line the font does not have, in reading order (used to paint them red).</summary>
    /// <param name="text">One decoded line.</param>
    /// <param name="hasCharacter">Whether the font maps the character.</param>
    /// <returns>The missing characters, duplicates kept so the caller can colour each occurrence.</returns>
    public static IReadOnlyList<char> MissingIn(string text, Func<char, bool> hasCharacter)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(hasCharacter);
        var missing = new List<char>();
        foreach (char ch in text)
        {
            if (!char.IsWhiteSpace(ch) && !hasCharacter(ch))
            {
                missing.Add(ch);
            }
        }
        return missing;
    }
}
