namespace PlxBookCompanion.Services;

/// <summary>
/// What the pages inject; the work itself is in <see cref="LocalArchiveSource"/>.
/// </summary>
public class ArchiveService(LocalArchiveSource local) : IArchiveSource
{
    public string DisplayName => local.DisplayName;

    public Task<ArchiveResult> ExtractAsync(string absoluteArchivePath, string absoluteTargetParent, string folderName,
        IProgress<ArchiveProgress>? progress = null, CancellationToken cancellationToken = default)
        => local.ExtractAsync(absoluteArchivePath, absoluteTargetParent, folderName, progress, cancellationToken);
}
