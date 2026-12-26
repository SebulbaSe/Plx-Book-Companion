namespace PlxBookCompanion.Services;

/// <summary>
/// The authors page's work in progress, kept while the page is away. The page
/// reopens on the author it showed, with the search results and the text written so far.
/// </summary>
public class AuthorPortraitSession
{
    private readonly Dictionary<string, AuthorBioDraft> _drafts = new();
    private readonly object _gate = new();

    /// <summary>The library the selection belongs to; another library starts over.</summary>
    public string? LibraryKey { get; set; }

    /// <summary>The author the page shows, or null for the list.</summary>
    public string? SelectedAuthorKey { get; set; }

    /// <summary>The last search, and whose it was.</summary>
    public string? SearchedAuthorKey { get; private set; }
    public AuthorSearchResults? SearchResults { get; private set; }

    public void KeepSearch(string authorKey, AuthorSearchResults? results)
    {
        SearchedAuthorKey = authorKey;
        SearchResults = results;
    }

    /// <summary>The author's Custom text, the same object every time.</summary>
    public AuthorBioDraft Draft(string authorKey)
    {
        lock (_gate)
        {
            if (!_drafts.TryGetValue(authorKey, out var draft))
                _drafts[authorKey] = draft = new AuthorBioDraft();
            return draft;
        }
    }
}

/// <summary>One author's Custom biography.</summary>
public class AuthorBioDraft
{
    public AuthorBiography Custom { get; } = new() { Text = "", Source = "Custom", Language = "" };
}
