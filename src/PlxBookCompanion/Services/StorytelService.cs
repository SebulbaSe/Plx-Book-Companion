using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using PlxBookCompanion.Helpers;
using PlxBookCompanion.Models;

namespace PlxBookCompanion.Services;

/// <summary>
/// Service for fetching and parsing Storytel book metadata
/// </summary>
public class StorytelService
{
    private readonly HttpClient _httpClient;
    private const string BaseUrl = "https://www.storytel.com";
    private const string ApiUrl = "https://www.storytel.com/api/search.action";
    private readonly IBookMarketSource _market;

    public StorytelService(IBookMarketSource market)
    {
        _market = market;
        // The book page is served gzip/brotli-compressed and HttpClient does NOT decompress by
        // default - without this the HTML comes back as binary noise and the genre scrape finds
        // nothing. The search API is unaffected (it is small enough to be served plain).
        _httpClient = new HttpClient(new HttpClientHandler
        {
            AutomaticDecompression = System.Net.DecompressionMethods.GZip
                                   | System.Net.DecompressionMethods.Deflate
                                   | System.Net.DecompressionMethods.Brotli
        });
        // HttpClient defaults to a 100 second timeout, which reads as a frozen UI when a
        // catalogue is slow. Metadata lookups are optional enrichment - fail fast instead.
        _httpClient.Timeout = TimeSpan.FromSeconds(20);
        _httpClient.DefaultRequestHeaders.Add("User-Agent", "Mozilla/5.0 (Macintosh; Intel Mac OS X 10_15_7) AppleWebKit/537.36");
    }

    /// <summary>
    /// Read the full genre list off a Storytel book page.
    ///
    /// search.action used to return the detailed tags in book.tags, but Storytel stopped populating
    /// that field - it now comes back as an empty array for every book, leaving only the broad
    /// category ("Romaner"). The book page still carries the full list in its schema.org JSON-LD:
    /// "genre" holds the category and "keywords" the detailed tags ("Historisk roman",
    /// "Psychological thriller", ...). Scraping that back is the only way to get them now.
    ///
    /// Returns an empty list on any failure - genres are enrichment, never worth failing the flow.
    /// </summary>
    public async Task<List<string>> GetBookPageGenresAsync(string? bookUrl)
    {
        var genres = new List<string>();
        if (string.IsNullOrWhiteSpace(bookUrl)) return genres;

        try
        {
            var html = await _httpClient.GetStringAsync(bookUrl);

            foreach (Match block in Regex.Matches(html,
                         @"<script[^>]*application/ld\+json[^>]*>(.*?)</script>",
                         RegexOptions.Singleline | RegexOptions.IgnoreCase))
            {
                JToken parsed;
                try { parsed = JToken.Parse(block.Groups[1].Value); }
                catch { continue; }

                // The payload is a single object with an "@graph" array, not a bare Book node.
                var nodes = parsed is JObject obj && obj["@graph"] is JArray graph
                    ? graph.OfType<JObject>()
                    : parsed is JArray arr ? arr.OfType<JObject>() : new[] { parsed as JObject }.OfType<JObject>();

                foreach (var node in nodes)
                {
                    var type = node["@type"]?.ToString();
                    if (type != "Book" && type != "Audiobook") continue;

                    var category = node["genre"]?.ToString();
                    if (!string.IsNullOrWhiteSpace(category))
                        AddGenre(genres, category);

                    var keywords = node["keywords"];
                    if (keywords is JArray keywordArray)
                    {
                        foreach (var kw in keywordArray)
                            AddGenre(genres, kw.ToString());
                    }
                    else if (keywords != null && keywords.Type == JTokenType.String)
                    {
                        // Some pages serialize keywords as one comma-separated string.
                        foreach (var kw in keywords.ToString().Split(','))
                            AddGenre(genres, kw);
                    }

                    if (genres.Count > 0)
                    {
                        LastDebugMessage = $"Genres from book page: {string.Join(", ", genres)}";
                        return genres;
                    }
                }
            }

            LastDebugMessage = "No genres found on book page";
        }
        catch (Exception ex)
        {
            LastDebugMessage = $"ERROR (book page genres): {ex.GetType().Name}: {ex.Message}";
        }

        return genres;
    }

    private static void AddGenre(List<string> genres, string? value)
    {
        var trimmed = value?.Trim();
        if (!string.IsNullOrEmpty(trimmed) && !genres.Contains(trimmed, StringComparer.OrdinalIgnoreCase))
            genres.Add(trimmed);
    }

    /// <summary>
    /// Last debug message from search
    /// </summary>
    public string? LastDebugMessage { get; private set; }

    /// <summary>
    /// Search for books on Storytel using their API
    /// </summary>
    public async Task<List<StorytelSearchResult>> SearchAsync(string query)
    {
        var results = new List<StorytelSearchResult>();
        LastDebugMessage = null;

        try
        {
            // Without request_locale Storytel goes by the caller's IP address.
            var market = _market.Current;
            var url = $"{ApiUrl}?request_locale={market.StorytelLocale}&q={Uri.EscapeDataString(query)}";
            LastDebugMessage = $"URL: {url}";

            var json = await _httpClient.GetStringAsync(url);
            LastDebugMessage = $"Response: {json?.Length ?? 0} chars";

            var response = JObject.Parse(json);
            var books = response["books"] as JArray;
            LastDebugMessage = $"Found {books?.Count ?? 0} books in response";

            if (books == null) return results;

            foreach (var item in books)
            {
                // Skip if item is not a JObject (could be null or primitive)
                if (item is not JObject itemObj) continue;

                var book = itemObj["book"];
                // Skip if book is not a JObject
                if (book is not JObject bookObj) continue;

                var title = GetStringValue(bookObj, "name");
                var authorsString = GetStringValue(bookObj, "authorsAsString");
                var consumableId = GetStringValue(bookObj, "consumableId");

                if (string.IsNullOrEmpty(title)) continue;

                // Get narrators from abook if available (abook might be null or not an object)
                var abook = itemObj["abook"] as JObject;
                var narratorString = abook != null ? GetStringValue(abook, "narratorAsString") : null;

                // Get description from abook or ebook
                var description = abook != null ? GetStringValue(abook, "description") : null;

                // Storytel reports the recording length in milliseconds ("length": 13301000) and as
                // ready-made text ("lengthInHHMM": "3T 41min"). The number is used, because the text
                // is localised and cannot be compared with anything.
                int? durationSeconds = null;
                if (abook?["length"]?.Type is JTokenType.Integer or JTokenType.Float)
                {
                    var ms = abook["length"]!.Value<long>();
                    if (ms > 0) durationSeconds = (int)(ms / 1000);
                }
                if (string.IsNullOrEmpty(description))
                {
                    var ebook = itemObj["ebook"] as JObject;
                    description = ebook != null ? GetStringValue(ebook, "description") : null;
                }

                // Get publisher (can be object with name or just a string)
                string? publisher = null;
                if (abook != null)
                {
                    var abookPublisher = abook["publisher"];
                    if (abookPublisher is JObject abookPubObj)
                        publisher = GetStringValue(abookPubObj, "name");
                    else if (abookPublisher is JValue abookPubVal && abookPubVal.Type == JTokenType.String)
                        publisher = abookPubVal.ToString();
                }

                if (string.IsNullOrEmpty(publisher))
                {
                    var ebook = itemObj["ebook"] as JObject;
                    if (ebook != null)
                    {
                        var ebookPublisher = ebook["publisher"];
                        if (ebookPublisher is JObject ebookPubObj)
                            publisher = GetStringValue(ebookPubObj, "name");
                        else if (ebookPublisher is JValue ebookPubVal && ebookPubVal.Type == JTokenType.String)
                            publisher = ebookPubVal.ToString();
                    }
                }

                // Get categories/tags
                var categories = new List<string>();
                var categoryToken = bookObj["category"];
                if (categoryToken is JObject categoryObj)
                {
                    var categoryTitle = GetStringValue(categoryObj, "title");
                    if (!string.IsNullOrEmpty(categoryTitle))
                        categories.Add(categoryTitle);
                }
                else if (categoryToken is JValue categoryVal && categoryVal.Type == JTokenType.String)
                {
                    var categoryStr = categoryVal.ToString();
                    if (!string.IsNullOrEmpty(categoryStr))
                        categories.Add(categoryStr);
                }

                var tags = bookObj["tags"] as JArray;
                if (tags != null)
                {
                    foreach (var tag in tags)
                    {
                        string? tagName = null;
                        if (tag is JObject tagObj)
                            tagName = GetStringValue(tagObj, "name");
                        else if (tag is JValue tagVal && tagVal.Type == JTokenType.String)
                            tagName = tagVal.ToString();

                        if (!string.IsNullOrEmpty(tagName) && !categories.Contains(tagName))
                            categories.Add(tagName);
                    }
                }

                // Get series info (series is an array, but could be other types)
                string? seriesName = null;
                int? seriesOrder = null;
                var seriesToken = bookObj["series"];
                if (seriesToken is JArray seriesArray && seriesArray.Count > 0)
                {
                    var firstSeries = seriesArray[0];
                    if (firstSeries is JObject seriesObj)
                        seriesName = GetStringValue(seriesObj, "name");
                    else if (firstSeries is JValue seriesVal && seriesVal.Type == JTokenType.String)
                        seriesName = seriesVal.ToString();

                    var orderInSeries = bookObj["seriesOrder"];
                    if (orderInSeries != null && int.TryParse(orderInSeries.ToString(), out var order))
                    {
                        seriesOrder = order;
                    }
                }
                else if (seriesToken is JObject singleSeriesObj)
                {
                    seriesName = GetStringValue(singleSeriesObj, "name");
                }
                else if (seriesToken is JValue seriesVal && seriesVal.Type == JTokenType.String)
                {
                    seriesName = seriesVal.ToString();
                }

                // Get cover image (prefer largeCover, fall back to cover)
                string? imageUrl = null;
                var largeCover = GetStringValue(bookObj, "largeCover");
                var cover = GetStringValue(bookObj, "cover");
                if (!string.IsNullOrEmpty(largeCover))
                {
                    imageUrl = $"{BaseUrl}{largeCover}";
                }
                else if (!string.IsNullOrEmpty(cover))
                {
                    imageUrl = $"{BaseUrl}{cover}";
                }

                // Get release year from latestReleaseDate (format: "20180928")
                int? releaseYear = null;
                var releaseDateStr = GetStringValue(bookObj, "latestReleaseDate");
                if (!string.IsNullOrEmpty(releaseDateStr) && releaseDateStr.Length >= 4)
                {
                    if (int.TryParse(releaseDateStr[..4], out var year))
                    {
                        releaseYear = year;
                    }
                }

                var slug = BuildSlug(title);
                results.Add(new StorytelSearchResult
                {
                    Title = title,
                    Url = $"{BaseUrl}/{market.StorytelSitePath}/books/{slug}-{consumableId}",
                    Authors = authorsString,
                    Narrators = narratorString,
                    Description = TextCleanupService.CleanDescription(description),
                    Publisher = publisher,
                    Series = seriesName,
                    SeriesOrder = seriesOrder,
                    Categories = categories,
                    DurationSeconds = durationSeconds,
                    ImageUrl = imageUrl,
                    ReleaseYear = releaseYear,
                    ReleaseDate = ReleaseDates.Normalize(releaseDateStr)
                });
            }
        }
        catch (Exception ex)
        {
            LastDebugMessage = $"ERROR: {ex.GetType().Name}: {ex.Message}";
        }

        return results;
    }

    /// <summary>
    /// Build a search URL for the user to open manually
    /// </summary>
    public string GetSearchUrl(string query)
    {
        return $"{BaseUrl}/{_market.Current.StorytelSitePath}/search/all?query={Uri.EscapeDataString(query)}";
    }

    private static string BuildSlug(string? title)
    {
        if (string.IsNullOrWhiteSpace(title)) return "x";
        var normalized = title.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(normalized.Length);
        foreach (var c in normalized)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
                sb.Append(c);
        }
        var ascii = sb.ToString().Normalize(NormalizationForm.FormC).ToLowerInvariant();
        ascii = Regex.Replace(ascii, @"[^a-z0-9]+", "-").Trim('-');
        return string.IsNullOrEmpty(ascii) ? "x" : ascii;
    }

    /// <summary>
    /// Safely get a string value from a JObject property
    /// </summary>
    private static string? GetStringValue(JObject obj, string propertyName)
    {
        var token = obj[propertyName];
        if (token == null) return null;
        if (token.Type == JTokenType.Null) return null;
        if (token is JValue val) return val.ToString();
        return null;
    }
}
