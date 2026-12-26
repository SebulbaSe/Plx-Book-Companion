namespace PlxBookCompanion.Services;

/// <summary>
/// Reading and changing the audiobook folders. <see cref="LocalAudiobookFileSource"/> does the work;
/// pages take <see cref="AudiobookFileService"/>. Paths in and out are absolute.
/// </summary>
public interface IAudiobookFileSource
{
    /// <summary>Short name for logs and error messages.</summary>
    string DisplayName { get; }

    /// <summary>
    /// True when <see cref="ListAsync"/> already fills in SubfolderCount and AudioFileCount, so the
    /// caller does not need a second pass. The scan defers them because each
    /// count is its own directory read over a network share.
    /// </summary>
    bool ListingIncludesCounts { get; }

    /// <summary>
    /// Whether the folder can be read at all. Used to tell "no access" apart from "empty folder"
    /// before a listing is attempted.
    /// </summary>
    Task<bool> CanAccessAsync(string absolutePath, CancellationToken cancellationToken = default);

    /// <summary>
    /// One level of a folder, unsorted. Hidden entries, Synology metadata folders and the configured
    /// Ready folder are already filtered out.
    ///
    /// Returns an empty list for a folder that does not exist, which is what the pages expect.
    /// Returns NULL only when the source itself failed so the
    /// caller can say so instead of rendering an empty folder, which reads as something else
    /// entirely.
    /// </summary>
    Task<List<FileSystemEntry>?> ListAsync(string absolutePath, CancellationToken cancellationToken = default);

    /// <summary>
    /// Raw bytes of one file, for the view-file pane. Null when it does not exist, cannot be read,
    /// or is larger than <paramref name="maxBytes"/> - the pane renders text, and a caller pointing
    /// it at an m4b should get nothing rather than a gigabyte of mojibake.
    /// </summary>
    Task<byte[]?> ReadFileBytesAsync(string absolutePath, long maxBytes, CancellationToken cancellationToken = default);

    /// <summary>
    /// Subfolder and audio-file counts for one folder. Only called when
    /// <see cref="ListingIncludesCounts"/> is false. Never throws; an unreadable folder counts as zero.
    /// </summary>
    Task<(int Subfolders, int AudioFiles)> CountAsync(string absolutePath, CancellationToken cancellationToken = default);

    // ------------------------------------------------------------------ writing
    //
    // Everything below changes the filesystem.

    /// <summary>Whether a file or folder exists at all. A path outside every root is simply "no".</summary>
    Task<bool> ExistsAsync(string absolutePath, CancellationToken cancellationToken = default);

    /// <summary>
    /// Write a small image file, e.g. a cover fetched from Plex as folder.jpg. Images only, by design:
    /// audio is produced by ffmpeg where the files are, never uploaded.
    /// </summary>
    Task<bool> WriteFileAsync(string absolutePath, byte[] bytes, bool overwrite = false, CancellationToken cancellationToken = default);

    /// <summary>Copy one file, e.g. folder.jpg to background.jpg after an import.</summary>
    Task<bool> CopyFileAsync(string fromAbsolutePath, string toAbsolutePath, bool overwrite = false, CancellationToken cancellationToken = default);

    /// <summary>Move or rename a whole folder. Never replaces an existing target.</summary>
    Task<bool> MoveFolderAsync(string fromAbsolutePath, string toAbsolutePath, CancellationToken cancellationToken = default);

    /// <summary>Delete a folder only if nothing but hidden leftovers (.DS_Store) remain in it.</summary>
    Task<bool> DeleteFolderIfEmptyAsync(string absolutePath, CancellationToken cancellationToken = default);

    /// <summary>Move or rename one file. False when the target exists and overwrite is off.</summary>
    Task<bool> MoveFileAsync(string fromAbsolutePath, string toAbsolutePath, bool overwrite = false, CancellationToken cancellationToken = default);

    /// <summary>Create a folder, and any missing parents.</summary>
    Task<bool> CreateFolderAsync(string absolutePath, CancellationToken cancellationToken = default);

    /// <summary>Delete a folder and everything in it.</summary>
    Task<bool> DeleteFolderAsync(string absolutePath, CancellationToken cancellationToken = default);

    /// <summary>Delete one file.</summary>
    Task<bool> DeleteFileAsync(string absolutePath, CancellationToken cancellationToken = default);

    /// <summary>
    /// Which processes hold files under a folder, asked before a delete that failed with
    /// "Resource busy". Only ever a partial answer: a holder on another machine is invisible either
    /// way, so an empty list means "none that we can see", not "none".
    /// </summary>
    Task<List<FileLockHolder>> GetLockHoldersAsync(string absolutePath, CancellationToken cancellationToken = default);

    /// <summary>What a delete would remove: immediate folders and files, plus a recursive file count.</summary>
    Task<FolderContentsInfo> GetFolderContentsAsync(string absolutePath, CancellationToken cancellationToken = default);

    /// <summary>Move each loose file of the given type into a subfolder named after it.</summary>
    Task<(int Moved, List<string> Errors)> MoveFilesToSubfoldersAsync(string absoluteFolder, Models.MediaFileType type, CancellationToken cancellationToken = default);

    /// <summary>
    /// Flatten CD subfolders into the book folder, prefixing each file with its subfolder name and
    /// writing the subfolder's position as the disc tag.
    /// </summary>
    Task<FlattenOutcome> FlattenAsync(string absoluteFolder, CancellationToken cancellationToken = default);
}

/// <summary>What the delete-confirmation dialog shows.</summary>
public class FolderContentsInfo
{
    public List<string> Folders { get; set; } = new();
    public List<string> Files { get; set; } = new();
    public int TotalFileCount { get; set; }
}

public class FlattenOutcome
{
    public bool Success { get; set; }
    public string? Error { get; set; }
    public int MovedFiles { get; set; }
    public int DeletedSubfolders { get; set; }
    public List<string> KeptSubfolders { get; set; } = new();
}
