using System.Text;
using System.Text.RegularExpressions;

namespace PlxBookCompanion.Services;

/// <summary>
/// Genres that follow from who reads the book. A book read by (one of) its
/// author(s), and a radio theatre production, whose narrator is "Radio Theatre" (the author stays the
/// writer).
/// </summary>
public static class NarratorGenres
{
    public const string AuthorNarrated = "Read by the Author";
    public const string RadioTheatre = "Radio Theatre";

    /// <summary>The genres the author and narrator fields call for. Both are lists like "A, B" or "A & B".</summary>
    public static List<string> For(string? authors, string? narrators)
    {
        var readers = Names(narrators);
        var genres = new List<string>();
        if (readers.Overlaps(Names(authors))) genres.Add(AuthorNarrated);
        if (readers.Any(r => r.StartsWith(RadioTheatre, StringComparison.OrdinalIgnoreCase))) genres.Add(RadioTheatre);
        return genres;
    }

    /// <summary>Adds a genre unless it is already there.</summary>
    public static void AddTo(List<string> genres, string genre)
    {
        if (!genres.Contains(genre, StringComparer.OrdinalIgnoreCase)) genres.Add(genre);
    }

    private static HashSet<string> Names(string? list) =>
        Regex.Split((list ?? "").Normalize(NormalizationForm.FormC), @"\s*(?:[,;&/]|\boch\b|\band\b)\s*", RegexOptions.IgnoreCase)
             .Select(n => Regex.Replace(n, @"\s+", " ").Trim())
             .Where(n => n.Length > 0)
             .ToHashSet(StringComparer.OrdinalIgnoreCase);
}
