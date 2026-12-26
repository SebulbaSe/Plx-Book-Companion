using PlxBookCompanion.Models;

namespace PlxBookCompanion.Services;

/// <summary>
/// The operations that WRITE: tag, rename, move a book into the Done folder, and the NFO that goes
/// with it.
/// </summary>
public interface IBookOperations
{
    string DisplayName { get; }

    /// <summary>
    /// Prepare Book's "Update and move": tag every audio file, rename it, move the book to
    /// Done/&lt;category&gt;/&lt;author&gt;/&lt;book&gt;, write folder.jpg and the HTML NFO, and remove the emptied
    /// source folder.
    /// </summary>
    Task<PrepareResult> PrepareAndMoveAsync(
        PrepareRequest request,
        IProgress<PrepareProgress>? progress = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Can ffmpeg run at all? The split and convert buttons ask this.
    /// </summary>
    Task<bool> IsSplitterAvailableAsync(CancellationToken cancellationToken = default);

    /// <summary>Split a file on its chapter markers. <paramref name="books"/> splits a box set into one folder per book.</summary>
    Task<SplitOutcome> SplitByChaptersAsync(
        string absoluteFilePath,
        IReadOnlyList<BookSegment>? books,
        IProgress<SplitStep>? progress = null,
        CancellationToken cancellationToken = default);

    /// <summary>Split a file into fixed-length parts, snapped to the nearest silence.</summary>
    Task<SplitOutcome> SplitByTimeAsync(
        string absoluteFilePath,
        int intervalMinutes,
        int trackOffset,
        int totalTracksOverride,
        bool moveOriginalToSubfolder,
        string? outputBaseName,
        IProgress<SplitStep>? progress = null,
        CancellationToken cancellationToken = default);

    /// <summary>Convert the audio in a folder to mp3. Kind is "flac", "other" or "downgrade".</summary>
    Task<SplitOutcome> ConvertAsync(
        string absoluteFolder,
        string kind,
        int bitrate,
        IProgress<SplitStep>? progress = null,
        CancellationToken cancellationToken = default);
}

public class SplitOutcome
{
    public bool Success { get; set; }
    public string? Error { get; set; }
    public List<string> OutputFiles { get; set; } = new();

    /// <summary>
    /// The source files a conversion consumed. The FLAC flow needs them: unlike the other
    /// conversions it leaves the originals in place, and the page moves them into a flac/ subfolder
    /// afterwards rather than deleting them.
    /// </summary>
    public List<string> OriginalFiles { get; set; } = new();

    /// <summary>
    /// Segments that came out with no audio and were dropped. A source whose header claims more
    /// length than it really has produces these at the end; they used to be tagged, given a cover
    /// and moved into the library as silent tracks, so the page says when there were any.
    /// </summary>
    public List<string> EmptySegments { get; set; } = new();
}

/// <summary>Where a split or conversion has got to. Same shape both modes report.</summary>
public class SplitStep
{
    public int Current { get; set; }
    public int Total { get; set; }
    public string Title { get; set; } = "";
    public double PercentComplete { get; set; }
}

/// <summary>Everything decided about a book, handed over in one piece.</summary>
public class PrepareRequest
{
    /// <summary>The working folder holding the audio files.</summary>
    public string SourceFolder { get; set; } = "";

    /// <summary>The Done folder.</summary>
    public string ReadyFolder { get; set; } = "";

    /// <summary>The NFO tree root.</summary>
    public string NfoFolder { get; set; } = "";

    public string Title { get; set; } = "";
    public string Author { get; set; } = "";
    public string Narrators { get; set; } = "";
    public string Publisher { get; set; } = "";
    public uint Year { get; set; }

    /// <summary>
    /// The edition's full date (yyyy-MM-dd) when it lies in <see cref="Year"/>, else null. Goes into
    /// the NFO only; Move Book gives it to Plex for a book outside a series - see ReleaseDates.
    /// </summary>
    public string? ReleaseDate { get; set; }
    public List<string> Genres { get; set; } = new();
    public string Collection { get; set; } = "";

    /// <summary>
    /// Further collections the book belongs to, beyond <see cref="Collection"/>. Only the primary
    /// names folders and tracks; these are carried to Plex, which allows a book in several.
    /// </summary>
    public List<string> ExtraCollections { get; set; } = new();
    public uint SequenceNo { get; set; } = 1;
    public string Description { get; set; } = "";

    public bool KeepTrackTitles { get; set; }

    /// <summary>File name to existing track title, used when <see cref="KeepTrackTitles"/> is set.</summary>
    public Dictionary<string, string?> TrackTitles { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The chosen cover, full size. The client fetches any URL itself - the server makes no outbound
    /// calls - so by the time this is sent it is always bytes.
    /// </summary>
    public byte[] CoverImage { get; set; } = Array.Empty<byte>();

    /// <summary>True when the cover came from the files' own embedded picture.</summary>
    public bool UsingEmbeddedCover { get; set; }

    public string TargetLibrary { get; set; } = "Unknown";
    public string TargetFolderName { get; set; } = "Unknown";
    public string TargetPath { get; set; } = "Unknown";

    public bool ExistsInPlex { get; set; }
    public string? PlexBookPath { get; set; }
    public string? PlexRatingKey { get; set; }

    /// <summary>
    /// The finished NFO, built by the page with the shared generator. Both modes write it verbatim,
    /// so there is exactly one NFO format in the system - no second copy on the server that has to
    /// stay byte-identical.
    ///
    /// The file counts inside it are filled in by the caller AFTER the files have moved, so this is
    /// set late, just before the NFO is written.
    /// </summary>
    public string? NfoHtml { get; set; }
}

public class PrepareResult
{
    public bool Success { get; set; }
    public string? Error { get; set; }
    public string? TargetPath { get; set; }
    public string? BookFolderName { get; set; }
    public string? NfoPath { get; set; }
    public int FilesMoved { get; set; }
    public bool SourceDeleted { get; set; }
}

/// <summary>Progress in bytes, the same shape both modes report.</summary>
public class PrepareProgress
{
    public string Status { get; set; } = "";
    public int CurrentFile { get; set; }
    public int TotalFiles { get; set; }
    public long BytesTransferred { get; set; }
    public long TotalBytes { get; set; }
}
