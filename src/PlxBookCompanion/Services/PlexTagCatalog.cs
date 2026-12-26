namespace PlxBookCompanion.Services;

/// <summary>
/// A pool of values Plex already uses for one kind of tag, feeding an autocomplete. Loaded once per
/// server per session across every audiobook library, and values the user types by hand join the pool
/// for the rest of the session so the second book with a new narrator completes from the first.
///
/// Subclasses only say which Plex list to read; the caching, matching and ranking are shared, which is
/// what keeps the genre, narrator and series fields behaving identically.
/// </summary>
public abstract class PlexTagCatalog(PlexService plex, SettingsService settingsService)
{
    private readonly object _lock = new();
    private List<string> _values = new();
    private Task<List<string>>? _loading;
    private string? _loadedFor;

    protected PlexService Plex { get; } = plex;
    private readonly SettingsService _settings = settingsService;

    /// <summary>Name used in log lines, e.g. "Narrators".</summary>
    protected abstract string Label { get; }

    /// <summary>The values this catalogue holds for one library.</summary>
    protected abstract Task<List<string>> LoadLibraryAsync(string libraryKey);

    public IReadOnlyList<string> Cached => _values;

    public Task<List<string>> GetAllAsync(bool forceRefresh = false)
    {
        lock (_lock)
        {
            var server = Plex.ServerAddress;
            if (string.IsNullOrEmpty(server))
                return Task.FromResult(new List<string>());
            if (!forceRefresh && _loading != null && _loadedFor == server)
                return _loading;

            _loadedFor = server;
            _loading = LoadAsync();
            return _loading;
        }
    }

    private async Task<List<string>> LoadAsync()
    {
        try
        {
            var libraries = (await Plex.GetLibrariesAsync())
                .Where(l => l.Type == "artist" && !string.IsNullOrEmpty(l.Key))
                .ToList();

            // Plex calls a music library an artist library too, and its tags are music: "Soul" and
            // "Soft Rock" turned up among the narrators. The libraries the user has mapped to a
            // folder ARE the audiobook libraries, so that is the filter. A machine with no mappings
            // yet keeps everything rather than suggesting nothing.
            var mapped = libraries.Where(l => _settings.Settings.LibraryMappings.ContainsKey(l.Key!)).ToList();
            if (mapped.Count > 0) libraries = mapped;

            var all = new List<string>();
            foreach (var library in libraries)
                all.AddRange(await LoadLibraryAsync(library.Key!));

            var merged = all.Concat(_values)
                .Where(v => !string.IsNullOrWhiteSpace(v))
                .Distinct(StringComparer.CurrentCultureIgnoreCase)
                .OrderBy(v => v, StringComparer.CurrentCulture)
                .ToList();
            lock (_lock) { _values = merged; }
            Console.WriteLine($"[{Label}] Loaded {merged.Count} values from {libraries.Count} libraries");
            return merged;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[{Label}] Load failed: {ex.Message}");
            lock (_lock) { _loading = null; } // let a later call retry
            return _values;
        }
    }

    /// <summary>
    /// Values matching what has been typed: the text anywhere in the name, case-insensitive, minus
    /// anything already chosen. An exact match comes first, then prefix matches, then the rest, so the
    /// first entry is the one Enter picks.
    /// </summary>
    public IReadOnlyList<string> Suggest(string text, IEnumerable<string> exclude, int max = 8)
    {
        if (string.IsNullOrWhiteSpace(text))
            return Array.Empty<string>();

        var excluded = new HashSet<string>(exclude, StringComparer.CurrentCultureIgnoreCase);
        return _values
            .Where(v => !excluded.Contains(v) && v.Contains(text, StringComparison.CurrentCultureIgnoreCase))
            .OrderBy(v => string.Equals(v, text, StringComparison.CurrentCultureIgnoreCase) ? 0
                        : v.StartsWith(text, StringComparison.CurrentCultureIgnoreCase) ? 1 : 2)
            .ThenBy(v => v, StringComparer.CurrentCulture)
            .Take(max)
            .ToList();
    }

    /// <summary>Plex's own spelling of a value typed by hand, so "scott brick" becomes "Scott Brick".</summary>
    public string? FindExact(string value) =>
        _values.FirstOrDefault(v => string.Equals(v, value, StringComparison.CurrentCultureIgnoreCase));

    public void Remember(string value)
    {
        if (string.IsNullOrWhiteSpace(value)) return;
        lock (_lock)
        {
            if (_values.Contains(value, StringComparer.CurrentCultureIgnoreCase)) return;
            _values = _values.Append(value.Trim()).OrderBy(v => v, StringComparer.CurrentCulture).ToList();
        }
    }
}

/// <summary>
/// Narrators, which Plex stores as style tags on the album. 232 of them on this server, so the field
/// is exactly the kind that benefits: the same readers recur across hundreds of books and typing
/// "Scott Brick" by hand invites a second spelling of someone already there.
/// </summary>
public class NarratorCatalogService(PlexService plex, SettingsService settings) : PlexTagCatalog(plex, settings)
{
    protected override string Label => "Narrators";
    protected override Task<List<string>> LoadLibraryAsync(string libraryKey) => Plex.GetLibraryNarratorsAsync(libraryKey);
}

/// <summary>
/// Genres, which Plex stores as genre tags on the album. Read from the audiobook libraries alone, the
/// same as narrators and series, so a music library's "Soul" is never offered for a book.
/// </summary>
public class GenreCatalogService(PlexService plex, SettingsService settings) : PlexTagCatalog(plex, settings)
{
    protected override string Label => "Genres";
    protected override Task<List<string>> LoadLibraryAsync(string libraryKey) => Plex.GetLibraryGenresAsync(libraryKey);
}

/// <summary>Series, which Plex stores as collections on the album.</summary>
public class SeriesCatalogService(PlexService plex, SettingsService settings) : PlexTagCatalog(plex, settings)
{
    protected override string Label => "Series";
    protected override Task<List<string>> LoadLibraryAsync(string libraryKey) => Plex.GetLibraryCollectionsAsync(libraryKey);
}
