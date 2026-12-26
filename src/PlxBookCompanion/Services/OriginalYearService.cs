using PlxBookCompanion.Helpers;

namespace PlxBookCompanion.Services;

/// <summary>
/// Resolves the year a book was first published, not the year of its audiobook edition, which is what
/// Audible and Storytel report. Asks Open Library.
/// </summary>
public class OriginalYearService(OpenLibraryService openLibrary)
{
    public string? LastDebugMessage { get; private set; }

    /// <param name="title">Title as it appears on the audiobook.</param>
    /// <param name="author">Author name; greatly improves match quality.</param>
    /// <param name="editionYear">
    /// Year of the edition at hand (Storytel/Plex/ID3), used as an upper bound - an original
    /// cannot appear after its own translation. Pass null if unknown.
    /// </param>
    public async Task<OriginalYearResult?> ResolveAsync(string title, string? author, int? editionYear = null)
    {
        if (string.IsNullOrWhiteSpace(title))
            return null;

        // "[Dramatized Adaptation]" and friends describe the audiobook, not the book, and make
        // every catalogue return nothing - which used to leave the caller with the Audible year.
        // Audible also prefixes series names ("Alcatraz Versus The Dark Talent" is "The Dark
        // Talent"), so when the full title finds nothing, shorter variants get a turn.
        var debug = new List<string>();
        foreach (var variant in TitleCleaner.LookupVariants(title))
        {
            var result = await ResolveExactAsync(variant, author, editionYear);
            if (result != null)
            {
                if (debug.Count > 0)
                    LastDebugMessage = $"'{variant}' after {string.Join("; ", debug)}: {LastDebugMessage}";
                return result;
            }
            debug.Add($"'{variant}' -> {LastDebugMessage}");
        }

        LastDebugMessage = string.Join("; ", debug);
        return null;
    }

    private async Task<OriginalYearResult?> ResolveExactAsync(string title, string? author, int? editionYear)
    {
        var year = (await openLibrary.SearchAsync(title, author))?.FirstPublishYear;
        if (year is int found && IsPlausible(found, editionYear))
        {
            LastDebugMessage = $"Open Library gave {found}";
            return new OriginalYearResult { Year = found, Source = "Open Library" };
        }

        LastDebugMessage = "No year found";
        return null;
    }

    private static bool IsPlausible(int? year, int? editionYear)
    {
        if (year is not int value)
            return false;
        if (value < 1450 || value > DateTime.Now.Year + 1)
            return false;
        // An original cannot be published after the edition that translates it.
        return editionYear is not int edition || value <= edition;
    }
}

public class OriginalYearResult
{
    public int Year { get; set; }

    /// <summary>Which catalogue supplied the year - shown in debug output.</summary>
    public string? Source { get; set; }

}
