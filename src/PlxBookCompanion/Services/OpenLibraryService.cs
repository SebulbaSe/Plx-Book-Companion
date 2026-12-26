using Newtonsoft.Json.Linq;
using PlxBookCompanion.Helpers;

namespace PlxBookCompanion.Services;

/// <summary>
/// Service for fetching book metadata from Open Library API
/// </summary>
public class OpenLibraryService
{
    private readonly HttpClient _httpClient;
    private const string SearchUrl = "https://openlibrary.org/search.json";

    public OpenLibraryService()
    {
        _httpClient = new HttpClient();
        // HttpClient defaults to a 100 second timeout, which reads as a frozen UI when a
        // catalogue is slow. Metadata lookups are optional enrichment - fail fast instead.
        _httpClient.Timeout = TimeSpan.FromSeconds(15);
        _httpClient.DefaultRequestHeaders.Add("User-Agent", "PlxBookCompanion/1.0 (audiobook metadata tool)");
    }

    /// <summary>
    /// Last debug message from search
    /// </summary>
    public string? LastDebugMessage { get; private set; }

    /// <summary>
    /// Search for a book and get the original publication year
    /// </summary>
    /// <param name="title">Book title</param>
    /// <param name="author">Author name (optional but recommended)</param>
    /// <returns>Original publication year, or null if not found</returns>
    public async Task<OpenLibraryResult?> SearchAsync(string title, string? author = null)
    {
        LastDebugMessage = null;

        try
        {
            // Edition qualifiers ("[Dramatized Adaptation]", "(Unabridged)") are stripped before
            // both the query and the title comparison below - Open Library has no such titles.
            title = TitleCleaner.StripEditionQualifiers(title);

            // Clean up title - remove series suffixes like "- Mistborn 01", " (Book 1)", etc.
            var cleanTitle = CleanTitle(title);

            // Build query with title and optionally author as separate parameters
            // Using author= parameter separately (not in q=) avoids returning books ABOUT the book
            var query = $"title={Uri.EscapeDataString(cleanTitle)}&limit=10&fields=title,author_name,first_publish_year,publisher,subject";

            // Add author's last name to narrow search (helps with common titles)
            if (!string.IsNullOrWhiteSpace(author))
            {
                var authorParts = author.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                var authorLastName = authorParts.Length > 0 ? authorParts[^1] : null;
                if (!string.IsNullOrEmpty(authorLastName))
                {
                    query += $"&author={Uri.EscapeDataString(authorLastName)}";
                }
            }

            var url = $"{SearchUrl}?{query}";
            LastDebugMessage = $"URL: {url}";

            var json = await _httpClient.GetStringAsync(url);
            var response = JObject.Parse(json);

            var numFound = response["numFound"]?.Value<int>() ?? 0;
            LastDebugMessage = $"Found {numFound} results";

            if (numFound == 0)
                return null;

            var docs = response["docs"] as JArray;
            if (docs == null || docs.Count == 0)
                return null;

            // Try to find the best match using scoring
            // Normalize apostrophes and quotes for comparison
            var titleLower = NormalizeForComparison(title);
            var authorLower = author != null ? NormalizeForComparison(author) : null;

            // Extract author's last name for matching (reuse for scoring)
            var authorPartsForScoring = authorLower?.Split(' ', StringSplitOptions.RemoveEmptyEntries) ?? Array.Empty<string>();
            var authorLastNameForScoring = authorPartsForScoring.Length > 0 ? authorPartsForScoring[^1] : null;

            var scoredResults = new List<(JObject doc, int score)>();

            foreach (var doc in docs.Cast<JObject>())
            {
                var docTitle = NormalizeForComparison(doc["title"]?.ToString() ?? "");
                var docAuthors = doc["author_name"] as JArray;
                var score = 0;

                // Title scoring on significant words, so "vs." vs "vs" or a dropped "the" does
                // not reject the right record; plain substring overlap still counts for a little.
                var titleScore = TitleCleaner.MatchScore(title, doc["title"]?.ToString());
                if (titleScore > 0)
                    score += titleScore;
                else if (docTitle.Contains(titleLower) || titleLower.Contains(docTitle))
                    score += 20;
                else
                    continue; // Skip if no title match at all

                // Author scoring - must match in author_name field (not title)
                if (!string.IsNullOrEmpty(authorLower) && docAuthors != null)
                {
                    var hasAuthorMatch = false;
                    foreach (var docAuthor in docAuthors)
                    {
                        // Must go through the same folding as authorLower, or accented names
                        // compare unequal against Open Library's inconsistent spellings.
                        var docAuthorStr = NormalizeForComparison(docAuthor.ToString());

                        // Full name match = best
                        if (docAuthorStr.Contains(authorLower) || authorLower.Contains(docAuthorStr))
                        {
                            score += 100;
                            hasAuthorMatch = true;
                            break;
                        }
                        // Last name match = good
                        else if (authorLastNameForScoring != null && docAuthorStr.Contains(authorLastNameForScoring))
                        {
                            score += 50;
                            hasAuthorMatch = true;
                            break;
                        }
                    }

                    // If author was provided but no match in author_name, heavily penalize
                    if (!hasAuthorMatch)
                        score -= 80;
                }

                scoredResults.Add((doc, score));
            }

            // Sort by score descending, then by oldest publication year (prefer original editions)
            var bestMatch = scoredResults
                .OrderByDescending(x => x.score)
                .ThenBy(x => x.doc["first_publish_year"]?.Value<int>() ?? 9999)
                .FirstOrDefault()
                .doc;

            if (bestMatch == null)
                return null;

            var result = new OpenLibraryResult
            {
                Title = bestMatch["title"]?.ToString(),
                FirstPublishYear = bestMatch["first_publish_year"]?.Value<int>(),
                Authors = (bestMatch["author_name"] as JArray)?
                    .Select(a => a.ToString())
                    .ToList() ?? new List<string>(),
                Publishers = (bestMatch["publisher"] as JArray)?
                    .Select(p => p.ToString())
                    .Take(3)
                    .ToList() ?? new List<string>(),
                Subjects = (bestMatch["subject"] as JArray)?
                    .Select(s => s.ToString())
                    .Take(10)
                    .ToList() ?? new List<string>()
            };

            LastDebugMessage = $"Found: {result.Title} ({result.FirstPublishYear})";
            return result;
        }
        catch (Exception ex)
        {
            LastDebugMessage = $"ERROR: {ex.GetType().Name}: {ex.Message}";
            return null;
        }
    }

    /// <summary>
    /// Normalize string for comparison - handles different apostrophe/quote variants
    /// </summary>
    private static string NormalizeForComparison(string text)
    {
        if (string.IsNullOrEmpty(text))
            return text;

        // Convert to lowercase first
        var normalized = text.ToLowerInvariant();

        // Strip diacritics before comparing. Open Library stores the same name in different
        // Unicode normal forms (NFC vs NFD) and sometimes without the accent at all - it lists
        // both "Patrick Süskind" and "Patrick Suskind". Comparing the raw strings made the author
        // check fail on the exact-title matches, which then took an 80-point penalty and lost to a
        // later reissue: "Das Parfum" resolved to a 2006 edition instead of the 1985 original.
        // Folding to plain ASCII letters makes ü/u, ö/o and å/a compare equal, which is what we
        // want for fuzzy matching of author and title.
        normalized = normalized.Normalize(System.Text.NormalizationForm.FormD);
        var withoutMarks = new System.Text.StringBuilder(normalized.Length);
        foreach (var ch in normalized)
        {
            if (System.Globalization.CharUnicodeInfo.GetUnicodeCategory(ch)
                != System.Globalization.UnicodeCategory.NonSpacingMark)
            {
                withoutMarks.Append(ch);
            }
        }
        normalized = withoutMarks.ToString().Normalize(System.Text.NormalizationForm.FormC);

        // Normalize various apostrophe and quote characters to standard ASCII
        // Using Unicode code points for reliability
        normalized = normalized
            .Replace('\u2019', '\'')  // Right single quotation mark '
            .Replace('\u2018', '\'')  // Left single quotation mark '
            .Replace('\u201A', '\'')  // Single low-9 quotation mark ‚
            .Replace('\u201B', '\'')  // Single high-reversed-9 quotation mark ‛
            .Replace('\u201C', '"')   // Left double quotation mark "
            .Replace('\u201D', '"')   // Right double quotation mark "
            .Replace('\u201E', '"')   // Double low-9 quotation mark „
            .Replace('\u201F', '"');  // Double high-reversed-9 quotation mark ‟

        return normalized;
    }

    /// <summary>
    /// Clean up title by removing series suffixes and other common patterns
    /// </summary>
    private static string CleanTitle(string title)
    {
        if (string.IsNullOrWhiteSpace(title))
            return title;

        var cleaned = title;

        // Remove patterns like "- Series Name 01", "- Book 1", etc.
        // Match " - " followed by anything at the end
        var dashIndex = cleaned.IndexOf(" - ", StringComparison.Ordinal);
        if (dashIndex > 0)
        {
            cleaned = cleaned[..dashIndex];
        }

        // Remove subtitle patterns like ": The Definitive Collection", ": A Novel", etc.
        // Keep "Title" from "Title: Subtitle"
        var colonIndex = cleaned.IndexOf(": ", StringComparison.Ordinal);
        if (colonIndex > 0)
        {
            cleaned = cleaned[..colonIndex];
        }

        // Remove patterns like "(Book 1)", "(#1)", "(Series Name #1)", etc.
        cleaned = System.Text.RegularExpressions.Regex.Replace(cleaned, @"\s*\([^)]*#?\d+[^)]*\)\s*$", "");

        // Remove patterns like ", Book 1", ", Vol. 1", etc.
        cleaned = System.Text.RegularExpressions.Regex.Replace(cleaned, @",\s*(Book|Vol\.?|Volume|Part)\s*\d+\s*$", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

        // Remove trailing standalone numbers like "1", "01", "Book 1", etc.
        // "Alcatraz vs the Evil Librarians 1" -> "Alcatraz vs the Evil Librarians"
        cleaned = System.Text.RegularExpressions.Regex.Replace(cleaned, @"\s+\d+\s*$", "");

        return cleaned.Trim();
    }
}

/// <summary>
/// Result from Open Library search
/// </summary>
public class OpenLibraryResult
{
    public string? Title { get; set; }
    public int? FirstPublishYear { get; set; }
    public List<string> Authors { get; set; } = new();
    public List<string> Publishers { get; set; } = new();
    public List<string> Subjects { get; set; } = new();
}
