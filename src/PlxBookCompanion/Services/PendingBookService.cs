namespace PlxBookCompanion.Services;

/// <summary>
/// What the pages inject; the work itself is in <see cref="LocalPendingBookSource"/>.
/// </summary>
public class PendingBookService(LocalPendingBookSource local) : IPendingBookSource
{
    public string DisplayName => local.DisplayName;

    public bool IsConnected => local.IsConnected;
    public string? InaccessiblePath => local.InaccessiblePath;

    public Task<bool> TryReconnectAsync(CancellationToken cancellationToken = default)
        => local.TryReconnectAsync(cancellationToken);

    public Task<bool> RequestAccessAsync(CancellationToken cancellationToken = default)
        => local.RequestAccessAsync(cancellationToken);

    public string DoneFolderPath => local.DoneFolderPath;
    public string NfoBasePath => local.NfoBasePath;

    public Task<List<PendingAudiobook>> ScanDoneFolderAsync(bool forceRefresh, CancellationToken cancellationToken = default)
        => local.ScanDoneFolderAsync(forceRefresh, cancellationToken);

    public Task<int> ApplyNfoAsync(IReadOnlyList<PendingAudiobook> books, string? onlyCategory, CancellationToken cancellationToken = default)
        => local.ApplyNfoAsync(books, onlyCategory, cancellationToken);

    public void ClearCaches() => local.ClearCaches();

    public Task<(int FileCount, long TotalBytes)> MeasureAsync(PendingAudiobook book, CancellationToken cancellationToken = default)
        => local.MeasureAsync(book, cancellationToken);

    public Task<NfoMetadata?> FindNfoAsync(PendingAudiobook book, bool exactOnly, CancellationToken cancellationToken = default)
        => local.FindNfoAsync(book, exactOnly, cancellationToken);

    public Task<NfoMetadata?> FindNfoByTitleAsync(string author, string title, CancellationToken cancellationToken = default)
        => local.FindNfoByTitleAsync(author, title, cancellationToken);

    public Task<(byte[] Data, string MimeType)?> LoadCoverAsync(PendingAudiobook book, NfoMetadata? nfo, CancellationToken cancellationToken = default)
        => local.LoadCoverAsync(book, nfo, cancellationToken);

    public Task<MetadataEditResult> ApplyMetadataEditAsync(PendingAudiobook book, NfoMetadata? nfo, PendingBookEdit edit, IProgress<string>? status = null, CancellationToken cancellationToken = default)
    {
        // Plain text into the files, the NFO and Plex.
        edit.Description = TextCleanupService.CleanDescription(edit.Description);
        return local.ApplyMetadataEditAsync(book, nfo, edit, status, cancellationToken);
    }

    public Task<ImportTargetInfo> InspectImportTargetAsync(PendingAudiobook book, string libraryFolderPath, CancellationToken cancellationToken = default)
        => local.InspectImportTargetAsync(book, libraryFolderPath, cancellationToken);

    public Task<ImportResult> ImportAsync(PendingAudiobook book, string libraryFolderPath, IProgress<ImportProgress>? progress = null, CancellationToken cancellationToken = default)
        => local.ImportAsync(book, libraryFolderPath, progress, cancellationToken);

    public Task<string> ReassignNfoAsync(string nfoFilePath, string targetLibraryTitle, string? categoryFolder, CancellationToken cancellationToken = default)
        => local.ReassignNfoAsync(nfoFilePath, targetLibraryTitle, categoryFolder, cancellationToken);
}
