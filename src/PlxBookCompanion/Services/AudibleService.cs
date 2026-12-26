using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;
using PlxBookCompanion.Helpers;

namespace PlxBookCompanion.Services;

/// <summary>
/// Service for fetching audiobook metadata from Audible API
/// Searches the store of the country in force (see BookMarkets).
/// </summary>
public class AudibleService
{
    private readonly HttpClient _httpClient;
    private readonly IBookMarketSource _market;
    private string ApiUrl => $"https://{_market.Current.AudibleApiHost}/1.0/catalog/products";

    public AudibleService(IBookMarketSource market)
    {
        _market = market;
        _httpClient = new HttpClient();
        // HttpClient defaults to a 100 second timeout, which reads as a frozen UI when a
        // catalogue is slow. Metadata lookups are optional enrichment - fail fast instead.
        _httpClient.Timeout = TimeSpan.FromSeconds(20);
        _httpClient.DefaultRequestHeaders.Add("User-Agent", "Audible/3.0");
    }

    /// <summary>
    /// Last debug message from search
    /// </summary>
    public string? LastDebugMessage { get; private set; }

    /// <summary>
    /// Search for an audiobook on Audible
    /// </summary>
    /// <param name="title">Book title</param>
    /// <param name="author">Author name (optional but recommended)</param>
    /// <returns>Search results</returns>
    public async Task<List<AudibleSearchResult>> SearchAsync(string title, string? author = null)
    {
        LastDebugMessage = null;
        var results = new List<AudibleSearchResult>();
        if (string.IsNullOrWhiteSpace(title))
            return results;

        // ID3 titles often carry a subtitle: "Genesis: A Robert Hunter Thriller". Audible's keyword
        // search wants every word to match, so that string found only the Spanish edition (whose
        // subtitle happens to contain "Robert Hunter") and missed the English one. Search the bare
        // title with the author as its own parameter first; fall back to keywords only when that
        // yields nothing, since keyword matching is what worked for everything else before.
        var coreTitle = CoreTitle(title);
        var attempts = new List<(string label, string query)>();
        if (!string.IsNullOrWhiteSpace(author))
        {
            attempts.Add(("title+author", $"title={Uri.EscapeDataString(coreTitle)}&author={Uri.EscapeDataString(author)}"));
        }
        attempts.Add(("keywords", $"keywords={Uri.EscapeDataString(string.IsNullOrWhiteSpace(author) ? title : $"{title} {author}")}"));
        if (!string.Equals(coreTitle, title, StringComparison.OrdinalIgnoreCase))
        {
            attempts.Add(("keywords (core title)", $"keywords={Uri.EscapeDataString(string.IsNullOrWhiteSpace(author) ? coreTitle : $"{coreTitle} {author}")}"));
        }

        var market = _market.Current;
        var debug = new List<string>();
        foreach (var (label, query) in attempts)
        {
            try
            {
                // "series" must be asked for explicitly — without it the search results carry no series at all,
                // which is why English books never got Collection/Part filled in (the ASIN lookup always had it).
                var url = $"https://{market.AudibleApiHost}/1.0/catalog/products?response_groups=product_desc,product_extended_attrs,contributors,category_ladders,product_attrs,media,series&num_results=10&products_sort_by=Relevance&{query}";
                var json = await _httpClient.GetStringAsync(url);
                var products = JObject.Parse(json)["products"] as JArray;
                var count = products?.Count ?? 0;
                debug.Add($"{label}: {count}");

                if (products != null && count > 0)
                {
                    // Every store also sells books in other languages. The country's own language goes
                    // first; within a language Audible's order is kept.
                    results.AddRange(products.Cast<JObject>()
                        .Select(p => ParseProduct(p, market.AudibleSite))
                        .OrderBy(r => string.Equals(r.Language, market.AudibleLanguage, StringComparison.OrdinalIgnoreCase) ? 0 : 1));
                    LastDebugMessage = $"Found {count} results via {label} ({string.Join(", ", debug)}) URL: {url}";
                    return results;
                }
            }
            catch (Exception ex)
            {
                debug.Add($"{label}: ERROR {ex.GetType().Name}: {ex.Message}");
            }
        }

        LastDebugMessage = $"No results found ({string.Join(", ", debug)})";
        return results;
    }

    /// <summary>
    /// Resolves the individual book titles of a series from a box-set title such as
    /// "The Magitech Chronicles 01-07 - The Complete Series". A box-set m4b only carries the series
    /// name, so the split used to produce "Book 1".."Book 7" folders that had to be identified by hand
    /// before Prepare Book could find any metadata. Audible tags each product with its series and
    /// sequence number, which gives the mapping 1 -> "Tech Mage", 2 -> "Void Wyrm", ... directly.
    /// </summary>
    /// <param name="boxSetTitle">Title or album of the box set; range and "complete series" markers are stripped.</param>
    /// <param name="author">Author, used to narrow the search and reject other series with the same name.</param>
    /// <param name="expectedCount">How many books the split found; missing numbers get a targeted follow-up search.</param>
    public async Task<SeriesBookTitles?> GetSeriesBookTitlesAsync(string boxSetTitle, string? author, int expectedCount, CancellationToken cancellationToken = default)
    {
        LastDebugMessage = null;
        var seriesName = SeriesNameFromBoxSetTitle(boxSetTitle);
        if (string.IsNullOrWhiteSpace(seriesName))
            return null;

        var found = new Dictionary<int, (string title, string? language, string? releaseDate)>();
        string? matchedSeries = null;

        async Task CollectAsync(string keywords)
        {
            var url = $"{ApiUrl}?response_groups=product_desc,product_attrs,contributors,series&num_results=50&products_sort_by=Relevance&keywords={Uri.EscapeDataString(keywords)}";
            var json = await _httpClient.GetStringAsync(url, cancellationToken);
            var products = JObject.Parse(json)["products"] as JArray;
            if (products == null) return;

            var authorLast = author?.Split(' ', StringSplitOptions.RemoveEmptyEntries).LastOrDefault();
            foreach (var product in products.Cast<JObject>())
            {
                if (product["series"] is not JArray seriesList) continue;
                if (!string.IsNullOrEmpty(authorLast))
                {
                    var authors = (product["authors"] as JArray)?.Select(a => a["name"]?.ToString() ?? "") ?? Enumerable.Empty<string>();
                    if (!authors.Any(a => a.Contains(authorLast, StringComparison.OrdinalIgnoreCase))) continue;
                }

                foreach (var entry in seriesList)
                {
                    var seriesTitle = entry["title"]?.ToString();
                    if (Helpers.TitleCleaner.MatchScore(seriesName, seriesTitle) == 0) continue;

                    // Only a plain number is one book; "1-7" is a box set, "1.5" a novella.
                    var sequence = entry["sequence"]?.ToString();
                    if (string.IsNullOrEmpty(sequence) || !Regex.IsMatch(sequence, @"^\d+$")) continue;
                    var number = int.Parse(sequence);
                    var title = product["title"]?.ToString();
                    if (string.IsNullOrWhiteSpace(title)) continue;

                    matchedSeries ??= seriesTitle;
                    var candidate = (title, product["language"]?.ToString(), product["release_date"]?.ToString());
                    if (!found.TryGetValue(number, out var existing) || Prefer(candidate, existing))
                        found[number] = candidate;
                }
            }
        }

        // The title in the country's language is the one we want, then the English one; among those, the
        // first release.
        var language = _market.Current.AudibleLanguage;
        int Rank(string? l) => string.Equals(l, language, StringComparison.OrdinalIgnoreCase) ? 0
            : string.Equals(l, "english", StringComparison.OrdinalIgnoreCase) ? 1 : 2;
        bool Prefer((string title, string? language, string? releaseDate) a, (string title, string? language, string? releaseDate) b)
        {
            if (Rank(a.language) != Rank(b.language)) return Rank(a.language) < Rank(b.language);
            return string.CompareOrdinal(a.releaseDate ?? "9999", b.releaseDate ?? "9999") < 0;
        }

        try
        {
            await CollectAsync(string.IsNullOrWhiteSpace(author) ? seriesName : $"{seriesName} {author}");

            // A relevance search rarely lists every volume of a long series; ask for the gaps by number.
            for (var n = 1; n <= expectedCount && found.Count < expectedCount; n++)
            {
                if (found.ContainsKey(n)) continue;
                cancellationToken.ThrowIfCancellationRequested();
                await CollectAsync(string.IsNullOrWhiteSpace(author) ? $"{seriesName} book {n}" : $"{seriesName} book {n} {author}");
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LastDebugMessage = $"ERROR: {ex.GetType().Name}: {ex.Message}";
            if (found.Count == 0) return null;
        }

        if (found.Count == 0)
        {
            LastDebugMessage = $"No series matching '{seriesName}' found";
            return null;
        }

        var titles = found.ToDictionary(kv => kv.Key, kv => kv.Value.title);
        LastDebugMessage = $"Series '{matchedSeries}': {titles.Count}/{expectedCount} titles ({string.Join(", ", titles.OrderBy(kv => kv.Key).Select(kv => $"{kv.Key}={kv.Value}"))})";
        return new SeriesBookTitles { SeriesTitle = matchedSeries ?? seriesName, Titles = titles, FirstVolume = FirstVolumeFromBoxSetTitle(boxSetTitle) };
    }

    /// <summary>
    /// "… 04-07 …" -> 4: the box may start mid-series, and then its first book is not volume 1.
    /// </summary>
    internal static int FirstVolumeFromBoxSetTitle(string title)
    {
        var m = Regex.Match(title, @"\b(\d{1,2})\s*[-–]\s*\d{1,2}\b");
        return m.Success && int.TryParse(m.Groups[1].Value, out var first) && first > 0 ? first : 1;
    }

    /// <summary>
    /// "The Magitech Chronicles 01-07 - The Complete Series" -> "The Magitech Chronicles".
    /// </summary>
    internal static string SeriesNameFromBoxSetTitle(string title)
    {
        var name = Helpers.TitleCleaner.StripEditionQualifiers(title);
        // Volume ranges: "01-07", "Books 1-7", "Vol. 1 - 3"
        name = Regex.Replace(name, @"\b(?:books?|vols?\.?|volumes?)?\s*\d{1,2}\s*[-–]\s*\d{1,2}\b", " ", RegexOptions.IgnoreCase);
        // Box-set markers
        name = Regex.Replace(name, @"\b(?:the\s+)?(?:complete|collected|entire)\s+(?:series|collection|saga|trilogy|set|edition)\b|\b(?:box\s*set|boxed\s+set|omnibus|bundle|collection|trilogy)\b", " ", RegexOptions.IgnoreCase);
        name = Regex.Replace(name, @"\s+", " ");
        name = Regex.Replace(name, @"(\s*[-–:,]\s*)+$", "");
        name = Regex.Replace(name, @"^(\s*[-–:,]\s*)+", "");
        return name.Trim();
    }

    /// <summary>
    /// The title without subtitle or edition notes: "Genesis: A Robert Hunter Thriller" -> "Genesis".
    /// </summary>
    private static string CoreTitle(string title)
    {
        var core = Helpers.TitleCleaner.StripEditionQualifiers(title);
        var colon = core.IndexOf(':');
        if (colon > 0)
            core = core[..colon];
        core = core.Trim();
        return core.Length > 0 ? core : title.Trim();
    }

    /// <summary>
    /// Maps one catalog product (from search or direct ASIN lookup) to a result.
    /// </summary>
    private static AudibleSearchResult ParseProduct(JObject product, string site)
    {
        var result = new AudibleSearchResult
        {
            Asin = product["asin"]?.ToString(),
            Site = site,
            Title = product["title"]?.ToString(),
            Subtitle = product["subtitle"]?.ToString(),
            Publisher = product["publisher_name"]?.ToString(),
            Language = product["language"]?.ToString(),
            Authors = (product["authors"] as JArray)?
                .Select(a => a["name"]?.ToString() ?? "")
                .Where(n => !string.IsNullOrEmpty(n))
                .ToList() ?? new List<string>(),
            Narrators = (product["narrators"] as JArray)?
                .Select(n => n["name"]?.ToString() ?? "")
                .Where(n => !string.IsNullOrEmpty(n))
                .ToList() ?? new List<string>(),
            Summary = product["publisher_summary"]?.ToString(),
            RuntimeMinutes = product["runtime_length_min"]?.Value<int>()
        };

        // Extract categories/genres
        if (product["category_ladders"] is JArray categoryLadders)
        {
            var genres = new HashSet<string>();
            foreach (var ladder in categoryLadders)
            {
                if (ladder["ladder"] is JArray rungs)
                {
                    foreach (var rung in rungs)
                    {
                        var name = rung["name"]?.ToString();
                        if (!string.IsNullOrEmpty(name) && name != "Audiobooks")
                            genres.Add(name);
                    }
                }
            }
            result.Categories = genres.ToList();
        }

        // Extract series info. A book can belong to more than one: Baldacci's Daylight is both
        // "John Puller 5" and "Atlee Pine 3", and Audible returns them in an order of its own. The
        // first is kept as the primary because names and track titles need exactly one, and every
        // series is kept so the book can be filed under all of them in Plex.
        if (product["series"] is JArray series && series.Count > 0)
        {
            foreach (var entry in series)
            {
                var title = entry["title"]?.ToString();
                if (string.IsNullOrWhiteSpace(title)) continue;
                result.AllSeries.Add(new BookSeries { Title = title, Order = ParseSequence(entry["sequence"]?.ToString()) ?? 0 });
            }

            var first = result.AllSeries.FirstOrDefault();
            result.Series = first?.Title;
            result.SeriesOrder = first is { Order: > 0 } ? first.Order : null;
        }

        // Extract cover image URL - try 500px, fall back to other sizes
        var productImages = product["product_images"];
        if (productImages != null)
        {
            result.ImageUrl = productImages["500"]?.ToString()
                ?? productImages["1024"]?.ToString()
                ?? productImages["252"]?.ToString();
        }

        // Extract release year from release_date (format: "2017-02-27")
        var releaseDateStr = product["release_date"]?.ToString();
        if (!string.IsNullOrEmpty(releaseDateStr) && releaseDateStr.Length >= 4
            && int.TryParse(releaseDateStr[..4], out var year))
        {
            result.ReleaseYear = year;
        }
        result.ReleaseDate = ReleaseDates.Normalize(releaseDateStr);

        return result;
    }

    /// <summary>
    /// Get URL for searching on Audible website
    /// </summary>
    /// <summary>
    /// Audible's series "sequence" is a string: "1", "3", sometimes "1.5" for a novella, blank for
    /// prequels/companions. Plex's part number is an integer, so take the leading integer or nothing.
    /// </summary>
    private static int? ParseSequence(string? sequence)
    {
        if (string.IsNullOrWhiteSpace(sequence)) return null;
        var m = Regex.Match(sequence.Trim(), @"^\d+");
        return m.Success && int.TryParse(m.Value, out var n) ? n : null;
    }

    public string GetSearchUrl(string query)
    {
        return $"https://{_market.Current.AudibleWebHost}/search?keywords={Uri.EscapeDataString(query)}";
    }

    // Audible ASINs come in two flavours: standard `B` + 9 alphanumerics (e.g. B004P8DOHY)
    // and numeric/ISBN-style 10 digits (e.g. 0655679820). Match the explicit path segment
    // `/pd/.../<ASIN>` first so we don't pick up random 10-digit numbers elsewhere in the URL.
    private static readonly Regex AsinFromPdPathRegex = new(@"/pd/(?:[^/?]+/)?([A-Z0-9]{10})(?:[?/]|$)", RegexOptions.Compiled);
    private static readonly Regex BareAsinRegex = new(@"\b(B[0-9A-Z]{9}|[0-9]{10})\b", RegexOptions.Compiled);

    // Maps Audible website TLD → API host. Used to honor the regional catalog the user is browsing,
    // since the same book can have different ASINs per region.
    private static readonly Dictionary<string, string> RegionalApiHosts = new(StringComparer.OrdinalIgnoreCase)
    {
        ["audible.com"] = "api.audible.com",
        ["audible.co.uk"] = "api.audible.co.uk",
        ["audible.de"] = "api.audible.de",
        ["audible.fr"] = "api.audible.fr",
        ["audible.it"] = "api.audible.it",
        ["audible.es"] = "api.audible.es",
        ["audible.ca"] = "api.audible.ca",
        ["audible.com.au"] = "api.audible.com.au",
        ["audible.co.jp"] = "api.audible.co.jp",
        ["audible.in"] = "api.audible.in",
        ["audible.com.br"] = "api.audible.com.br",
    };

    /// <summary>
    /// Look up a single book by Audible URL or ASIN. Audible's keyword search API
    /// doesn't always surface older editions even when they exist in the catalog
    /// (e.g. B004P8DOHY "The Knife of Never Letting Go" on UK). Direct catalog
    /// lookup by ASIN always works.
    /// </summary>
    /// <param name="urlOrAsin">Full Audible product URL or a bare ASIN (B + 9 chars)</param>
    public async Task<AudibleSearchResult?> LookupByUrlOrAsinAsync(string urlOrAsin)
    {
        LastDebugMessage = null;
        if (string.IsNullOrWhiteSpace(urlOrAsin))
            return null;

        var trimmed = urlOrAsin.Trim();

        // The store in the pasted address decides. A bare ASIN is looked for in the chosen country's
        // store first and then in the two large English ones. Longest name first: "audible.com" is
        // also the beginning of "audible.com.au".
        var site = RegionalApiHosts.Keys
            .OrderByDescending(k => k.Length)
            .FirstOrDefault(k => trimmed.Contains(k, StringComparison.OrdinalIgnoreCase));
        var sites = site != null
            ? new[] { site }
            : new[] { _market.Current.AudibleSite, "audible.com", "audible.co.uk" }.Distinct().ToArray();

        // Prefer the explicit /pd/.../<ASIN> path segment; fall back to a bare ASIN token.
        string? asin = null;
        var pathMatch = AsinFromPdPathRegex.Match(trimmed);
        if (pathMatch.Success)
            asin = pathMatch.Groups[1].Value;
        else
        {
            var bareMatch = BareAsinRegex.Match(trimmed);
            if (bareMatch.Success)
                asin = bareMatch.Value;
        }
        if (string.IsNullOrEmpty(asin))
        {
            LastDebugMessage = "Could not extract ASIN from input";
            return null;
        }

        foreach (var candidate in sites)
        {
            try
            {
                var url = $"https://{RegionalApiHosts[candidate]}/1.0/catalog/products/{asin}?response_groups=product_desc,product_extended_attrs,contributors,category_ladders,product_attrs,media,series";
                var json = await _httpClient.GetStringAsync(url);

                // A store that does not sell the book still answers, with a product that has no title.
                if (JObject.Parse(json)["product"] is JObject product && !string.IsNullOrWhiteSpace(product["title"]?.ToString()))
                {
                    var result = ParseProduct(product, candidate);
                    LastDebugMessage = $"Found: {result.Title} ({asin}) on {candidate}";
                    return result;
                }

                LastDebugMessage = $"ASIN {asin} not found on {string.Join(", ", sites)}";
            }
            catch (Exception ex)
            {
                LastDebugMessage = $"ERROR ({candidate}): {ex.GetType().Name}: {ex.Message}";
            }
        }

        return null;
    }
}

/// <summary>Book titles of a series keyed by sequence number.</summary>
public class SeriesBookTitles
{
    public string SeriesTitle { get; set; } = "";
    public Dictionary<int, string> Titles { get; set; } = new();
    /// <summary>Series volume of the box set's first book (from a "04-07" range in its title), 1 when absent.</summary>
    public int FirstVolume { get; set; } = 1;

    /// <summary>Title for the n:th book in the box (1-based), or null when unknown.</summary>
    public string? TitleForBoxPosition(int position) =>
        Titles.TryGetValue(position + FirstVolume - 1, out var title) ? title : null;
}

/// <summary>
/// Result from Audible search
/// </summary>
public class AudibleSearchResult
{
    public string? Asin { get; set; }
    /// <summary>The store the hit came from, e.g. "audible.de". An ASIN often exists in one store only.</summary>
    public string Site { get; set; } = "audible.com";
    /// <summary>The book's page in that store.</summary>
    public string? ProductUrl => string.IsNullOrWhiteSpace(Asin)
        ? null
        : $"https://www.{Site}/pd/{Asin}?overrideBaseCountry=true&ipRedirectOverride=true";
    public string? Title { get; set; }
    public string? Subtitle { get; set; }
    public string? Publisher { get; set; }
    /// <summary>Audible language code as reported by the catalog, e.g. "english", "spanish".</summary>
    public string? Language { get; set; }
    public List<string> Authors { get; set; } = new();
    public List<string> Narrators { get; set; } = new();
    public List<string> Categories { get; set; } = new();
    public string? Summary { get; set; }
    public string? Series { get; set; }

    /// <summary>
    /// Every series the book belongs to, primary first. A crossover novel is genuinely in two, and
    /// Plex can hold it in both collections.
    /// </summary>
    public List<BookSeries> AllSeries { get; set; } = new();
    public int? SeriesOrder { get; set; }
    public int? RuntimeMinutes { get; set; }
    public string? ImageUrl { get; set; }
    public int? ReleaseYear { get; set; }
    /// <summary>The audiobook edition's release_date, yyyy-MM-dd.</summary>
    public string? ReleaseDate { get; set; }

    /// <summary>
    /// Combined authors string
    /// </summary>
    public string AuthorsString => string.Join(", ", Authors);

    /// <summary>
    /// Combined narrators string
    /// </summary>
    public string NarratorsString => string.Join(", ", Narrators);
}

/// <summary>One series a book belongs to, with its number in that series.</summary>
public class BookSeries
{
    public string Title { get; set; } = "";
    public int Order { get; set; }

    /// <summary>"Atlee Pine 3", the form the series field and the collection tag use.</summary>
    public override string ToString() => Order > 0 ? $"{Title} {Order}" : Title;
}
