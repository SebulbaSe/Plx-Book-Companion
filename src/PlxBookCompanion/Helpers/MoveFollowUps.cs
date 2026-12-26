using System.Text;
using System.Text.Json.Serialization;

namespace PlxBookCompanion.Helpers;

/// <summary>
/// A moved book whose Plex metadata - description, narrator, publisher, collections from the NFO -
/// is not written yet. Move Book notes it in the app data folder before it asks Plex
/// to scan and removes it once the metadata is in. Plex needs a minute or two to list a new book; if
/// the app is closed meanwhile, the
/// next Move Book finds the note and finishes the job.
/// </summary>
public class MoveFollowUp
{
    [JsonPropertyName("libraryKey")] public string LibraryKey { get; set; } = "";
    [JsonPropertyName("library")] public string? LibraryName { get; set; }
    /// <summary>The book's folder as Plex sees it (/data/audiobooks/...): the book is found by it, whatever the path is on this computer.</summary>
    [JsonPropertyName("folder")] public string Folder { get; set; } = "";
    [JsonPropertyName("author")] public string Author { get; set; } = "";
    [JsonPropertyName("title")] public string Title { get; set; } = "";
    /// <summary>Whether the move had an NFO. Without one there is nothing to write - only the book to mark as done.</summary>
    [JsonPropertyName("nfo")] public bool HasNfo { get; set; }
    [JsonPropertyName("when")] public DateTime When { get; set; }
    /// <summary>Which device moved it - for finding out later, not for the logic.</summary>
    [JsonPropertyName("device")] public string? Device { get; set; }
}

public static class MoveFollowUps
{
    /// <summary>
    /// A move still waiting for Plex writes its own metadata: it gives the scan two minutes and the
    /// listing two more. Only notes older than that are another device's - or a closed app's - to finish.
    /// </summary>
    public static readonly TimeSpan Grace = TimeSpan.FromMinutes(5);

    /// <summary>A book Plex has not listed in a month will not be listed without help; Update Metadata shows it as incomplete.</summary>
    public static readonly TimeSpan GiveUp = TimeSpan.FromDays(30);

    /// <summary>The notes to finish now, oldest first.</summary>
    public static List<MoveFollowUp> Due(IEnumerable<MoveFollowUp> all, DateTime now) => all
        .Where(f => now - f.When >= Grace && now - f.When < GiveUp)
        .OrderBy(f => f.When)
        .ToList();

    /// <summary>The notes to drop unfinished.</summary>
    public static List<MoveFollowUp> Expired(IEnumerable<MoveFollowUp> all, DateTime now) => all
        .Where(f => now - f.When >= GiveUp)
        .ToList();

    /// <summary>
    /// A folder as Plex reports it, comparable: NFC (the Mac hands over decomposed accents), forward
    /// slashes, no trailing slash. Two notes for one folder are one book.
    /// </summary>
    public static string NormalizeFolder(string? path)
        => (path ?? "").Normalize(NormalizationForm.FormC).Replace('\\', '/').TrimEnd('/');

    public static bool SameFolder(string? a, string? b)
        => string.Equals(NormalizeFolder(a), NormalizeFolder(b), StringComparison.Ordinal);
}
