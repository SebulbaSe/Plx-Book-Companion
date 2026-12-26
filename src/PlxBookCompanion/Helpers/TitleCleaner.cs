using System.Text.RegularExpressions;

namespace PlxBookCompanion.Helpers;

/// <summary>
/// Strips audiobook-edition qualifiers from a title before it is used to look a BOOK up.
///
/// Audible titles carry the edition, not the work: "Alcatraz Versus The Evil Librarians
/// [Dramatized Adaptation]". Open Library does not know that string, so the
/// year lookup would fall back to the release year of the audiobook.
/// </summary>
public static partial class TitleCleaner
{
    // Anything in square brackets is never part of a book title; it is always an edition note.
    [GeneratedRegex(@"\s*\[[^\]]*\]")]
    private static partial Regex BracketedRegex();

    // Same words in parentheses or after a dash/colon: "(Unabridged)", " - Dramatized Adaptation".
    [GeneratedRegex(
        @"\s*(?:\(|[-–:]\s*)?\b(?:dramati[sz]ed(?:\s+adaptation)?|unabridged|abridged|audio\s*drama|full[\s-]cast(?:\s+(?:production|audio(?:book)?))?|graphic\s*audio(?:\s+edition)?|audiobook(?:\s+edition)?)\b\s*\)?\s*$",
        RegexOptions.IgnoreCase)]
    private static partial Regex TrailingQualifierRegex();

    [GeneratedRegex(@"\((?:dramati[sz]ed(?:\s+adaptation)?|unabridged|abridged|audio\s*drama|full[\s-]cast(?:\s+(?:production|audio(?:book)?))?|graphic\s*audio(?:\s+edition)?)\)\s*",
        RegexOptions.IgnoreCase)]
    private static partial Regex ParenthesizedQualifierRegex();

    private static readonly HashSet<string> StopWords = new(StringComparer.Ordinal)
    {
        "the", "a", "an", "and", "of", "vs", "versus", "och", "en", "ett", "&"
    };

    /// <summary>
    /// Title words that carry meaning, folded to lowercase ASCII with punctuation removed.
    /// "Bastille vs. the Evil Librarians" and "Bastille vs Evil Librarians" both give
    /// [bastille, evil, librarians], which is what lets them compare equal.
    /// </summary>
    public static HashSet<string> SignificantTokens(string? title)
    {
        var result = new HashSet<string>(StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(title))
            return result;

        var folded = FoldToAscii(title);
        foreach (Match m in Regex.Matches(folded, @"[a-z0-9]+"))
        {
            if (!StopWords.Contains(m.Value))
                result.Add(m.Value);
        }
        return result;
    }

    /// <summary>
    /// How well a catalogue title matches the title we searched for: 100 = same words,
    /// 50 = one is a subset of the other (series prefix, subtitle, boxed-set note), 0 = no match.
    /// Substring comparison used here before, and "vs." against "vs" or a missing "the" was enough
    /// to reject the correct record.
    /// </summary>
    public static int MatchScore(string? query, string? candidate)
    {
        var q = SignificantTokens(query);
        var c = SignificantTokens(candidate);
        if (q.Count == 0 || c.Count == 0)
            return 0;
        if (q.SetEquals(c))
            return 100;
        if (q.IsSubsetOf(c) || c.IsSubsetOf(q))
            return 50;
        return 0;
    }

    /// <summary>
    /// Alternative titles to try when the full one finds nothing. Audible prefixes series names
    /// to the title - "Alcatraz Versus The Dark Talent" is the book "The Dark Talent" - so the
    /// part after "versus"/"vs" and each side of a colon are worth a second lookup.
    /// </summary>
    public static IEnumerable<string> LookupVariants(string? title)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var candidate in EnumerateVariants(title))
        {
            var trimmed = candidate.Trim(' ', '-', ':', ',');
            if (trimmed.Length == 0 || SignificantTokens(trimmed).Count == 0)
                continue;
            if (seen.Add(trimmed))
                yield return trimmed;
        }
    }

    private static IEnumerable<string> EnumerateVariants(string? title)
    {
        var cleaned = StripEditionQualifiers(title);
        if (cleaned.Length == 0)
            yield break;
        yield return cleaned;

        var versus = Regex.Split(cleaned, @"\s+(?:versus|vs\.?)\s+", RegexOptions.IgnoreCase);
        if (versus.Length == 2)
            yield return versus[1];

        var colon = cleaned.Split(':', 2);
        if (colon.Length == 2)
        {
            yield return colon[0];
            yield return colon[1];
        }
    }

    private static string FoldToAscii(string text)
    {
        var normalized = text.ToLowerInvariant().Normalize(System.Text.NormalizationForm.FormD);
        var sb = new System.Text.StringBuilder(normalized.Length);
        foreach (var ch in normalized)
        {
            if (System.Globalization.CharUnicodeInfo.GetUnicodeCategory(ch)
                != System.Globalization.UnicodeCategory.NonSpacingMark)
                sb.Append(ch);
        }
        return sb.ToString().Normalize(System.Text.NormalizationForm.FormC);
    }

    public static string StripEditionQualifiers(string? title)
    {
        if (string.IsNullOrWhiteSpace(title))
            return title ?? string.Empty;

        var cleaned = BracketedRegex().Replace(title, " ");
        cleaned = ParenthesizedQualifierRegex().Replace(cleaned, " ");
        cleaned = TrailingQualifierRegex().Replace(cleaned, "");
        cleaned = Regex.Replace(cleaned, @"\s{2,}", " ");
        // A qualifier removed from the middle can leave a dangling separator: "Title -  - Series 1".
        cleaned = Regex.Replace(cleaned, @"\s+-\s+-\s+", " - ");
        return cleaned.Trim(' ', '-', ':', ',');
    }
}
