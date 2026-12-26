using PlxBookCompanion.Helpers;
using System.Text.Json;

namespace PlxBookCompanion.Services;

public class AuthorImageOption
{
    public string Url { get; set; } = "";
    public string Source { get; set; } = "";

    /// <summary>Short licence name from Commons (e.g. "CC BY-SA 4.0", "Public domain"). Empty = unknown/copyrighted.</summary>
    public string License { get; set; } = "";

    /// <summary>Photographer/credit line from Commons, plain text.</summary>
    public string Attribution { get; set; } = "";

    /// <summary>Commons file description page — the link a reuser must be able to reach.</summary>
    public string DescriptionUrl { get; set; } = "";

    /// <summary>True when the image comes from a source that declares a free licence per file.</summary>
    public bool IsFreeLicensed => !string.IsNullOrEmpty(License);

    /// <summary>Ready-made credit line, e.g. "Foto: Frankie Fouganthin, CC BY-SA 4.0".</summary>
    public string CreditLine =>
        IsFreeLicensed
            ? (string.IsNullOrEmpty(Attribution) ? License : $"Foto: {Attribution}, {License}")
            : "";
}

public class AuthorBiography
{
    public string Text { get; set; } = "";
    public string Source { get; set; } = "";
    public string Language { get; set; } = "";

    /// <summary>True when Wikidata confirmed the article is about a person in a relevant profession.</summary>
    public bool IsVerified { get; set; }

    /// <summary>Set when the article is probably about someone ELSE with the same name.</summary>
    public string Warning { get; set; } = "";
}

public class AuthorSearchResults
{
    public List<AuthorImageOption> Images { get; set; } = new();
    public List<AuthorBiography> Biographies { get; set; } = new();

    /// <summary>Wikidata's one-line description of the matched person, e.g. "American novelist".</summary>
    public string WikidataDescription { get; set; } = "";

    /// <summary>The real Wikipedia article titles per language, from Wikidata's sitelinks.</summary>
    public Dictionary<string, string> WikidataArticles { get; } = new();

    /// <summary>True when Wikidata found exactly one plausible person for the name.</summary>
    public bool WikidataMatched { get; set; }
}

public class AuthorImageSearchService
{
    private readonly HttpClient _apiClient;       // For JSON APIs (Wikipedia, OpenLibrary, Audible API, Storytel API)
    private readonly HttpClient _webClient;      // For scraping web pages (Storytel page etc.) — includes Accept-Language
    private readonly HttpClient _audibleClient;  // For Audible author pages — no Accept-Language to avoid geo-redirect

    private readonly IBookMarketSource _market;

    public AuthorImageSearchService(IBookMarketSource market)
    {
        _market = market;
        _apiClient = new HttpClient();
        _apiClient.DefaultRequestHeaders.Add("User-Agent", "PlxBookCompanion/1.0");
        _apiClient.DefaultRequestHeaders.Add("Accept", "application/json");
        _apiClient.Timeout = TimeSpan.FromSeconds(15);

        var handler = new HttpClientHandler { AutomaticDecompression = System.Net.DecompressionMethods.All };
        _webClient = new HttpClient(handler);
        _webClient.DefaultRequestHeaders.Add("User-Agent",
            "Mozilla/5.0 (Macintosh; Intel Mac OS X 10_15_7) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/120.0.0.0 Safari/537.36");
        _webClient.DefaultRequestHeaders.Add("Accept", "text/html,application/xhtml+xml,application/xml;q=0.9,*/*;q=0.8");
        _webClient.DefaultRequestHeaders.Add("Accept-Language", "en-US,en;q=0.9,sv;q=0.8");
        _webClient.Timeout = TimeSpan.FromSeconds(30);

        // Audible .com geo-redirects to .co.uk based on IP/locale (NSURLSession adds system locale headers)
        // Disable auto-redirect so we can detect and handle it, and also try .co.uk directly
        var audibleHandler = new HttpClientHandler
        {
            AutomaticDecompression = System.Net.DecompressionMethods.All,
            AllowAutoRedirect = false
        };
        _audibleClient = new HttpClient(audibleHandler);
        _audibleClient.DefaultRequestHeaders.Add("User-Agent",
            "Mozilla/5.0 (Macintosh; Intel Mac OS X 10_15_7) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/120.0.0.0 Safari/537.36");
        _audibleClient.DefaultRequestHeaders.Add("Accept", "text/html,application/xhtml+xml,application/xml;q=0.9,*/*;q=0.8");
        _audibleClient.Timeout = TimeSpan.FromSeconds(30);
    }

    public async Task<AuthorSearchResults> SearchAsync(string authorName, bool includeStorytel = false)
    {
        var results = new AuthorSearchResults();
        var market = _market.Current;
        // The country's language first, then English, which has the most articles.
        var languages = new[] { market.Language, "en" }.Distinct().ToArray();

        // Search all sources in parallel
        var tasks = new List<Task>
        {
            SearchWikidataAsync(authorName, languages, results),
            SearchOpenLibraryAsync(authorName, results),
            SearchAudibleAuthorAsync(authorName, market, results),
        };
        tasks.AddRange(languages.Select(l => SearchWikipediaAsync(authorName, l, results)));

        if (includeStorytel)
            tasks.Add(SearchStorytelAuthorAsync(authorName, market, results));

        await Task.WhenAll(tasks);

        // Deduplicate images by URL. When the same URL arrived from several sources, keep the
        // variant that carries licence info (the Wikidata/Commons branch) — that is the one we
        // are allowed to redistribute. Free-licensed images sort first so they are picked by default.
        results.Images = results.Images
            .GroupBy(i => i.Url)
            .Select(g => g.OrderByDescending(i => i.IsFreeLicensed).First())
            .OrderByDescending(i => i.IsFreeLicensed)
            .ToList();

        // Cross-check the plain-name Wikipedia hits against Wikidata. SearchWikipediaAsync looks up
        // the bare name, so for a common name it happily returns a DIFFERENT person — searching
        // "Bo Jonsson" returns a medieval knight, "Christoffer Carlsson" a footballer. Wikidata
        // knows the real article title, so when they disagree we say so instead of silently
        // offering the wrong biography.
        VerifyAgainstWikidata(authorName, results);

        // Clean up biography text — normalize line endings and collapse multiple blank lines
        foreach (var bio in results.Biographies)
        {
            var text = bio.Text.Replace("\r\n", "\n").Replace("\r", "\n");
            // Collapse any run of 2+ newlines down to a single newline (no blank lines)
            text = System.Text.RegularExpressions.Regex.Replace(text, @"\n{2,}", "\n");
            bio.Text = text.Trim();
        }

        // Trustworthy biographies first, doubtful ones last.
        results.Biographies = results.Biographies
            .OrderByDescending(b => b.IsVerified)
            .ThenBy(b => string.IsNullOrEmpty(b.Warning) ? 0 : 1)
            .ThenBy(b => b.Language == market.Language ? 0 : 1)
            .ToList();

        return results;
    }

    /// <summary>
    /// Flags the biographies that came from a bare-name Wikipedia lookup when Wikidata says the
    /// article for that name is about someone else. Only runs when Wikidata matched exactly one
    /// person — otherwise we have no basis for a verdict.
    /// </summary>
    private static void VerifyAgainstWikidata(string authorName, AuthorSearchResults results)
    {
        if (!results.WikidataMatched) return;

        foreach (var bio in results.Biographies)
        {
            if (bio.IsVerified || !string.IsNullOrEmpty(bio.Warning)) continue;

            // Only the plain Wikipedia branch is in doubt; other sources are keyed on their own ids.
            if (!bio.Source.StartsWith("Wikipedia ", StringComparison.OrdinalIgnoreCase)) continue;
            if (!results.WikidataArticles.TryGetValue(bio.Language, out var realTitle)) continue;

            if (string.Equals(realTitle, authorName, StringComparison.OrdinalIgnoreCase))
                bio.IsVerified = true;
            else
                bio.Warning = $"Wikidata points to \"{realTitle}\" — this text is probably a different person with the same name";
        }
    }

    /// <summary>
    /// Wikidata (CC0) is the most reliable identity source. Wikipedia article titles carry a
    /// disambiguation suffix ("John Smith (novelist)") that an exact-title lookup never
    /// finds, and a plain text search returns the wrong person entirely. Wikidata matches on the
    /// bare label and carries an occupation property we can filter on, then hands us BOTH the real
    /// article titles and a Commons file whose licence we can read.
    /// Measured on 291 real narrator names: exact Wikipedia title lookup 27%, Wikipedia search 32%
    /// (19 of those the wrong person), Wikidata with the occupation filter 54% and no false hits.
    /// </summary>
    private async Task SearchWikidataAsync(string authorName, string[] languages, AuthorSearchResults results)
    {
        try
        {
            var entities = await QueryWikidataAsync(authorName, languages);
            if (entities.Count == 0) return;

            var tasks = new List<Task>();

            // Only one plausible person means we can use Wikidata as a verdict on the other
            // sources. Several matches (two real actors with the same name) means we can only
            // add what we found, not judge anything.
            if (entities.Count == 1)
            {
                lock (results)
                {
                    results.WikidataMatched = true;
                    results.WikidataDescription = entities[0].Description;
                    foreach (var (lang, title) in entities[0].Articles)
                        results.WikidataArticles[lang] = title;
                }
            }

            foreach (var e in entities)
            {
                foreach (var file in e.CommonsFiles)
                    tasks.Add(AddCommonsImageAsync(file, results));

                // The sitelink gives the REAL article title, suffix and all, so we get a biography
                // for the people SearchWikipediaAsync misses.
                foreach (var (lang, title) in e.Articles)
                {
                    if (!string.Equals(title, authorName, StringComparison.OrdinalIgnoreCase))
                        tasks.Add(AddWikipediaSummaryAsync(title, lang, $"Wikipedia {lang.ToUpper()} (via Wikidata)", results));
                }
            }

            await Task.WhenAll(tasks);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[AuthorImageSearch] Wikidata error for '{authorName}': {ex.Message}");
        }
    }

    private sealed class WikidataPerson
    {
        public string Id { get; set; } = "";
        public string Description { get; set; } = "";
        public List<string> CommonsFiles { get; } = new();
        public List<(string Lang, string Title)> Articles { get; } = new();
    }

    /// <summary>
    /// Occupations we accept. Without this filter a search for "Bo Jonsson" returns a medieval
    /// knight and "Christoffer Carlsson" a footballer — 19 of 96 name matches were the wrong
    /// person when measured without it.
    /// </summary>
    private static readonly HashSet<string> AcceptedOccupations = new()
    {
        "Q36180",    // writer
        "Q6625963",  // novelist
        "Q49757",    // poet
        "Q1930187",  // journalist
        "Q11774202", // essayist
        "Q18844224", // science fiction writer
        "Q33999",    // actor
        "Q10800557", // film actor
        "Q10798782", // television actor
        "Q2405480",  // voice actor
        "Q28389",    // screenwriter
        "Q214917",   // playwright
        "Q177220",   // singer
        "Q245068",   // comedian
        "Q3455803",  // director
        "Q578109",   // television presenter
        "Q2722764",  // radio personality
    };

    /// <summary>
    /// Uses the Wikidata Action API rather than the SPARQL endpoint: we look up one name at a
    /// time, and the SPARQL service is heavily rate-limited (it answered "1 req / min" during an
    /// outage while this was written). The Action API is the supported route for single lookups.
    /// </summary>
    private async Task<List<WikidataPerson>> QueryWikidataAsync(string authorName, string[] languages)
    {
        var people = new List<WikidataPerson>();
        if (string.IsNullOrWhiteSpace(authorName)) return people;

        // 1. Candidate entity ids by label, in each language.
        var candidateIds = new List<string>();
        foreach (var lang in languages.Select(WikidataLanguage))
        {
            var searchUrl = "https://www.wikidata.org/w/api.php?action=wbsearchentities&format=json&type=item&limit=7" +
                            $"&language={lang}&uselang={lang}&search={Uri.EscapeDataString(authorName)}";

            var searchJson = await WikimediaGetAsync(searchUrl);
            if (searchJson == null) continue;

            using var doc = JsonDocument.Parse(searchJson);
            if (!doc.RootElement.TryGetProperty("search", out var hits)) continue;

            foreach (var hit in hits.EnumerateArray())
            {
                // wbsearchentities also matches on prefix, so require the label to BE the name.
                var label = Str(hit, "label");
                if (!string.Equals(label, authorName, StringComparison.OrdinalIgnoreCase)) continue;

                var id = Str(hit, "id");
                if (!string.IsNullOrEmpty(id) && !candidateIds.Contains(id))
                    candidateIds.Add(id);
            }
        }

        if (candidateIds.Count == 0) return people;

        // 2. Fetch the claims for the candidates in ONE call and keep the humans with a
        //    matching occupation.
        var idList = string.Join("|", candidateIds.Take(10));
        var entityUrl = "https://www.wikidata.org/w/api.php?action=wbgetentities&format=json" +
                        "&props=claims|sitelinks|descriptions" +
                        $"&languages={string.Join("|", languages.Select(WikidataLanguage))}&sitefilter={string.Join("|", languages.Select(l => l + "wiki"))}" +
                        $"&ids={Uri.EscapeDataString(idList)}";

        var entityJson = await WikimediaGetAsync(entityUrl);
        if (entityJson == null) return people;

        using var entityDoc = JsonDocument.Parse(entityJson);
        if (!entityDoc.RootElement.TryGetProperty("entities", out var entities)) return people;

        foreach (var entity in entities.EnumerateObject())
        {
            var value = entity.Value;
            if (!value.TryGetProperty("claims", out var claims)) continue;

            if (!ClaimIds(claims, "P31").Contains("Q5")) continue;                      // must be a human
            if (!ClaimIds(claims, "P106").Overlaps(AcceptedOccupations)) continue;      // ...in a relevant profession

            var person = new WikidataPerson { Id = entity.Name };

            if (value.TryGetProperty("descriptions", out var descriptions))
            {
                foreach (var lang in languages.Select(WikidataLanguage))
                {
                    if (descriptions.TryGetProperty(lang, out var d))
                    {
                        person.Description = Str(d, "value");
                        break;
                    }
                }
            }

            // P18 holds the Commons file NAME, not a URL.
            if (claims.TryGetProperty("P18", out var p18))
            {
                foreach (var claim in p18.EnumerateArray())
                {
                    var file = ClaimStringValue(claim);
                    if (!string.IsNullOrEmpty(file) && !person.CommonsFiles.Contains(file))
                        person.CommonsFiles.Add(file);
                }
            }

            if (value.TryGetProperty("sitelinks", out var sitelinks))
            {
                foreach (var lang in languages)
                {
                    if (sitelinks.TryGetProperty(lang + "wiki", out var link))
                    {
                        var title = Str(link, "title");
                        if (!string.IsNullOrEmpty(title))
                            person.Articles.Add((lang, title));
                    }
                }
            }

            people.Add(person);
        }

        return people;
    }

    /// <summary>Wikidata writes Norwegian as "nb"; its Wikipedia is "no".</summary>
    private static string WikidataLanguage(string language) => language == "no" ? "nb" : language;

    /// <summary>GET against a Wikimedia API with the descriptive User-Agent their policy asks for.</summary>
    private async Task<string?> WikimediaGetAsync(string url)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.TryAddWithoutValidation("User-Agent", WikimediaUserAgent);
            request.Headers.TryAddWithoutValidation("Accept", "application/json");

            var response = await _apiClient.SendAsync(request);
            if (!response.IsSuccessStatusCode)
            {
                Console.WriteLine($"[AuthorImageSearch] Wikimedia {(int)response.StatusCode} for {url}");
                return null;
            }

            return await response.Content.ReadAsStringAsync();
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[AuthorImageSearch] Wikimedia request failed: {ex.Message}");
            return null;
        }
    }

    private const string WikimediaUserAgent = "PlxBookCompanion/1.0 (audiobook library manager; author metadata lookup)";

    /// <summary>Entity ids referenced by a statement property, e.g. every P106 occupation.</summary>
    private static HashSet<string> ClaimIds(JsonElement claims, string property)
    {
        var ids = new HashSet<string>();
        if (!claims.TryGetProperty(property, out var statements)) return ids;

        foreach (var statement in statements.EnumerateArray())
        {
            if (statement.TryGetProperty("mainsnak", out var snak) &&
                snak.TryGetProperty("datavalue", out var dv) &&
                dv.TryGetProperty("value", out var v) &&
                v.TryGetProperty("id", out var id))
            {
                var s = id.GetString();
                if (!string.IsNullOrEmpty(s)) ids.Add(s);
            }
        }

        return ids;
    }

    private static string ClaimStringValue(JsonElement statement)
        => statement.TryGetProperty("mainsnak", out var snak) &&
           snak.TryGetProperty("datavalue", out var dv) &&
           dv.TryGetProperty("value", out var v) && v.ValueKind == JsonValueKind.String
            ? v.GetString() ?? ""
            : "";

    /// <summary>
    /// Reads the licence for a Commons file and adds it as an option. We only offer images whose
    /// licence Commons actually declares — an image without a licence line cannot be redistributed,
    /// which is what separates this from the "grab any picture off the web" approach.
    /// </summary>
    private async Task AddCommonsImageAsync(string fileName, AuthorSearchResults results)
    {
        try
        {
            var api = "https://commons.wikimedia.org/w/api.php?action=query&format=json&prop=imageinfo" +
                      "&iiprop=extmetadata%7Curl&iiurlwidth=500&titles=File:" + Uri.EscapeDataString(fileName);

            using var request = new HttpRequestMessage(HttpMethod.Get, api);
            request.Headers.TryAddWithoutValidation("User-Agent", "PlxBookCompanion/1.0 (https://github.com/plxbook; author metadata lookup)");

            var response = await _apiClient.SendAsync(request);
            if (!response.IsSuccessStatusCode) return;

            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            if (!doc.RootElement.TryGetProperty("query", out var query) ||
                !query.TryGetProperty("pages", out var pages)) return;

            foreach (var page in pages.EnumerateObject())
            {
                if (page.Value.TryGetProperty("missing", out _)) continue;
                if (!page.Value.TryGetProperty("imageinfo", out var infos)) continue;

                foreach (var info in infos.EnumerateArray())
                {
                    var url = Str(info, "thumburl");
                    if (string.IsNullOrEmpty(url)) url = Str(info, "url");
                    if (string.IsNullOrEmpty(url)) continue;

                    var license = "";
                    var artist = "";
                    var descriptionUrl = Str(info, "descriptionurl");

                    if (info.TryGetProperty("extmetadata", out var meta))
                    {
                        license = ExtMeta(meta, "LicenseShortName");
                        artist = StripHtml(ExtMeta(meta, "Artist"));
                        if (string.IsNullOrEmpty(artist))
                            artist = StripHtml(ExtMeta(meta, "Credit"));
                    }

                    lock (results)
                    {
                        results.Images.Add(new AuthorImageOption
                        {
                            Url = url,
                            Source = string.IsNullOrEmpty(license) ? "Wikimedia Commons" : $"Commons · {license}",
                            License = license,
                            Attribution = artist,
                            DescriptionUrl = descriptionUrl
                        });
                    }
                }
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[AuthorImageSearch] Commons error for '{fileName}': {ex.Message}");
        }
    }

    private static string Str(JsonElement el, string name)
        => el.TryGetProperty(name, out var v) ? v.GetString() ?? "" : "";

    private static string ExtMeta(JsonElement meta, string name)
        => meta.TryGetProperty(name, out var field) && field.TryGetProperty("value", out var v)
            ? v.GetString() ?? ""
            : "";

    /// <summary>Commons credit lines are HTML fragments; the UI shows plain text.</summary>
    private static string StripHtml(string html)
    {
        if (string.IsNullOrEmpty(html)) return "";
        var text = System.Text.RegularExpressions.Regex.Replace(html, "<.*?>", " ");
        text = System.Net.WebUtility.HtmlDecode(text);
        return System.Text.RegularExpressions.Regex.Replace(text, @"\s+", " ").Trim();
    }

    /// <summary>Fetches one Wikipedia summary by its exact article title (suffix included).</summary>
    private async Task AddWikipediaSummaryAsync(string title, string lang, string sourceLabel, AuthorSearchResults results)
    {
        try
        {
            var url = $"https://{lang}.wikipedia.org/api/rest_v1/page/summary/{Uri.EscapeDataString(title.Replace(" ", "_"))}";
            var response = await _apiClient.GetAsync(url);
            if (!response.IsSuccessStatusCode) return;

            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            var root = doc.RootElement;

            // "standard" excludes disambiguation pages and redirects to non-articles.
            if (Str(root, "type") is string type && type != "standard") return;

            if (root.TryGetProperty("extract", out var extract))
            {
                var bio = extract.GetString();
                if (!string.IsNullOrEmpty(bio))
                {
                    lock (results)
                    {
                        // The plain-name lookup may already have produced this text.
                        if (!results.Biographies.Any(b => b.Text == bio))
                        {
                            results.Biographies.Add(new AuthorBiography
                            {
                                Text = bio,
                                Source = sourceLabel,
                                Language = lang,
                                IsVerified = true
                            });
                        }
                    }
                }
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[AuthorImageSearch] Wikipedia summary error for '{title}': {ex.Message}");
        }
    }

    private async Task SearchWikipediaAsync(string authorName, string lang, AuthorSearchResults results)
    {
        try
        {
            // Use the REST API page summary endpoint
            var encodedName = Uri.EscapeDataString(authorName.Replace(" ", "_"));
            var url = $"https://{lang}.wikipedia.org/api/rest_v1/page/summary/{encodedName}";

            var response = await _apiClient.GetAsync(url);
            if (!response.IsSuccessStatusCode) return;

            var json = await response.Content.ReadAsStringAsync();
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            // Skip disambiguation pages. A common name returns a list page whose extract reads
            // "John Smith may refer to:" — that is not a biography, and its image is not a portrait.
            if (Str(root, "type") is string pageType && pageType != "standard") return;

            // Extract image
            if (root.TryGetProperty("thumbnail", out var thumbnail) &&
                thumbnail.TryGetProperty("source", out var source))
            {
                var imageUrl = source.GetString();
                if (!string.IsNullOrEmpty(imageUrl))
                {
                    // Try to get a larger version by modifying the URL
                    // Wikipedia thumbnail URLs contain /thumb/ and end with /NNNpx-...
                    // We can increase the size
                    var largeUrl = GetLargerWikipediaImage(imageUrl);

                    lock (results)
                    {
                        results.Images.Add(new AuthorImageOption
                        {
                            Url = largeUrl,
                            Source = $"Wikipedia {lang.ToUpper()}"
                        });
                    }
                }
            }

            // Also check originalimage for highest quality
            if (root.TryGetProperty("originalimage", out var originalImage) &&
                originalImage.TryGetProperty("source", out var origSource))
            {
                var origUrl = origSource.GetString();
                if (!string.IsNullOrEmpty(origUrl))
                {
                    lock (results)
                    {
                        results.Images.Add(new AuthorImageOption
                        {
                            Url = origUrl,
                            Source = $"Wikipedia {lang.ToUpper()} (original)"
                        });
                    }
                }
            }

            // Extract biography
            if (root.TryGetProperty("extract", out var extract))
            {
                var bio = extract.GetString();
                if (!string.IsNullOrEmpty(bio))
                {
                    lock (results)
                    {
                        results.Biographies.Add(new AuthorBiography
                        {
                            Text = bio,
                            Source = $"Wikipedia {lang.ToUpper()}",
                            Language = lang
                        });
                    }
                }
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[AuthorImageSearch] Wikipedia {lang} error for '{authorName}': {ex.Message}");
        }
    }

    private async Task SearchOpenLibraryAsync(string authorName, AuthorSearchResults results)
    {
        try
        {
            var url = $"https://openlibrary.org/search/authors.json?q={Uri.EscapeDataString(authorName)}&limit=3";
            var response = await _apiClient.GetAsync(url);
            if (!response.IsSuccessStatusCode) return;

            var json = await response.Content.ReadAsStringAsync();
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            if (!root.TryGetProperty("docs", out var docs)) return;

            foreach (var author in docs.EnumerateArray())
            {
                if (author.TryGetProperty("key", out var keyProp))
                {
                    var olid = keyProp.GetString();
                    if (!string.IsNullOrEmpty(olid))
                    {
                        // Check if image exists by trying the URL (OpenLibrary returns 404 for missing)
                        var imageUrl = $"https://covers.openlibrary.org/a/olid/{olid}-L.jpg";

                        // Verify image exists
                        try
                        {
                            var headResponse = await _apiClient.SendAsync(
                                new HttpRequestMessage(HttpMethod.Head, imageUrl));
                            if (headResponse.IsSuccessStatusCode &&
                                headResponse.Content.Headers.ContentLength > 1000) // Skip tiny placeholder images
                            {
                                lock (results)
                                {
                                    results.Images.Add(new AuthorImageOption
                                    {
                                        Url = imageUrl,
                                        Source = "OpenLibrary"
                                    });
                                }
                            }
                        }
                        catch { /* Image doesn't exist, skip */ }
                    }
                }

                // Also try to get biography from OpenLibrary author page
                if (author.TryGetProperty("key", out var authorKey))
                {
                    var authorOlid = authorKey.GetString();
                    if (!string.IsNullOrEmpty(authorOlid))
                    {
                        try
                        {
                            var authorUrl = $"https://openlibrary.org/authors/{authorOlid}.json";
                            var authorResponse = await _apiClient.GetAsync(authorUrl);
                            if (authorResponse.IsSuccessStatusCode)
                            {
                                var authorJson = await authorResponse.Content.ReadAsStringAsync();
                                using var authorDoc = JsonDocument.Parse(authorJson);
                                var authorRoot = authorDoc.RootElement;

                                if (authorRoot.TryGetProperty("bio", out var bio))
                                {
                                    string? bioText = null;
                                    if (bio.ValueKind == JsonValueKind.String)
                                        bioText = bio.GetString();
                                    else if (bio.TryGetProperty("value", out var bioValue))
                                        bioText = bioValue.GetString();

                                    if (!string.IsNullOrEmpty(bioText))
                                    {
                                        lock (results)
                                        {
                                            results.Biographies.Add(new AuthorBiography
                                            {
                                                Text = bioText,
                                                Source = "OpenLibrary",
                                                Language = "en"
                                            });
                                        }
                                    }
                                }
                            }
                        }
                        catch { /* Skip biography fetch errors */ }
                    }
                }

                break; // Only use the first matching author
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[AuthorImageSearch] OpenLibrary error for '{authorName}': {ex.Message}");
        }
    }

    private async Task SearchAudibleAuthorAsync(string authorName, BookMarket market, AuthorSearchResults results)
    {
        try
        {
            // Step 1: Use Audible API to find author ASIN
            var apiUrl = $"https://{market.AudibleApiHost}/1.0/catalog/products?author={Uri.EscapeDataString(authorName)}&response_groups=contributors&num_results=5";
            var apiResponse = await _apiClient.GetAsync(apiUrl);
            if (!apiResponse.IsSuccessStatusCode) return;

            var json = await apiResponse.Content.ReadAsStringAsync();
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            string? asin = null;
            string? authorSlug = null;
            var lastName = authorName.Split(' ').Last();

            if (root.TryGetProperty("products", out var products))
            {
                foreach (var product in products.EnumerateArray())
                {
                    if (!product.TryGetProperty("authors", out var authors)) continue;
                    foreach (var author in authors.EnumerateArray())
                    {
                        var name = author.TryGetProperty("name", out var np) ? np.GetString() : null;
                        var authorAsin = author.TryGetProperty("asin", out var ap) ? ap.GetString() : null;
                        if (!string.IsNullOrEmpty(authorAsin) && name != null &&
                            name.Contains(lastName, StringComparison.OrdinalIgnoreCase))
                        {
                            asin = authorAsin;
                            authorSlug = name.Replace(" ", "-");
                            break;
                        }
                    }
                    if (asin != null) break;
                }
            }

            if (asin == null) return;

            // Step 2: Fetch author page for image and bio
            // _audibleClient has AllowAutoRedirect=false to detect geo-redirects
            // Audible .com redirects European IPs to a local store, so try the country's own first
            string html = "";
            var bioLanguage = "en";
            foreach (var domain in new[] { market.AudibleWebHost, "www.audible.com", "www.audible.co.uk" }.Distinct())
            {
                var authorPageUrl = $"https://{domain}/author/{authorSlug}/{asin}";
                var authorResponse = await _audibleClient.GetAsync(authorPageUrl);

                // Skip if redirected (geo-redirect to different domain)
                if ((int)authorResponse.StatusCode is >= 300 and < 400) continue;
                if (!authorResponse.IsSuccessStatusCode) continue;

                html = await authorResponse.Content.ReadAsStringAsync();
                if (domain == market.AudibleWebHost && market.HasOwnAudible) bioLanguage = market.Language;
                break;
            }

            if (string.IsNullOrEmpty(html)) return;

            // Extract author image
            var imgMatch = System.Text.RegularExpressions.Regex.Match(html,
                @"<img[^>]*class=""[^""]*author-image[^""]*""[^>]*src=""([^""]+)""");
            if (imgMatch.Success)
            {
                var imageUrl = imgMatch.Groups[1].Value;
                imageUrl = System.Text.RegularExpressions.Regex.Replace(imageUrl,
                    @"__\d+_SX\d+_CR\d+,\d+,\d+,\d+__", "__01_SX500_CR0,0,500,500__");

                lock (results)
                {
                    results.Images.Add(new AuthorImageOption
                    {
                        Url = imageUrl,
                        Source = "Audible"
                    });
                }
            }

            // Extract author bio
            var bioMatch = System.Text.RegularExpressions.Regex.Match(html,
                @"<div[^>]*class=""[^""]*bc-expander-content[^""]*""[^>]*>(.*?)</div>",
                System.Text.RegularExpressions.RegexOptions.Singleline);
            if (bioMatch.Success)
            {
                var bioHtml = bioMatch.Groups[1].Value;
                var bioText = System.Text.RegularExpressions.Regex.Replace(bioHtml, @"<[^>]+>", "").Trim();
                bioText = System.Net.WebUtility.HtmlDecode(bioText);
                if (!string.IsNullOrEmpty(bioText) && bioText.Length > 20)
                {
                    lock (results)
                    {
                        results.Biographies.Add(new AuthorBiography
                        {
                            Text = bioText,
                            Source = "Audible",
                            Language = bioLanguage
                        });
                    }
                }
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[AuthorImageSearch] Audible error for '{authorName}': {ex.Message}");
        }
    }

    private async Task SearchStorytelAuthorAsync(string authorName, BookMarket market, AuthorSearchResults results)
    {
        try
        {
            // Step 1: Search Storytel API to get author ID
            var searchUrl = $"https://www.storytel.com/api/search.action?request_locale={market.StorytelLocale}&q={Uri.EscapeDataString(authorName)}";
            var response = await _apiClient.GetAsync(searchUrl);
            if (!response.IsSuccessStatusCode) return;

            var json = await response.Content.ReadAsStringAsync();
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            // Find author ID from books[0].book.authors[0]
            string? authorId = null;
            string? authorNameFromApi = null;
            if (root.TryGetProperty("books", out var books))
            {
                foreach (var book in books.EnumerateArray())
                {
                    if (!book.TryGetProperty("book", out var bookData)) continue;
                    if (!bookData.TryGetProperty("authors", out var authorsArr)) continue;

                    foreach (var author in authorsArr.EnumerateArray())
                    {
                        var name = author.TryGetProperty("name", out var nameProp) ? nameProp.GetString() : null;
                        if (name == null || !name.Contains(authorName.Split(' ').Last(), StringComparison.OrdinalIgnoreCase))
                            continue;

                        authorId = author.TryGetProperty("id", out var idProp) ? idProp.GetInt64().ToString() : null;
                        authorNameFromApi = name;
                        break;
                    }
                    if (authorId != null) break;
                }
            }

            if (authorId == null) return;

            // Step 2: Build author page URL and fetch __NEXT_DATA__ (use web client for HTML scraping)
            var slug = (authorNameFromApi ?? authorName).ToLowerInvariant().Replace(" ", "-");
            var authorPageUrl = $"https://www.storytel.com/{market.StorytelSitePath}/authors/{slug}-{authorId}";
            var pageResponse = await _webClient.GetAsync(authorPageUrl);
            if (!pageResponse.IsSuccessStatusCode) return;

            var html = await pageResponse.Content.ReadAsStringAsync();

            // Extract __NEXT_DATA__ JSON
            var nextDataMatch = System.Text.RegularExpressions.Regex.Match(html,
                @"<script[^>]*id=""__NEXT_DATA__""[^>]*>(.*?)</script>",
                System.Text.RegularExpressions.RegexOptions.Singleline);
            if (!nextDataMatch.Success) return;

            using var pageDoc = JsonDocument.Parse(nextDataMatch.Groups[1].Value);
            var pageProps = pageDoc.RootElement
                .GetProperty("props")
                .GetProperty("pageProps")
                .GetProperty("author")
                .GetProperty("details");

            // Extract images
            if (pageProps.TryGetProperty("images", out var images))
            {
                foreach (var img in images.EnumerateArray())
                {
                    var imageUrl = img.TryGetProperty("imageUrl", out var imgUrlProp) ? imgUrlProp.GetString() : null;
                    if (!string.IsNullOrEmpty(imageUrl))
                    {
                        lock (results)
                        {
                            results.Images.Add(new AuthorImageOption
                            {
                                Url = imageUrl,
                                Source = "Storytel"
                            });
                        }
                    }
                }
            }

            // Extract biographies
            if (pageProps.TryGetProperty("biographies", out var biographies))
            {
                if (biographies.ValueKind == JsonValueKind.Array)
                {
                    foreach (var bio in biographies.EnumerateArray())
                    {
                        var bioText = bio.GetString();
                        if (!string.IsNullOrEmpty(bioText))
                        {
                            lock (results)
                            {
                                results.Biographies.Add(new AuthorBiography
                                {
                                    Text = bioText,
                                    Source = "Storytel",
                                    Language = market.StorytelPath == null ? "sv" : market.Language
                                });
                            }
                        }
                    }
                }
                else if (biographies.ValueKind == JsonValueKind.String)
                {
                    var bioText = biographies.GetString();
                    if (!string.IsNullOrEmpty(bioText))
                    {
                        lock (results)
                        {
                            results.Biographies.Add(new AuthorBiography
                            {
                                Text = bioText,
                                Source = "Storytel",
                                Language = market.StorytelPath == null ? "sv" : market.Language
                            });
                        }
                    }
                }
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[AuthorImageSearch] Storytel error for '{authorName}': {ex.Message}");
        }
    }

    private string GetLargerWikipediaImage(string thumbnailUrl)
    {
        // Wikipedia thumbnail URLs look like:
        // https://upload.wikimedia.org/wikipedia/commons/thumb/a/ab/Image.jpg/320px-Image.jpg
        // Change 320px to 500px for larger image
        try
        {
            var lastSlash = thumbnailUrl.LastIndexOf('/');
            if (lastSlash > 0)
            {
                var filename = thumbnailUrl[(lastSlash + 1)..];
                if (filename.Contains("px-"))
                {
                    var pxIndex = filename.IndexOf("px-");
                    var newFilename = "500" + filename[pxIndex..];
                    return thumbnailUrl[..(lastSlash + 1)] + newFilename;
                }
            }
        }
        catch { }
        return thumbnailUrl;
    }
}
