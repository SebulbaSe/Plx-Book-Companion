using PlxBookCompanion.Models;

namespace PlxBookCompanion.Services;

/// <summary>
/// One place to search for a book's metadata. Two permanent implementations, Audible and Storytel,
/// picked by the dropdown on the Prepare Book page.
///
/// Call sites never test which source is selected. They take <see cref="BookMetadataService"/> and
/// call it; the dropdown decides underneath. The page used to compare a string against "audible" in
/// fourteen places - from button labels to genre handling - and every new field meant touching all
/// of them.
///
/// Both implementations return <see cref="StorytelSearchResult"/>. The name is historical: it is
/// simply the shape the page renders, and Audible results have always been converted into it.
/// </summary>
public interface IBookMetadataSource
{
    /// <summary>Stable key, stored in preferences: "audible" or "storytel".</summary>
    string Key { get; }

    /// <summary>What the user sees: "Audible" or "Storytel".</summary>
    string DisplayName { get; }

    /// <summary>Search by title and author. Author may be empty.</summary>
    Task<List<StorytelSearchResult>> SearchAsync(string title, string? author, CancellationToken cancellationToken = default);

    /// <summary>The source's own search page, for the "open in browser" link.</summary>
    string GetSearchUrl(string query);

    /// <summary>
    /// Look a book up directly by a URL or id the user pasted. Null when the source has no such
    /// concept, which is how the page knows whether to offer the field at all.
    /// </summary>
    Task<StorytelSearchResult?> LookupByUrlOrIdAsync(string urlOrId, CancellationToken cancellationToken = default)
        => Task.FromResult<StorytelSearchResult?>(null);

    /// <summary>True when <see cref="LookupByUrlOrIdAsync"/> does anything. Drives the paste field in the UI.</summary>
    bool SupportsDirectLookup => false;

    /// <summary>
    /// The detailed genres for a chosen result, when the source can give more than the search did.
    /// Storytel scrapes them off the book page because its search API returns an empty tags array;
    /// Audible has nothing beyond what the search already returned, so the default is an empty list.
    /// </summary>
    Task<List<string>> GetDetailedGenresAsync(StorytelSearchResult result, CancellationToken cancellationToken = default)
        => Task.FromResult(new List<string>());

    // Every user-visible string belongs here too. A page that writes
    // `_searchSource == "audible" ? "Audible" : "Storytel"` has to be edited for a third source, and
    // in fourteen places at that - which is exactly what this interface replaced.

    /// <summary>The store in force, with its country: "Audible.de", "Storytel Sweden".</summary>
    string StoreLabel => DisplayName;

    /// <summary>Search button: "Search Audible".</summary>
    string SearchButtonText => $"Search {DisplayName}";

    /// <summary>While a search runs: "Searching Audible...".</summary>
    string SearchingText => $"Searching {DisplayName}...";

    /// <summary>Link that opens the source's own site: "Open Audible".</summary>
    string OpenSiteText => $"Open {DisplayName}";

    /// <summary>Where a chosen result came from: "Metadata from Audible".</summary>
    string ResultOriginText => $"Metadata from {DisplayName}";

    /// <summary>Short form used on a field label: "From Audible".</summary>
    string ShortOriginText => $"From {DisplayName}";

    /// <summary>Label above the paste field, when the source supports one.</summary>
    string DirectLookupLabel => "";

    /// <summary>Placeholder for the paste field, when the source supports one.</summary>
    string DirectLookupPlaceholder => "";

    /// <summary>Button next to the paste field.</summary>
    string DirectLookupButtonText => "";
}
