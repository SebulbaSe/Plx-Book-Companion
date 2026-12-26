namespace PlxBookCompanion.Helpers;

/// <summary>
/// Genres that an ID3v2.3 tag merged into one. TagLib writes all of a book's genres into a single
/// ID3v2.3 value joined with "/" ("Crime/Thriller"), and Plex lists that as one genre. Move Book
/// then adds the genres one by one from the NFO, so the book ends up with both the merged genre and
/// its parts. A genre counts as merged only when every
/// part is also one of the book's own genres, so a real genre with a slash in it ("Pop/Rock") stays.
/// </summary>
public static class MergedGenres
{
    /// <summary>The genres in <paramref name="genres"/> that merge other genres of the same list.</summary>
    public static List<string> In(IEnumerable<string?> genres)
    {
        var all = genres.Where(g => !string.IsNullOrWhiteSpace(g)).Select(g => g!.Trim()).ToList();
        var own = new HashSet<string>(all, StringComparer.OrdinalIgnoreCase);
        return all
            .Where(g => IsMergeOf(g, own))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static bool IsMergeOf(string genre, HashSet<string> own)
    {
        var parts = genre.Split('/', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        return parts.Length > 1 && parts.All(own.Contains);
    }
}
