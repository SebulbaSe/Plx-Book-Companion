namespace PlxBookCompanion.Services;

/// <summary>
/// What the pages inject; the work itself is in <see cref="LocalBookOperations"/>.
/// </summary>
public class BookOperationsService(LocalBookOperations local) : IBookOperations
{
    public string DisplayName => local.DisplayName;

    public Task<PrepareResult> PrepareAndMoveAsync(
        PrepareRequest request,
        IProgress<PrepareProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        // Plain text into the files and Plex, whichever page built the request.
        request.Description = TextCleanupService.CleanDescription(request.Description);
        return local.PrepareAndMoveAsync(request, progress, cancellationToken);
    }

    public Task<bool> IsSplitterAvailableAsync(CancellationToken cancellationToken = default)
        => local.IsSplitterAvailableAsync(cancellationToken);

    public Task<SplitOutcome> SplitByChaptersAsync(string absoluteFilePath, IReadOnlyList<BookSegment>? books, IProgress<SplitStep>? progress = null, CancellationToken cancellationToken = default)
        => local.SplitByChaptersAsync(absoluteFilePath, books, progress, cancellationToken);

    public Task<SplitOutcome> SplitByTimeAsync(string absoluteFilePath, int intervalMinutes, int trackOffset, int totalTracksOverride, bool moveOriginalToSubfolder, string? outputBaseName, IProgress<SplitStep>? progress = null, CancellationToken cancellationToken = default)
        => local.SplitByTimeAsync(absoluteFilePath, intervalMinutes, trackOffset, totalTracksOverride, moveOriginalToSubfolder, outputBaseName, progress, cancellationToken);

    public Task<SplitOutcome> ConvertAsync(string absoluteFolder, string kind, int bitrate, IProgress<SplitStep>? progress = null, CancellationToken cancellationToken = default)
        => local.ConvertAsync(absoluteFolder, kind, bitrate, progress, cancellationToken);
}
