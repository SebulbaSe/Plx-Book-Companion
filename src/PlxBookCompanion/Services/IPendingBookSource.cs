namespace PlxBookCompanion.Services;

/// <summary>
/// Everything the Move Book page does with the Done folder and the NFO tree: list the books waiting
/// there, read their saved metadata and covers, correct them, and move them into a Plex library.
/// <see cref="LocalPendingBookSource"/> does the work through <see cref="AudiobookImportService"/>.
/// </summary>
public interface IPendingBookSource
{
    /// <summary>Short name for messages.</summary>
    string DisplayName { get; }

    // ------------------------------------------------------------------ reachability

    /// <summary>Whether the Done folder can be reached at all right now.</summary>
    bool IsConnected { get; }

    /// <summary>What could not be reached, for the message that says so. Null when everything is fine.</summary>
    string? InaccessiblePath { get; }

    /// <summary>Probe again, e.g. after access was granted.</summary>
    Task<bool> TryReconnectAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Ask for access, through the macOS folder dialog.
    /// </summary>
    Task<bool> RequestAccessAsync(CancellationToken cancellationToken = default);

    /// <summary>The configured Done folder, as the app names it.</summary>
    string DoneFolderPath { get; }

    /// <summary>The configured NFO tree root, as the app names it.</summary>
    string NfoBasePath { get; }

    // ------------------------------------------------------------------ the pending list

    /// <summary>
    /// Every book waiting under Done, each with its TargetLibrary resolved where it can be. Cached
    /// unless <paramref name="forceRefresh"/>; the cache lives inside the implementation.
    /// </summary>
    Task<List<PendingAudiobook>> ScanDoneFolderAsync(bool forceRefresh, CancellationToken cancellationToken = default);

    /// <summary>
    /// Fill Title, Series, Year and TargetLibrary from saved NFOs for the books not yet marked
    /// FromNfo, optionally one category folder at a time so the visible list fills first. Returns
    /// how many books changed. An implementation whose scan already applied the NFOs returns 0.
    /// </summary>
    Task<int> ApplyNfoAsync(IReadOnlyList<PendingAudiobook> books, string? onlyCategory, CancellationToken cancellationToken = default);

    /// <summary>Forget cached scans and indexes so the next call reads the disk again.</summary>
    void ClearCaches();

    // ------------------------------------------------------------------ one book

    /// <summary>Audio file count and total bytes of a book folder. Done lazily, on selection.</summary>
    Task<(int FileCount, long TotalBytes)> MeasureAsync(PendingAudiobook book, CancellationToken cancellationToken = default);

    /// <summary>
    /// The book's NFO. Exact file name first, then the stable folderName key; with
    /// <paramref name="exactOnly"/> off, a fuzzy search and finally the files' own ID3 tags. Exact
    /// mode is for moving THE NFO between libraries, where a fuzzy hit on another book is worse than none.
    /// </summary>
    Task<NfoMetadata?> FindNfoAsync(PendingAudiobook book, bool exactOnly, CancellationToken cancellationToken = default);

    /// <summary>
    /// The saved NFO for a book that is already in Plex, found by author and title alone - the
    /// Metadata page and the single-track split have no pending book, only what Plex says.
    /// Exact file name first, then the fuzzy search across every category.
    /// </summary>
    Task<NfoMetadata?> FindNfoByTitleAsync(string author, string title, CancellationToken cancellationToken = default);

    /// <summary>The cover to show: folder.jpg, the files' embedded picture, or the NFO's thumbnail.</summary>
    Task<(byte[] Data, string MimeType)?> LoadCoverAsync(PendingAudiobook book, NfoMetadata? nfo, CancellationToken cancellationToken = default);

    // ------------------------------------------------------------------ writing

    /// <summary>
    /// Correct a pending book in place: re-tag, rename files and folder when needed, rewrite the NFO.
    /// On success <paramref name="book"/> and <paramref name="nfo"/> are updated to their new state.
    /// </summary>
    Task<MetadataEditResult> ApplyMetadataEditAsync(PendingAudiobook book, NfoMetadata? nfo, PendingBookEdit edit, IProgress<string>? status = null, CancellationToken cancellationToken = default);

    /// <summary>Where an import would put the book and what is already there, before anything moves.</summary>
    Task<ImportTargetInfo> InspectImportTargetAsync(PendingAudiobook book, string libraryFolderPath, CancellationToken cancellationToken = default);

    /// <summary>Move the book from Done into the library category folder.</summary>
    Task<ImportResult> ImportAsync(PendingAudiobook book, string libraryFolderPath, IProgress<ImportProgress>? progress = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// Point an NFO at another Plex library and move the file under that library's category folder.
    /// Returns where the file ended up - the same path when only the JSON could be updated.
    /// </summary>
    Task<string> ReassignNfoAsync(string nfoFilePath, string targetLibraryTitle, string? categoryFolder, CancellationToken cancellationToken = default);

}

/// <summary>What an import would do, for the "clean duplicates / replace all / cancel" choice.</summary>
public class ImportTargetInfo
{
    /// <summary>Null when the library folder does not exist.</summary>
    public string? TargetPath { get; set; }

    public bool Exists { get; set; }

    /// <summary>File names (no path) in the source book folder.</summary>
    public List<string> SourceFiles { get; set; } = new();

    /// <summary>File names in the existing target folder. Empty when it does not exist.</summary>
    public List<string> TargetFiles { get; set; } = new();
}
