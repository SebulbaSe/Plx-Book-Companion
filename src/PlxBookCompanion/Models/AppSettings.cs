using System.Text.Json.Serialization;

namespace PlxBookCompanion.Models;

/// <summary>
/// Application settings for folder paths and library mappings
/// </summary>
public class AppSettings
{
    /// <summary>
    /// Folder where new audiobooks are downloaded 
    /// </summary>
    public string DownloadFolder { get; set; } = "";

    /// <summary>
    /// Folder where prepared audiobooks wait for import
    /// </summary>
    public string ReadyFolder { get; set; } = "";

    /// <summary>
    /// Folder for NFO metadata files
    /// </summary>
    public string NfoFolder { get; set; } = "";

    /// <summary>
    /// Folder for app data (completed books tracking, etc.)
    /// </summary>
    public string AppDataFolder { get; set; } = "";

    /// <summary>
    /// Mappings from Plex library to local target folder (full paths)
    /// Key: Plex library key (e.g., "1")
    /// </summary>
    public Dictionary<string, LibraryMapping> LibraryMappings { get; set; } = new();

    /// <summary>
    /// Libraries that are hidden from the UI (by Plex library key)
    /// </summary>
    public List<string> HiddenLibraries { get; set; } = new();

    /// <summary>
    /// Flag indicating user has marked at least one book as complete.
    /// Used to suppress "empty file" warnings on first run.
    /// </summary>
    public bool HasMarkedAnyBookComplete { get; set; } = false;

    /// <summary>
    /// Country whose Audible and Storytel are searched (ISO code, e.g. "DE"). Empty = automatic: follow
    /// the language of the selected Plex library.
    /// </summary>
    public string BookCountry { get; set; } = "";

    /// <summary>Move Book's list order, kept between visits: "added", "author" or "title".</summary>
    public string MoveBookSortField { get; set; } = "added";

    /// <summary>
    /// Move Book's list order reversed: newest first for "added", Z-A for names. Off by default:
    /// oldest first, so a book left behind is at the top and not forgotten under new ones.
    /// </summary>
    public bool MoveBookSortDescending { get; set; }

    /// <summary>
    /// Check if all required paths are configured
    /// </summary>
    public bool IsConfigured =>
        !string.IsNullOrEmpty(DownloadFolder) &&
        !string.IsNullOrEmpty(ReadyFolder) &&
        !string.IsNullOrEmpty(NfoFolder) &&
        !string.IsNullOrEmpty(AppDataFolder);
}

/// <summary>
/// Mapping between a Plex library and local folder
/// </summary>
public class LibraryMapping
{
    /// <summary>
    /// Plex library key (from API)
    /// </summary>
    public string PlexLibraryKey { get; set; } = "";

    /// <summary>
    /// Plex library title (e.g., "Audiobooks - English")
    /// </summary>
    public string PlexLibraryTitle { get; set; } = "";

    /// <summary>
    /// Full local folder path (e.g., "/Volumes/audiobooks/English")
    /// </summary>
    public string LocalFolderPath { get; set; } = "";

    /// <summary>
    /// Plex server's path to the library (e.g., "/data/audiobooks/English")
    /// Used for triggering library scans on the correct path
    /// </summary>
    public string PlexServerPath { get; set; } = "";

}
