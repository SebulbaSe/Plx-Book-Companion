using PlxBookCompanion.Models;

namespace PlxBookCompanion.Services;

/// <summary>
/// Storytel behind the common interface. It has no direct URL lookup, so the paste field is hidden
/// when this source is selected - the page asks the interface rather than testing the source name.
/// </summary>
public class StorytelMetadataSource(StorytelService storytel, IBookMarketSource market) : IBookMetadataSource
{
    public string Key => "storytel";
    public string DisplayName => "Storytel";
    public string StoreLabel => market.Current.StorytelLabel;

    public Task<List<StorytelSearchResult>> SearchAsync(string title, string? author, CancellationToken cancellationToken = default)
        => storytel.SearchAsync($"{title} {author}".Trim());

    public string GetSearchUrl(string query) => storytel.GetSearchUrl(query);

    /// <summary>
    /// Storytel's search API returns an empty tags array for every book now, so the detailed genres
    /// are scraped off the book page instead.
    /// </summary>
    public Task<List<string>> GetDetailedGenresAsync(StorytelSearchResult result, CancellationToken cancellationToken = default)
        => storytel.GetBookPageGenresAsync(result.Url);
}
