using PlxBookCompanion.Models;

namespace PlxBookCompanion.Services;

/// <summary>
/// The one thing pages inject when they need to search for a book. It forwards to whichever source
/// is selected, so no page contains "if audible".
///
/// The selection lives here rather than in the page, because it is a user preference that outlives
/// any one page and is remembered between runs.
/// </summary>
public class BookMetadataService
{
    private const string PreferenceKey = "prepare_search_source";

    private readonly Dictionary<string, IBookMetadataSource> _sources;
    private readonly BookMarketService _market;

    public BookMetadataService(AudibleMetadataSource audible, StorytelMetadataSource storytel, BookMarketService market)
    {
        _market = market;
        _sources = new Dictionary<string, IBookMetadataSource>(StringComparer.OrdinalIgnoreCase)
        {
            [audible.Key] = audible,
            [storytel.Key] = storytel
        };

        Current = audible;
        FollowCountry();
    }

    /// <summary>Take the source that belongs to the country in force: the one last chosen there, else its default.</summary>
    public void FollowCountry()
    {
        if (_sources.TryGetValue(_market.GetSource(PreferenceKey), out var source)) Current = source;
    }

    /// <summary>The source in force right now.</summary>
    public IBookMetadataSource Current { get; private set; }

    /// <summary>Every source, for the dropdown.</summary>
    public IReadOnlyCollection<IBookMetadataSource> Sources => _sources.Values;

    /// <summary>Switch source and remember it. Unknown keys are ignored rather than throwing.</summary>
    public void Select(string key)
    {
        if (!_sources.TryGetValue(key, out var source)) return;

        Current = source;
        _market.SaveSource(PreferenceKey, source.Key);
    }

    public string Key => Current.Key;
    public string DisplayName => Current.DisplayName;
    public bool SupportsDirectLookup => Current.SupportsDirectLookup;

    public string SearchButtonText => Current.SearchButtonText;
    public string SearchingText => Current.SearchingText;
    public string OpenSiteText => Current.OpenSiteText;
    public string ResultOriginText => Current.ResultOriginText;
    public string ShortOriginText => Current.ShortOriginText;
    public string DirectLookupLabel => Current.DirectLookupLabel;
    public string DirectLookupPlaceholder => Current.DirectLookupPlaceholder;
    public string DirectLookupButtonText => Current.DirectLookupButtonText;

    public Task<List<StorytelSearchResult>> SearchAsync(string title, string? author, CancellationToken cancellationToken = default)
        => Current.SearchAsync(title, author, cancellationToken);

    public Task<StorytelSearchResult?> LookupByUrlOrIdAsync(string urlOrId, CancellationToken cancellationToken = default)
        => Current.LookupByUrlOrIdAsync(urlOrId, cancellationToken);

    public string GetSearchUrl(string query) => Current.GetSearchUrl(query);

    public Task<List<string>> GetDetailedGenresAsync(StorytelSearchResult result, CancellationToken cancellationToken = default)
        => Current.GetDetailedGenresAsync(result, cancellationToken);
}
