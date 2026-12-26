namespace PlxBookCompanion.Services;

/// <summary>
/// Reading what is inside the audio files: chapter markers, duration, bitrate, which formats need
/// converting. Runs ffprobe and TagLib on this computer (<see cref="LocalAudioAnalysisSource"/>).
/// </summary>
public interface IAudioAnalysisSource
{
    string DisplayName { get; }

    /// <summary>
    /// Can analysis and splitting run at all? That is, are ffmpeg and ffprobe installed. The split
    /// buttons ask this.
    /// </summary>
    Task<bool> IsAvailableAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Chapter markers, duration, bitrate and size for several files. Runs one ffprobe per file.
    ///
    /// The returned list matches <paramref name="absolutePaths"/> in order and length. An entry is
    /// null when the file could not be read or is not a supported format.
    /// </summary>
    Task<List<M4bChapterInfo?>> GetChapterInfoAsync(IReadOnlyList<string> absolutePaths, CancellationToken cancellationToken = default);

    /// <summary>How many FLAC files, and how many non-mp3 files with their formats, the folder holds.</summary>
    Task<(int FlacCount, int NonMp3Count, string Formats)> GetConvertibleAsync(string absoluteFolder, CancellationToken cancellationToken = default);

    /// <summary>
    /// Title, disc and track for every audio file in the folder, in the order the browse page shows
    /// them. This is what orders the track list and fills the player; one TagLib read per file.
    /// </summary>
    Task<List<AudioTrackInfo>> ScanAudioTracksAsync(string absoluteFolder, CancellationToken cancellationToken = default);

    /// <summary>Image files in the folder, natural order, and whether the audio carries an embedded cover.</summary>
    Task<CoverCandidates> GetCoverCandidatesAsync(string absoluteFolder, CancellationToken cancellationToken = default);

    /// <summary>The embedded cover of the folder's first audio file. Null when there is none.</summary>
    Task<byte[]?> GetEmbeddedCoverAsync(string absoluteFolder, CancellationToken cancellationToken = default);

    /// <summary>The bytes of one image file in the folder, for showing a cover candidate.</summary>
    Task<byte[]?> ReadImageAsync(string absolutePath, CancellationToken cancellationToken = default);

    /// <summary>
    /// ID3 tags of the folder's first audio file, used to pre-fill the metadata search. Null when
    /// the folder holds no audio, or the first file carries no tags.
    /// </summary>
    Task<NfoMetadata?> ReadId3MetadataAsync(string absoluteFolder, CancellationToken cancellationToken = default);

    /// <summary>
    /// What the preview player should point at for this file. A local URL that streams it.
    /// </summary>
    Task<string?> GetPlaybackUrlAsync(string absolutePath, CancellationToken cancellationToken = default);

    /// <summary>
    /// Write a finished NFO to a path. Returns the path written,
    /// or null on failure.
    /// </summary>
    Task<string?> WriteTextFileAsync(string absolutePath, string content, CancellationToken cancellationToken = default);

    /// <summary>
    /// Set the title tag on a set of audio files - the mirror of <see cref="ScanAudioTracksAsync"/>.
    /// The titles come from the caller; nothing is derived here. Returns how many were written and
    /// the per-file failures, because one unwritable file must not lose the rest.
    /// </summary>
    Task<(int Written, List<string> Errors)> WriteTrackTitlesAsync(IReadOnlyList<(string AbsolutePath, string Title)> titles, CancellationToken cancellationToken = default);
}

/// <summary>What the cover picker has to choose between in a folder.</summary>
public class CoverCandidates
{
    /// <summary>Absolute paths of the image files, natural order.</summary>
    public List<string> Images { get; set; } = new();

    public bool HasEmbedded { get; set; }
    public string? EmbeddedMimeType { get; set; }
}

/// <summary>
/// One audio file in a book folder, as the browse page lists it.
/// </summary>
public class AudioTrackInfo
{
    public string FilePath { get; set; } = "";
    public string FileName { get; set; } = "";
    public string? Title { get; set; }
    public uint Disc { get; set; }
    public uint Track { get; set; }
    public TimeSpan Duration { get; set; }
}
