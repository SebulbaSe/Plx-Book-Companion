using PlxBookCompanion.Models;

namespace PlxBookCompanion.Services;

/// <summary>
/// Audible behind the common interface. The conversion to <see cref="StorytelSearchResult"/> used to
/// sit inline in the page; it lives here now so there is one definition of what an Audible hit looks
/// like to the rest of the app.
/// </summary>
public class AudibleMetadataSource(AudibleService audible, IBookMarketSource market) : IBookMetadataSource
{
    public string Key => "audible";
    public string DisplayName => "Audible";
    public string StoreLabel => market.Current.AudibleLabel;
    public bool SupportsDirectLookup => true;
    public string DirectLookupLabel => "Or paste Audible URL / ASIN (when search misses the book)";
    public string DirectLookupPlaceholder => $"https://{market.Current.AudibleWebHost}/pd/.../B004P8DOHY  or  B004P8DOHY";
    public string DirectLookupButtonText => "Fetch by URL/ASIN";

    public async Task<List<StorytelSearchResult>> SearchAsync(string title, string? author, CancellationToken cancellationToken = default)
    {
        var results = await audible.SearchAsync(title, author);
        return results.Select(Convert).ToList();
    }

    public async Task<StorytelSearchResult?> LookupByUrlOrIdAsync(string urlOrId, CancellationToken cancellationToken = default)
    {
        var result = await audible.LookupByUrlOrAsinAsync(urlOrId);
        return result == null ? null : Convert(result);
    }

    public string GetSearchUrl(string query) => audible.GetSearchUrl(query);

    private static StorytelSearchResult Convert(AudibleSearchResult a) => new()
    {
        Title = a.Title,
        Authors = a.AuthorsString,
        Narrators = a.NarratorsString,
        Publisher = a.Publisher,
        // publisher_summary is HTML: <p>, <i>, <b>.
        Description = TextCleanupService.CleanDescription(a.Summary),
        Series = a.Series,
        SeriesOrder = a.SeriesOrder,
        AllSeries = a.AllSeries,
        Categories = a.Categories,
        ImageUrl = a.ImageUrl,
        ReleaseYear = a.ReleaseYear,
        ReleaseDate = a.ReleaseDate,
        // Audible reports whole minutes. It was already fetched and then thrown away here, which is
        // why two editions of the same book looked identical in the result list.
        DurationSeconds = a.RuntimeMinutes is > 0 ? a.RuntimeMinutes * 60 : null,
        Url = a.ProductUrl
    };
}
