using Newtonsoft.Json;

namespace PlxBookCompanion.Models;

/// <summary>
/// Storytel JSON-LD schema.org Audiobook format
/// </summary>
public class StorytelBook
{
    [JsonProperty("@type")]
    public string? Type { get; set; }

    [JsonProperty("name")]
    public string? Name { get; set; }

    [JsonProperty("author")]
    public object? Author { get; set; }  // Can be string, object, or array

    [JsonProperty("readBy")]
    public object? ReadBy { get; set; }  // Narrator - Can be string, object, or array

    [JsonProperty("publisher")]
    public StorytelPublisher? Publisher { get; set; }

    [JsonProperty("inLanguage")]
    public string? InLanguage { get; set; }

    [JsonProperty("description")]
    public string? Description { get; set; }

    [JsonProperty("image")]
    public string? Image { get; set; }

    [JsonProperty("isbn")]
    public string? Isbn { get; set; }

    [JsonProperty("datePublished")]
    public string? DatePublished { get; set; }

    /// <summary>
    /// Gets authors as a list of strings
    /// </summary>
    public List<string> GetAuthors()
    {
        return ParsePersonList(Author);
    }

    /// <summary>
    /// Gets narrators as a list of strings
    /// </summary>
    public List<string> GetNarrators()
    {
        return ParsePersonList(ReadBy);
    }

    /// <summary>
    /// Gets publisher name
    /// </summary>
    public string? GetPublisher()
    {
        return Publisher?.Name;
    }

    private static List<string> ParsePersonList(object? value)
    {
        var result = new List<string>();
        if (value == null) return result;

        if (value is string str)
        {
            result.Add(str);
        }
        else if (value is Newtonsoft.Json.Linq.JArray arr)
        {
            foreach (var item in arr)
            {
                if (item.Type == Newtonsoft.Json.Linq.JTokenType.String)
                {
                    result.Add(item.ToString());
                }
                else if (item.Type == Newtonsoft.Json.Linq.JTokenType.Object)
                {
                    var name = item["name"]?.ToString();
                    if (!string.IsNullOrEmpty(name))
                        result.Add(name);
                }
            }
        }
        else if (value is Newtonsoft.Json.Linq.JObject obj)
        {
            var name = obj["name"]?.ToString();
            if (!string.IsNullOrEmpty(name))
                result.Add(name);
        }

        return result;
    }
}

public class StorytelPublisher
{
    [JsonProperty("@type")]
    public string? Type { get; set; }

    [JsonProperty("name")]
    public string? Name { get; set; }
}

/// <summary>
/// Search result from Storytel API with full metadata
/// </summary>
public class StorytelSearchResult
{
    public string? Title { get; set; }
    public string? Url { get; set; }
    public string? Authors { get; set; }
    public string? Narrators { get; set; }
    public string? Description { get; set; }
    public string? Publisher { get; set; }
    public string? Series { get; set; }
    public int? SeriesOrder { get; set; }

    /// <summary>
    /// Full collection string from NFO file (e.g., "Author - SeriesName").
    /// </summary>
    public string? Collection { get; set; }

    public List<string> Categories { get; set; } = new();
    public string? ImageUrl { get; set; }
    public int? ReleaseYear { get; set; }

    /// <summary>
    /// The edition's full release date, yyyy-MM-dd (Storytel, Audible).
    /// Prepare Book keeps it for Plex when it lies in the book's year - see ReleaseDates.
    /// </summary>
    public string? ReleaseDate { get; set; }

    /// <summary>
    /// How long the recording is. The point of showing it is that two editions of the same book are
    /// otherwise indistinguishable in the result list: a dramatisation, an abridged reading and the
    /// full text all carry the same title and often the same cover, but their lengths differ by
    /// hours. Matching against the folder's own playing time picks the right one even when the
    /// narrator is unknown.
    /// </summary>
    public int? DurationSeconds { get; set; }

    /// <summary>Duration as "3 h 41 min", or null when the source did not report one.</summary>
    public string? DurationText => FormatDuration(DurationSeconds);

    /// <summary>
    /// True if this result was loaded from an existing NFO file
    /// </summary>
    public bool IsFromNfo { get; set; }

    /// <summary>Shared so the result card and the player heading read identically.</summary>
    public static string? FormatDuration(int? seconds)
    {
        if (seconds is not > 0) return null;

        var span = TimeSpan.FromSeconds(seconds.Value);
        var hours = (int)span.TotalHours;
        return hours > 0 ? $"{hours} h {span.Minutes} min" : $"{span.Minutes} min";
    }

    /// <summary>
    /// Every series the book belongs to, primary first. Only Audible reports more than one; a
    /// crossover novel such as Baldacci's Daylight is both "John Puller 5" and "Atlee Pine 3".
    /// </summary>
    public List<PlxBookCompanion.Services.BookSeries> AllSeries { get; set; } = new();
}

/// <summary>
/// Parsed book data ready for comparison with Plex
/// </summary>
public class ParsedStorytelBook
{
    public string? Title { get; set; }
    public List<string> Authors { get; set; } = new();
    public List<string> Narrators { get; set; } = new();
    public string? Publisher { get; set; }
    public string? Description { get; set; }
    public List<string> Categories { get; set; } = new();
    public string? ImageUrl { get; set; }
    public string? SourceUrl { get; set; }
}
