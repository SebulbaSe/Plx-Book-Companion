namespace PlxBookCompanion.Services;

/// <summary>
/// What the pages inject; the work itself is in <see cref="LocalAudioAnalysisSource"/>.
/// </summary>
public class AudioAnalysisService(LocalAudioAnalysisSource local) : IAudioAnalysisSource
{
    public string DisplayName => local.DisplayName;

    public Task<bool> IsAvailableAsync(CancellationToken cancellationToken = default)
        => local.IsAvailableAsync(cancellationToken);

    public Task<List<M4bChapterInfo?>> GetChapterInfoAsync(IReadOnlyList<string> absolutePaths, CancellationToken cancellationToken = default)
        => local.GetChapterInfoAsync(absolutePaths, cancellationToken);

    /// <summary>Convenience for a single file.</summary>
    public async Task<M4bChapterInfo?> GetChapterInfoAsync(string absolutePath, CancellationToken cancellationToken = default)
        => (await local.GetChapterInfoAsync(new[] { absolutePath }, cancellationToken)).FirstOrDefault();

    public Task<(int FlacCount, int NonMp3Count, string Formats)> GetConvertibleAsync(string absoluteFolder, CancellationToken cancellationToken = default)
        => local.GetConvertibleAsync(absoluteFolder, cancellationToken);

    public Task<List<AudioTrackInfo>> ScanAudioTracksAsync(string absoluteFolder, CancellationToken cancellationToken = default)
        => local.ScanAudioTracksAsync(absoluteFolder, cancellationToken);

    public Task<CoverCandidates> GetCoverCandidatesAsync(string absoluteFolder, CancellationToken cancellationToken = default)
        => local.GetCoverCandidatesAsync(absoluteFolder, cancellationToken);

    public Task<byte[]?> GetEmbeddedCoverAsync(string absoluteFolder, CancellationToken cancellationToken = default)
        => local.GetEmbeddedCoverAsync(absoluteFolder, cancellationToken);

    public Task<byte[]?> ReadImageAsync(string absolutePath, CancellationToken cancellationToken = default)
        => local.ReadImageAsync(absolutePath, cancellationToken);

    public Task<NfoMetadata?> ReadId3MetadataAsync(string absoluteFolder, CancellationToken cancellationToken = default)
        => local.ReadId3MetadataAsync(absoluteFolder, cancellationToken);

    public Task<string?> GetPlaybackUrlAsync(string absolutePath, CancellationToken cancellationToken = default)
        => local.GetPlaybackUrlAsync(absolutePath, cancellationToken);

    public Task<string?> WriteTextFileAsync(string absolutePath, string content, CancellationToken cancellationToken = default)
        => local.WriteTextFileAsync(absolutePath, content, cancellationToken);

    public Task<(int Written, List<string> Errors)> WriteTrackTitlesAsync(IReadOnlyList<(string AbsolutePath, string Title)> titles, CancellationToken cancellationToken = default)
        => local.WriteTrackTitlesAsync(titles, cancellationToken);

    /// <summary>
    /// Bitrate summary for a folder, computed from one pass of file info rather than a second
    /// ffprobe sweep. Same thresholds and arithmetic as the desktop AnalyzeBitrateAsync, so the
    /// numbers on the downgrade button do not change.
    /// </summary>
    public async Task<BitrateAnalysis?> AnalyzeBitrateAsync(IReadOnlyList<string> mp3Paths, CancellationToken cancellationToken = default)
    {
        if (mp3Paths.Count == 0) return null;

        return AnalyzeBitrate(await GetChapterInfoAsync(mp3Paths, cancellationToken), mp3Paths.Count);
    }

    /// <summary>
    /// The same summary from file info the caller already has — Prepare Book reads it for the
    /// chapter check anyway, and asking again cost a second full pass over the folder.
    /// </summary>
    public static BitrateAnalysis? AnalyzeBitrate(IEnumerable<M4bChapterInfo?> fileInfos, int totalFileCount)
    {
        var infos = fileInfos
            .Where(i => i is { BitRateKbps: > 0 })
            .Select(i => i!)
            .ToList();

        if (infos.Count == 0) return null;

        // Only files well above 128 are worth re-encoding; VBR wobbles around the nominal rate, so
        // the threshold sits at 160 rather than 128.
        const int highBitrateThreshold = 160;

        long totalSize = infos.Sum(i => i.FileSizeBytes);
        long estimatedSize = 0;
        var highCount = 0;

        foreach (var info in infos)
        {
            if (info.BitRateKbps > highBitrateThreshold)
            {
                highCount++;
                estimatedSize += (long)(info.FileSizeBytes * (128.0 / info.BitRateKbps));
            }
            else
            {
                estimatedSize += info.FileSizeBytes;
            }
        }

        return new BitrateAnalysis
        {
            AverageBitrate = (int)infos.Average(i => i.BitRateKbps),
            TotalSize = totalSize,
            EstimatedSizeAt128 = estimatedSize,
            PotentialSavings = totalSize - estimatedSize,
            HighBitrateFileCount = highCount,
            TotalFileCount = totalFileCount
        };
    }
}
