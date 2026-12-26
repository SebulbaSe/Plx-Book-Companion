namespace PlxBookCompanion.Helpers;

/// <summary>
/// How a book's title carries its series. Prepare Book writes "Dune - The Dune Sequence 12" into the
/// tags, the file names, the folder and the NFO, and Plex takes the title from there; the edit dialog in
/// Move Book works with the bare "Dune" and the series in a field of its own.
/// </summary>
public static class SeriesTitles
{
    /// <summary>The series in a collection's name: "Frank Herbert - The Dune Sequence" is "The Dune Sequence".</summary>
    public static string? NameOf(string? collection)
    {
        var name = collection?.Split(" - ").Last().Trim();
        return string.IsNullOrEmpty(name) ? null : name;
    }

    /// <summary>" - The Dune Sequence 12", " - The Dune Sequence" without a part, "" without a series.</summary>
    public static string Suffix(string? series, int? part) =>
        string.IsNullOrWhiteSpace(series) ? "" : part is > 0 ? $" - {series.Trim()} {part}" : $" - {series.Trim()}";

    /// <summary>The title without the series, when it ends with it.</summary>
    public static string Bare(string title, string? series, int? part)
    {
        title = title.Trim();
        if (string.IsNullOrWhiteSpace(series)) return title;
        foreach (var suffix in new[] { Suffix(series, part), Suffix(series, null) })
        {
            if (title.Length > suffix.Length && title.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                return title[..^suffix.Length].Trim();
        }
        return title;
    }

    /// <summary>The title as Plex shows it, with the series once even when it was already there.</summary>
    public static string Full(string title, string? series, int? part) => Bare(title, series, part) + Suffix(series, part);
}
