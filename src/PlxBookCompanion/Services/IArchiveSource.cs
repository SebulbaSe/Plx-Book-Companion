namespace PlxBookCompanion.Services;

/// <summary>What the page shows while a long archive operation runs.</summary>
public sealed class ArchiveProgress
{
    /// <summary>"Extracting", for the line above the bar.</summary>
    public string Stage { get; init; } = "";

    public string CurrentFile { get; init; } = "";
    public long BytesTransferred { get; init; }
    public long TotalBytes { get; init; }

    public int Percent => TotalBytes > 0
        ? (int)Math.Clamp(BytesTransferred * 100 / TotalBytes, 0, 100)
        : 0;
}

public sealed class ArchiveResult
{
    public bool Success { get; set; }
    public string? Error { get; set; }

    /// <summary>The folder extracted into.</summary>
    public string? TargetPath { get; set; }

    /// <summary>One line about what happened, when the path alone does not say.</summary>
    public string? Summary { get; set; }
}

/// <summary>
/// Unpacking an archive. <see cref="LocalArchiveSource"/> does the work.
///
/// Paths in and out are the absolute strings the rest of the app uses.
/// </summary>
public interface IArchiveSource
{
    /// <summary>Short name for the UI.</summary>
    string DisplayName { get; }

    /// <summary>
    /// Unpacks the archive into a new folder named <paramref name="folderName"/> under
    /// <paramref name="absoluteTargetParent"/>.
    /// </summary>
    Task<ArchiveResult> ExtractAsync(
        string absoluteArchivePath,
        string absoluteTargetParent,
        string folderName,
        IProgress<ArchiveProgress>? progress = null,
        CancellationToken cancellationToken = default);
}
