namespace PlxBookCompanion.Services;

/// <summary>
/// Runs ffprobe on this machine, through the existing M4bSplitterService. Behaviour is unchanged;
/// this only puts the calls behind the common interface so the page stops choosing.
/// </summary>
public class LocalAudioAnalysisSource(M4bSplitterService splitter, AudiobookImportService importService, LocalAudioServerService audioServer) : IAudioAnalysisSource
{
    public string DisplayName => "local ffmpeg";

    public Task<bool> IsAvailableAsync(CancellationToken cancellationToken = default)
        => Task.FromResult(splitter.IsAvailable);

    public async Task<List<M4bChapterInfo?>> GetChapterInfoAsync(IReadOnlyList<string> absolutePaths, CancellationToken cancellationToken = default)
    {
        var result = new List<M4bChapterInfo?>(absolutePaths.Count);

        // One ffprobe per file, as before. Sequential on purpose: these run against a network share,
        // where firing a dozen at once made the share the bottleneck rather than the CPU.
        foreach (var path in absolutePaths)
        {
            cancellationToken.ThrowIfCancellationRequested();
            result.Add(await splitter.GetChapterInfoAsync(path));
        }

        return result;
    }

    public Task<(int FlacCount, int NonMp3Count, string Formats)> GetConvertibleAsync(string absoluteFolder, CancellationToken cancellationToken = default)
    {
        var flac = splitter.GetFlacFileCount(absoluteFolder);
        var (count, formats) = splitter.GetNonMp3AudioFiles(absoluteFolder);
        return Task.FromResult((flac, count, formats));
    }

    private static readonly string[] AudioExtensions = { ".mp3", ".m4a", ".m4b", ".flac", ".ogg", ".opus", ".wav", ".aac" };
    private static readonly string[] EmbeddedCoverExtensions = { ".mp3", ".m4a", ".m4b", ".flac", ".ogg", ".opus", ".wma", ".aac" };
    private static readonly string[] ImageExtensions = { ".jpg", ".jpeg", ".png", ".gif", ".webp" };

    public Task<List<AudioTrackInfo>> ScanAudioTracksAsync(string absoluteFolder, CancellationToken cancellationToken = default)
        => Task.Run(() =>
        {
            var tracks = new List<AudioTrackInfo>();
            if (!Directory.Exists(absoluteFolder)) return tracks;

            foreach (var file in Directory.GetFiles(absoluteFolder)
                         .Where(f => !Path.GetFileName(f).StartsWith('.') && AudioExtensions.Contains(Path.GetExtension(f).ToLowerInvariant()))
                         .OrderBy(Path.GetFileName, StringComparer.Ordinal))
            {
                cancellationToken.ThrowIfCancellationRequested();

                var track = new AudioTrackInfo { FilePath = file, FileName = Path.GetFileName(file) };
                try
                {
                    // m4b is skipped on purpose: TagLib can take seconds on a multi-gigabyte file and
                    // the file name carries everything the list needs.
                    if (!file.EndsWith(".m4b", StringComparison.OrdinalIgnoreCase))
                    {
                        using var tagFile = TagLib.File.Create(file);
                        track.Title = tagFile.Tag.Title;
                        track.Disc = tagFile.Tag.Disc;
                        track.Track = tagFile.Tag.Track;
                        track.Duration = tagFile.Properties.Duration;
                    }
                    else
                    {
                        track.Title = Path.GetFileNameWithoutExtension(file);
                    }
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[Analysis] TagLib error for {track.FileName}: {ex.Message}");
                }

                tracks.Add(track);
            }

            // Same ordering rule as the server, so a book reads the same way in both modes: disc and
            // track tags only when EVERY file carries one and no two claim the same slot, otherwise
            // the natural file name order.
            var everyFileHasTrack = tracks.Count > 0 && tracks.All(t => t.Track > 0);
            var slotsAreUnique = tracks.GroupBy(t => (t.Disc, t.Track)).All(g => g.Count() == 1);

            return everyFileHasTrack && slotsAreUnique
                ? tracks.OrderBy(t => t.Disc).ThenBy(t => t.Track).ThenBy(t => t.FileName, NaturalFileNameComparer.Instance).ToList()
                : tracks.OrderBy(t => t.FileName, NaturalFileNameComparer.Instance).ToList();
        }, cancellationToken);

    public Task<CoverCandidates> GetCoverCandidatesAsync(string absoluteFolder, CancellationToken cancellationToken = default)
        => Task.Run(() =>
        {
            var result = new CoverCandidates();
            if (!Directory.Exists(absoluteFolder)) return result;

            result.Images = Directory.GetFiles(absoluteFolder)
                .Where(f => !Path.GetFileName(f).StartsWith('.') && ImageExtensions.Contains(Path.GetExtension(f).ToLowerInvariant()))
                .OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase)
                .ToList();

            var embedded = ReadEmbedded(absoluteFolder);
            result.HasEmbedded = embedded != null;
            result.EmbeddedMimeType = embedded?.MimeType;
            return result;
        }, cancellationToken);

    public Task<byte[]?> GetEmbeddedCoverAsync(string absoluteFolder, CancellationToken cancellationToken = default)
        => Task.Run(() => ReadEmbedded(absoluteFolder)?.Data, cancellationToken);

    public async Task<byte[]?> ReadImageAsync(string absolutePath, CancellationToken cancellationToken = default)
    {
        try
        {
            return File.Exists(absolutePath) ? await File.ReadAllBytesAsync(absolutePath, cancellationToken) : null;
        }
        catch
        {
            return null;
        }
    }

    public async Task<string?> WriteTextFileAsync(string absolutePath, string content, CancellationToken cancellationToken = default)
    {
        try
        {
            var directory = Path.GetDirectoryName(absolutePath);
            if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);

            await File.WriteAllTextAsync(absolutePath, content, cancellationToken);
            return absolutePath;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[Analysis] Could not write {absolutePath}: {ex.Message}");
            return null;
        }
    }

    public Task<NfoMetadata?> ReadId3MetadataAsync(string absoluteFolder, CancellationToken cancellationToken = default)
        => Task.Run(() => importService.ReadId3Metadata(absoluteFolder), cancellationToken);

    public Task<string?> GetPlaybackUrlAsync(string absolutePath, CancellationToken cancellationToken = default)
        => Task.FromResult<string?>(audioServer.GetStreamUrl(absolutePath));

    public Task<(int Written, List<string> Errors)> WriteTrackTitlesAsync(IReadOnlyList<(string AbsolutePath, string Title)> titles, CancellationToken cancellationToken = default)
        => Task.Run(() =>
        {
            var written = 0;
            var errors = new List<string>();

            foreach (var (path, title) in titles)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (string.IsNullOrWhiteSpace(title)) continue;

                try
                {
                    using var tagFile = TagLib.File.Create(path);
                    tagFile.Tag.Title = title;
                    tagFile.Save();
                    written++;
                }
                catch (Exception ex)
                {
                    errors.Add($"{Path.GetFileName(path)}: {ex.Message}");
                }
            }

            return (written, errors);
        }, cancellationToken);

    private static (byte[] Data, string MimeType)? ReadEmbedded(string folder)
    {
        try
        {
            if (!Directory.Exists(folder)) return null;

            var audio = Directory.GetFiles(folder)
                .FirstOrDefault(f => EmbeddedCoverExtensions.Contains(Path.GetExtension(f).ToLowerInvariant()));
            if (audio == null) return null;

            using var tagFile = TagLib.File.Create(audio);
            var picture = tagFile.Tag.Pictures.FirstOrDefault();
            return picture?.Data?.Count > 0
                ? (picture.Data.Data, string.IsNullOrEmpty(picture.MimeType) ? "image/jpeg" : picture.MimeType)
                : null;
        }
        catch
        {
            return null;
        }
    }
}
