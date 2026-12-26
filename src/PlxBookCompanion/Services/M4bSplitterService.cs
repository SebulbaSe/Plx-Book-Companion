using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace PlxBookCompanion.Services;

/// <summary>
/// Service for splitting M4B audiobook files into individual MP3 chapters.
/// Requires ffmpeg and ffprobe to be installed on the system.
/// </summary>
public class M4bSplitterService(LogService logger)
{
    private static readonly string[] FfmpegPaths = new[]
    {
        "/opt/homebrew/bin/ffmpeg",      // Homebrew on Apple Silicon
        "/usr/local/bin/ffmpeg",          // Homebrew on Intel Mac
        "/usr/bin/ffmpeg",                // System install
        "ffmpeg"                          // PATH
    };

    private static readonly string[] FfprobePaths = new[]
    {
        "/opt/homebrew/bin/ffprobe",
        "/usr/local/bin/ffprobe",
        "/usr/bin/ffprobe",
        "ffprobe"
    };

    private string? _ffmpegPath;
    private string? _ffprobePath;

    public bool IsAvailable => FindFfmpeg() != null && FindFfprobe() != null;

    private void Log(string message) => logger.Info("Split", message);
    private void LogError(string message, Exception? ex = null) => logger.Error("Split", message, ex);

    /// <summary>
    /// Supported audio file extensions for chapter detection
    /// </summary>
    public static readonly string[] SupportedExtensions = { ".m4b", ".m4a", ".mp3", ".m4p", ".aax" };

    /// <summary>
    /// Check if a file has a supported extension for splitting
    /// </summary>
    /// <summary>The bitrate a split never exceeds. Speech does not gain from more; the downgrade button uses the same figure.</summary>
    public const int TargetBitrateKbps = 128;

    /// <summary>
    /// ffmpeg audio codec arguments for cutting <paramref name="sourcePath"/>: a stream copy when the
    /// source is already an mp3 at or under the target, otherwise an mp3 encode at min(source, target).
    /// An unknown source bitrate (0) encodes at the target.
    /// </summary>
    public static string ChooseAudioCodecArgs(string sourcePath, int sourceBitrateKbps)
    {
        var isMp3 = sourcePath.EndsWith(".mp3", StringComparison.OrdinalIgnoreCase);
        if (isMp3 && sourceBitrateKbps > 0 && sourceBitrateKbps <= TargetBitrateKbps)
            return "-c:a copy";

        var target = sourceBitrateKbps > 0 ? Math.Min(sourceBitrateKbps, TargetBitrateKbps) : TargetBitrateKbps;
        return $"-c:a libmp3lame -b:a {target}k";
    }

    public static bool IsSupportedFile(string filePath) =>
        SupportedExtensions.Contains(Path.GetExtension(filePath).ToLowerInvariant());

    /// <summary>
    /// Check if a file has embedded chapters (supports M4B, MP3, and other audio formats)
    /// </summary>
    public async Task<M4bChapterInfo?> GetChapterInfoAsync(string filePath)
    {
        if (!File.Exists(filePath))
            return null;

        var ext = Path.GetExtension(filePath).ToLowerInvariant();
        if (!SupportedExtensions.Contains(ext))
            return null;

        var ffprobe = FindFfprobe();
        if (ffprobe == null)
            return null;

        try
        {
            // Get chapters and metadata from ffprobe
            var startInfo = new ProcessStartInfo
            {
                FileName = ffprobe,
                Arguments = $"-i \"{filePath}\" -print_format json -show_chapters -show_format -v quiet",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };

            using var process = Process.Start(startInfo);
            if (process == null)
                return null;

            var output = await process.StandardOutput.ReadToEndAsync();
            await process.WaitForExitAsync();

            if (string.IsNullOrEmpty(output))
                return null;

            var json = JsonDocument.Parse(output);
            var root = json.RootElement;

            // Get chapters
            var chapters = new List<ChapterInfo>();
            if (root.TryGetProperty("chapters", out var chaptersElement))
            {
                foreach (var chapter in chaptersElement.EnumerateArray())
                {
                    var chapterInfo = new ChapterInfo
                    {
                        StartTime = chapter.GetProperty("start_time").GetString() ?? "0",
                        EndTime = chapter.GetProperty("end_time").GetString() ?? "0"
                    };

                    if (chapter.TryGetProperty("tags", out var tags))
                    {
                        if (tags.TryGetProperty("title", out var title))
                            chapterInfo.Title = title.GetString();
                    }

                    chapters.Add(chapterInfo);
                }
            }

            // Get metadata from format tags (even if no chapters)
            var result = new M4bChapterInfo
            {
                FilePath = filePath,
                Chapters = chapters
            };

            if (root.TryGetProperty("format", out var format))
            {
                if (format.TryGetProperty("bit_rate", out var bitRateElement)
                    && int.TryParse(bitRateElement.GetString(), out var bitRateBps))
                {
                    result.BitRateKbps = bitRateBps / 1000;
                }

                if (format.TryGetProperty("size", out var sizeElement)
                    && long.TryParse(sizeElement.GetString(), out var sizeBytes))
                {
                    result.FileSizeBytes = sizeBytes;
                }

                if (format.TryGetProperty("duration", out var durationElement))
                {
                    if (double.TryParse(durationElement.GetString(), System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture, out var duration))
                    {
                        result.DurationSeconds = duration;
                    }
                }

                if (format.TryGetProperty("tags", out var tags))
                {
                    if (tags.TryGetProperty("title", out var title))
                        result.Title = title.GetString();
                    if (tags.TryGetProperty("artist", out var artist))
                        result.Artist = artist.GetString();
                    if (tags.TryGetProperty("album", out var album))
                        result.Album = album.GetString();
                    if (tags.TryGetProperty("album_artist", out var albumArtist))
                        result.AlbumArtist = albumArtist.GetString();
                    if (tags.TryGetProperty("composer", out var composer))
                        result.Composer = composer.GetString(); // Often used for narrator
                    if (tags.TryGetProperty("genre", out var genre))
                        result.Genre = genre.GetString();
                    if (tags.TryGetProperty("date", out var date))
                        result.Year = date.GetString();
                    if (tags.TryGetProperty("comment", out var comment))
                        result.Comment = comment.GetString();
                }
            }

            return result;
        }
        catch (Exception ex)
        {
            Log($"Error getting chapter info: {ex.Message}");
            return null;
        }
    }

    /// <summary>
    /// Split an M4B file into MP3 chapters
    /// </summary>
    /// <param name="books">
    /// From <see cref="BookBoundaryDetector"/>: when the file is a box set with more than one book, each
    /// book's tracks go into their own subfolder ("{title} - Book 01"), numbered from 1 within the book,
    /// tagged with a per-book album and disc = book number. Null or a single segment = flat split.
    /// </param>
    public async Task<SplitResult> SplitToMp3Async(
        M4bChapterInfo chapterInfo,
        IProgress<SplitProgress>? progress = null,
        CancellationToken cancellationToken = default,
        IReadOnlyList<BookSegment>? books = null)
    {
        var ffmpeg = FindFfmpeg();
        if (ffmpeg == null)
            return new SplitResult { Success = false, Error = "ffmpeg not found. Install with: brew install ffmpeg" };

        var sourceDir = Path.GetDirectoryName(chapterInfo.FilePath) ?? "";
        var sourceFileName = Path.GetFileNameWithoutExtension(chapterInfo.FilePath);

        // Never raise the bitrate. An mp3 at or under the target is cut with a stream copy - no
        // decode, no second lossy encode, seconds instead of minutes. An mp3 above the target, and
        // every m4b (the format has to change), is encoded at min(source, target). Same rule as the
        // time split; the chapter split used to encode everything at -q:a 2, which turned a 64 kbps
        // book into ~190 kbps of no extra information.
        var audioCodecArgs = ChooseAudioCodecArgs(chapterInfo.FilePath, chapterInfo.BitRateKbps);
        var copyingStream = audioCodecArgs.Contains("copy");
        var outputFiles = new List<string>();
        string? extractedCoverPath = null;
        var perBook = books is { Count: > 1 } ? books : null;
        var baseTitle = SanitizeFileName(chapterInfo.Title ?? chapterInfo.Album ?? sourceFileName);
        using var _sleepInhibitor = new SleepInhibitor("PlxBookCompanion: splitting audiobook chapters");

        try
        {
            // Report initial progress (0/N) before starting
            progress?.Report(new SplitProgress
            {
                CurrentChapter = 0,
                TotalChapters = chapterInfo.Chapters.Count,
                CurrentTitle = "Starting...",
                PercentComplete = 0
            });

            // Check cover art source once before the loop
            var hasEmbeddedCover = await HasCoverArtAsync(chapterInfo.FilePath);
            var folderJpgPath = Path.Combine(sourceDir, "folder.jpg");
            var hasFolderJpg = File.Exists(folderJpgPath);

            // Extract embedded cover to temp file. Some MP3s have mis-tagged cover
            // streams (e.g. declared PNG but actually JPEG) which break in-place
            // `-c:v copy` muxing with "dimensions not set". Extracting first
            // normalizes the cover and lets us treat it as an external input.
            if (hasEmbeddedCover && !hasFolderJpg)
            {
                extractedCoverPath = await ExtractEmbeddedCoverAsync(ffmpeg, chapterInfo.FilePath, cancellationToken);
                if (extractedCoverPath == null)
                    Log("Embedded cover extraction failed (likely mis-tagged stream); proceeding without cover");
            }

            Log($"Cover art: embedded={hasEmbeddedCover}, extracted={extractedCoverPath != null}, folder.jpg={hasFolderJpg}");

            for (int i = 0; i < chapterInfo.Chapters.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var chapter = chapterInfo.Chapters[i];
                var trackNumber = i + 1;

                // Box set: this chapter's book decides folder, track number, album and disc
                var book = perBook?.FirstOrDefault(b => b.Contains(i)) ?? perBook?[^1];
                var bookTrackNumber = book != null ? i - book.StartIndex + 1 : trackNumber;
                // With the real title known (from the series catalogue) the album tag becomes that title,
                // which is what Prepare Book searches on - so the book is found without retagging.
                var knownTitle = string.IsNullOrWhiteSpace(book?.Title) ? null : SanitizeFileName(book!.Title!.Trim());
                var bookAlbum = book != null
                    ? (book.Title?.Trim() is { Length: > 0 } t ? t : $"{chapterInfo.Album ?? chapterInfo.Title ?? sourceFileName} - Book {book.Number}")
                    : null;
                var outputDir = book != null
                    ? Path.Combine(sourceDir, knownTitle != null ? $"{baseTitle} - Book {book.Number:D2} - {knownTitle}" : $"{baseTitle} - Book {book.Number:D2}")
                    : sourceDir;
                if (book != null && !Directory.Exists(outputDir))
                    Directory.CreateDirectory(outputDir);

                var trackTitle = $"Track {bookTrackNumber:D3}";

                // Skip zero/near-zero-duration chapters (some MP3 files end with a phantom marker chapter)
                if (double.TryParse(chapter.StartTime, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var chStart)
                    && double.TryParse(chapter.EndTime, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var chEnd)
                    && chEnd - chStart < 0.5)
                {
                    Log($"Skipping chapter {trackNumber} (duration {chEnd - chStart:F3}s)");
                    continue;
                }

                // Create output filename: "title - Track XXX - author.mp3"
                var bookTitle = book != null
                    ? (knownTitle ?? $"{baseTitle} Book {book.Number}")
                    : SanitizeFileName(chapterInfo.Album ?? chapterInfo.Title ?? "Audiobook");
                var author = SanitizeFileName(GetAuthorForFileName(chapterInfo));
                var outputPath = Path.Combine(outputDir, EnsureFileNameLength($"{bookTitle} - {trackTitle} - {author}.mp3"));

                // An existing file with this name can only come from an earlier run of the same split
                // (track numbers are unique), so overwrite it instead of piling up "(1)" duplicates —
                // that is what makes a cancelled split resumable by simply running it again.
                if (File.Exists(outputPath))
                    Log($"Overwriting {Path.GetFileName(outputPath)} from an earlier run");

                // Build ffmpeg command with metadata
                var metadataArgs = book != null
                    ? BuildMetadataArgs(chapterInfo, bookTrackNumber, trackTitle, book.ChapterCount, albumOverride: bookAlbum, disc: $"{book.Number}/{perBook!.Count}")
                    : BuildMetadataArgs(chapterInfo, trackNumber, trackTitle);

                // Build cover art arguments
                string coverInputArgs;
                string coverMapArgs;

                if (extractedCoverPath != null)
                {
                    coverInputArgs = $"-i \"{extractedCoverPath}\" ";
                    coverMapArgs = "-map 0:a -map 1:v -c:v copy -disposition:v attached_pic ";
                }
                else if (hasFolderJpg)
                {
                    // Use folder.jpg as cover art
                    coverInputArgs = $"-i \"{folderJpgPath}\" ";
                    coverMapArgs = "-map 0:a -map 1:v -c:v copy -disposition:v attached_pic ";
                }
                else
                {
                    // No cover art available — drop video stream entirely so a
                    // broken embedded cover doesn't poison the output.
                    coverInputArgs = "";
                    coverMapArgs = "-map 0:a ";
                }

                // Seek on the INPUT side (-ss before -i): ffmpeg then jumps to the chapter through the
                // container index and decodes only the chapter itself. As an output option it decoded the
                // whole file from the start for every chapter, which makes long box sets very slow. Input seeking resets timestamps,
                // so the end is given as a duration (-t), not an absolute -to.
                double startSeconds = 0, endSeconds = 0;
                var canInputSeek = double.TryParse(chapter.StartTime, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out startSeconds)
                    && double.TryParse(chapter.EndTime, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out endSeconds)
                    && endSeconds > startSeconds;
                // A stream copy must seek on the output side, as the time split already does.
                var useInputSeek = canInputSeek && !copyingStream;

                // Two ways to cut the chapter:
                //  - input seek (-ss before -i): jumps straight to the chapter by position, seconds per chapter.
                //  - output seek (-ss after -i): decodes from the start and discards, slow but immune to a
                //    damaged stream — an mp3 whose frame structure is broken part-way can't be seeked into
                //    after the damage (ffmpeg says "decode error rate 1"), yet decodes fine when read straight through.
                string BuildArgs(bool inputSeek)
                {
                    var seekArgs = inputSeek ? $"-ss {chapter.StartTime} " : "";
                    var rangeArgs = inputSeek
                        ? $"-t {(endSeconds - startSeconds).ToString("F3", System.Globalization.CultureInfo.InvariantCulture)} "
                        : $"-ss {chapter.StartTime} -to {chapter.EndTime} ";
                    return $"{seekArgs}" +
                           $"-i \"{chapterInfo.FilePath}\" " +
                           $"{coverInputArgs}" +
                           $"{rangeArgs}" +
                           $"{coverMapArgs}" +
                           $"{audioCodecArgs} " +
                           $"{metadataArgs} " +
                           $"-y \"{outputPath}\"";
                }

                Log($"Extracting chapter {trackNumber}/{chapterInfo.Chapters.Count}: {trackTitle}");

                var (exitCode, error) = await RunFfmpegAsync(ffmpeg, BuildArgs(useInputSeek), cancellationToken);
                if (exitCode != 0 && useInputSeek)
                {
                    Log($"Chapter {trackNumber}: input seek failed, retrying with output seek (slow path). ffmpeg said: {LastLines(error, 3)}");
                    (exitCode, error) = await RunFfmpegAsync(ffmpeg, BuildArgs(inputSeek: false), cancellationToken);
                }

                if (exitCode != 0)
                {
                    Log($"ffmpeg error: {error}");
                    return new SplitResult
                    {
                        Success = false,
                        Error = $"ffmpeg failed for chapter {trackNumber}: {LastLines(error, 8)}"
                    };
                }

                outputFiles.Add(outputPath);

                // Report progress AFTER chapter is completed
                progress?.Report(new SplitProgress
                {
                    CurrentChapter = trackNumber,  // Number of completed chapters
                    TotalChapters = chapterInfo.Chapters.Count,
                    CurrentTitle = trackTitle,
                    PercentComplete = (double)trackNumber / chapterInfo.Chapters.Count * 100
                });
            }

            progress?.Report(new SplitProgress
            {
                CurrentChapter = chapterInfo.Chapters.Count,
                TotalChapters = chapterInfo.Chapters.Count,
                CurrentTitle = "Complete",
                PercentComplete = 100
            });

            if (extractedCoverPath != null && File.Exists(extractedCoverPath))
                try { File.Delete(extractedCoverPath); } catch { }

            return new SplitResult
            {
                Success = true,
                OutputFiles = outputFiles
            };
        }
        catch (OperationCanceledException)
        {
            if (extractedCoverPath != null && File.Exists(extractedCoverPath))
                try { File.Delete(extractedCoverPath); } catch { }
            // Clean up partially created files
            foreach (var file in outputFiles)
            {
                try { File.Delete(file); } catch { }
            }
            return new SplitResult { Success = false, Error = "Operation cancelled" };
        }
        catch (Exception ex)
        {
            if (extractedCoverPath != null && File.Exists(extractedCoverPath))
                try { File.Delete(extractedCoverPath); } catch { }
            Log($"Error: {ex.Message}");
            return new SplitResult { Success = false, Error = ex.Message };
        }
    }

    /// <summary>
    /// Detect silence points in an audio file using ffmpeg silencedetect filter.
    /// Returns a list of timestamps (in seconds) where silence ends.
    /// </summary>
    public async Task<List<double>> DetectSilencePointsAsync(string filePath, CancellationToken cancellationToken = default)
    {
        var ffmpeg = FindFfmpeg();
        if (ffmpeg == null)
            return new List<double>();

        var silencePoints = new List<double>();

        try
        {
            // Use silencedetect filter: noise=-30dB for speech, d=0.3s minimum silence duration
            var args = $"-i \"{filePath}\" -af silencedetect=noise=-30dB:d=0.3 -f null -";

            var startInfo = new ProcessStartInfo
            {
                FileName = ffmpeg,
                Arguments = args,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };

            using var process = Process.Start(startInfo);
            if (process == null)
                return silencePoints;

            // silencedetect outputs to stderr
            var stderr = await process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync(cancellationToken);

            // Parse silence_end timestamps from output
            // Format: [silencedetect @ 0x...] silence_end: 123.456 | silence_duration: 0.789
            var regex = new Regex(@"silence_end:\s*([\d.]+)");
            foreach (Match match in regex.Matches(stderr))
            {
                if (double.TryParse(match.Groups[1].Value, System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out var timestamp))
                {
                    silencePoints.Add(timestamp);
                }
            }

            Log($"Detected {silencePoints.Count} silence points in {Path.GetFileName(filePath)}");
        }
        catch (Exception ex)
        {
            LogError("Error detecting silence", ex);
        }

        return silencePoints;
    }

    /// <summary>
    /// Split an audio file by time intervals, snapping to nearest silence.
    /// </summary>
    public async Task<SplitResult> SplitByTimeAsync(
        M4bChapterInfo fileInfo,
        int intervalMinutes,
        IProgress<SplitProgress>? progress = null,
        CancellationToken cancellationToken = default,
        int trackOffset = 0,
        int totalTracksOverride = 0,
        bool moveOriginalToSubfolder = true,
        string? outputBaseName = null)
    {
        var ffmpeg = FindFfmpeg();
        if (ffmpeg == null)
            return new SplitResult { Success = false, Error = "ffmpeg not found. Install with: brew install ffmpeg" };

        if (fileInfo.DurationSeconds <= 0)
            return new SplitResult { Success = false, Error = "Could not determine file duration" };

        var sourceDir = Path.GetDirectoryName(fileInfo.FilePath) ?? "";
        var outputFiles = new List<string>();
        using var _sleepInhibitor = new SleepInhibitor("PlxBookCompanion: time-based splitting");

        // Detect source bitrate to avoid inflating file size
        var ffprobe = FindFfprobe();
        int sourceBitrateKbps = 0;
        if (ffprobe != null)
        {
            sourceBitrateKbps = await GetFileBitrateAsync(ffprobe, fileInfo.FilePath);
            Log($"Source bitrate: {sourceBitrateKbps} kbps");
        }

        string? extractedCoverPath = null;
        try
        {
            progress?.Report(new SplitProgress
            {
                CurrentChapter = 0,
                TotalChapters = 0,
                CurrentTitle = "Detecting silence...",
                PercentComplete = 0
            });

            // Step 1: Detect silence points
            var silencePoints = await DetectSilencePointsAsync(fileInfo.FilePath, cancellationToken);

            // Step 2: Calculate split points
            var intervalSeconds = intervalMinutes * 60.0;
            var totalDuration = fileInfo.DurationSeconds;
            var splitPoints = new List<double>();

            for (double target = intervalSeconds; target < totalDuration - 60; target += intervalSeconds)
            {
                // Find the silence point closest to the target, within ±60s window
                double bestPoint = target;
                double bestDistance = double.MaxValue;

                foreach (var sp in silencePoints)
                {
                    var distance = Math.Abs(sp - target);
                    if (distance < bestDistance && distance <= 60)
                    {
                        bestDistance = distance;
                        bestPoint = sp;
                    }
                }

                splitPoints.Add(bestPoint);
                Log($"Split point: target={target:F1}s, actual={bestPoint:F1}s (delta={bestPoint - target:F1}s)");
            }

            var totalSegments = splitPoints.Count + 1;

            progress?.Report(new SplitProgress
            {
                CurrentChapter = 0,
                TotalChapters = totalSegments,
                CurrentTitle = "Starting split...",
                PercentComplete = 0
            });

            string originalBaseName;
            if (moveOriginalToSubfolder)
            {
                // Move original file to 'original/' subdirectory before splitting
                var originalDir = Path.Combine(sourceDir, "original");
                System.IO.Directory.CreateDirectory(originalDir);
                var originalFileName = Path.GetFileName(fileInfo.FilePath);
                var movedFilePath = Path.Combine(originalDir, originalFileName);
                if (!File.Exists(movedFilePath))
                {
                    File.Move(fileInfo.FilePath, movedFilePath);
                    Log($"Moved original to: {movedFilePath}");
                }
                else
                {
                    // Already moved (retry scenario) — just use the moved path
                    if (File.Exists(fileInfo.FilePath))
                        File.Move(fileInfo.FilePath, movedFilePath, overwrite: true);
                }
                // Update fileInfo path to point to moved file
                originalBaseName = Path.GetFileNameWithoutExtension(originalFileName);
                fileInfo.FilePath = movedFilePath;
            }
            else
            {
                // Caller has already prepared the source file path (e.g. renamed to *.splitting.tmp).
                // Derive output basename from caller-provided override, falling back to the source filename.
                originalBaseName = outputBaseName
                    ?? Path.GetFileNameWithoutExtension(Path.GetFileName(fileInfo.FilePath));
            }

            // Check cover art source — extract embedded cover to temp file to avoid
            // ffmpeg issues with -map 0:v? during segment splitting (ffmpeg 8.x bug)
            var hasEmbeddedCover = await HasCoverArtAsync(fileInfo.FilePath);
            var folderJpgPath = Path.Combine(sourceDir, "folder.jpg");
            var hasFolderJpg = File.Exists(folderJpgPath);
            if (hasEmbeddedCover && !hasFolderJpg)
            {
                extractedCoverPath = await ExtractEmbeddedCoverAsync(ffmpeg, fileInfo.FilePath, cancellationToken);
            }

            // Step 3: Split the file
            for (int i = 0; i < totalSegments; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var localTrackNumber = i + 1;
                var globalTrackNumber = trackOffset + localTrackNumber;
                var trackTitle = $"Part {globalTrackNumber:D3}";
                var startTime = i == 0 ? 0.0 : splitPoints[i - 1];
                var endTime = i < splitPoints.Count ? splitPoints[i] : totalDuration;

                // Name output files based on original filename: "OriginalName-001.mp3", "OriginalName-002.mp3", etc.
                var outputPath = Path.Combine(sourceDir, $"{originalBaseName}-{localTrackNumber:D3}.mp3");

                // Build metadata — use global track number and total if provided
                var totalForMetadata = totalTracksOverride > 0 ? totalTracksOverride : totalSegments;
                var metadataArgs = BuildMetadataArgs(fileInfo, globalTrackNumber, trackTitle, totalForMetadata);

                // Build cover art arguments
                string coverInputArgs;
                string coverMapArgs;

                if (extractedCoverPath != null)
                {
                    coverInputArgs = $"-i \"{extractedCoverPath}\" ";
                    coverMapArgs = "-map 0:a -map 1:v -c:v copy -disposition:v attached_pic ";
                }
                else if (hasFolderJpg)
                {
                    coverInputArgs = $"-i \"{folderJpgPath}\" ";
                    coverMapArgs = "-map 0:a -map 1:v -c:v copy -disposition:v attached_pic ";
                }
                else
                {
                    coverInputArgs = "";
                    coverMapArgs = "";
                }

                var startTimeStr = startTime.ToString("F3", System.Globalization.CultureInfo.InvariantCulture);
                var endTimeStr = endTime.ToString("F3", System.Globalization.CultureInfo.InvariantCulture);

                // Use stream copy for MP3 sources (avoids libmp3lame frame padding bug in ffmpeg 8.x)
                // Re-encode only if source bitrate exceeds 128 kbps
                var isMp3Source = fileInfo.FilePath.EndsWith(".mp3", StringComparison.OrdinalIgnoreCase);
                var needsReencode = !isMp3Source || (sourceBitrateKbps > 128);
                string audioCodecArgs;
                if (needsReencode)
                {
                    var targetBitrate = sourceBitrateKbps > 0 ? Math.Min(sourceBitrateKbps, 128) : 128;
                    audioCodecArgs = $"-c:a libmp3lame -b:a {targetBitrate}k";
                }
                else
                {
                    audioCodecArgs = "-c:a copy";
                }

                var durationSeconds = endTime - startTime;
                var durationStr = durationSeconds.ToString("F3", System.Globalization.CultureInfo.InvariantCulture);
                string args;
                if (needsReencode)
                {
                    // Input seeking for re-encode (more efficient)
                    args = $"-ss {startTimeStr} -i \"{fileInfo.FilePath}\" " +
                           $"{coverInputArgs}" +
                           $"-t {durationStr} " +
                           $"{coverMapArgs}" +
                           $"{audioCodecArgs} " +
                           $"{metadataArgs} " +
                           $"-y \"{outputPath}\"";
                }
                else
                {
                    // Output seeking for stream copy (required for -c:a copy)
                    args = $"-i \"{fileInfo.FilePath}\" " +
                           $"{coverInputArgs}" +
                           $"-ss {startTimeStr} -t {durationStr} " +
                           $"{coverMapArgs}" +
                           $"{audioCodecArgs} " +
                           $"{metadataArgs} " +
                           $"-y \"{outputPath}\"";
                }

                Log($"Extracting segment {localTrackNumber}/{totalSegments} (global track {globalTrackNumber}): {startTimeStr}s - {endTimeStr}s");

                var startInfo = new ProcessStartInfo
                {
                    FileName = ffmpeg,
                    Arguments = args,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };

                using var process = Process.Start(startInfo);
                if (process == null)
                {
                    return new SplitResult
                    {
                        Success = false,
                        Error = $"Failed to start ffmpeg for segment {localTrackNumber}"
                    };
                }

                var (stdoutTask, stderrTask) = DrainOutput(process);
                await process.WaitForExitAsync(cancellationToken);
                await Task.WhenAll(stdoutTask, stderrTask);

                if (process.ExitCode != 0)
                {
                    var error = stderrTask.Result;
                    LogError($"ffmpeg failed for segment {localTrackNumber}: {error}");
                    return new SplitResult
                    {
                        Success = false,
                        Error = $"ffmpeg failed for segment {localTrackNumber}: {error}"
                    };
                }

                outputFiles.Add(outputPath);

                progress?.Report(new SplitProgress
                {
                    CurrentChapter = localTrackNumber,
                    TotalChapters = totalSegments,
                    CurrentTitle = trackTitle,
                    PercentComplete = (double)localTrackNumber / totalSegments * 100
                });
            }

            progress?.Report(new SplitProgress
            {
                CurrentChapter = totalSegments,
                TotalChapters = totalSegments,
                CurrentTitle = "Complete",
                PercentComplete = 100
            });

            // Cleanup temp cover
            if (extractedCoverPath != null && File.Exists(extractedCoverPath))
                try { File.Delete(extractedCoverPath); } catch { }

            return new SplitResult
            {
                Success = true,
                OutputFiles = outputFiles
            };
        }
        catch (OperationCanceledException)
        {
            if (extractedCoverPath != null && File.Exists(extractedCoverPath))
                try { File.Delete(extractedCoverPath); } catch { }
            foreach (var file in outputFiles)
            {
                try { File.Delete(file); } catch { }
            }
            return new SplitResult { Success = false, Error = "Operation cancelled" };
        }
        catch (Exception ex)
        {
            LogError("Split failed", ex);
            return new SplitResult { Success = false, Error = ex.Message };
        }
    }

    private string BuildMetadataArgs(M4bChapterInfo info, int trackNumber, string trackTitle, int totalTracks, string? albumOverride = null, string? disc = null)
    {
        var args = new List<string>();

        args.Add($"-metadata title=\"{EscapeMetadata(trackTitle)}\"");
        args.Add($"-metadata track=\"{trackNumber}/{totalTracks}\"");
        if (!string.IsNullOrEmpty(disc))
            args.Add($"-metadata disc=\"{disc}\"");

        var album = albumOverride ?? info.Album;
        if (!string.IsNullOrEmpty(album))
            args.Add($"-metadata album=\"{EscapeMetadata(album)}\"");
        else if (!string.IsNullOrEmpty(info.Title))
            args.Add($"-metadata album=\"{EscapeMetadata(info.Title)}\"");

        if (!string.IsNullOrEmpty(info.AlbumArtist))
            args.Add($"-metadata artist=\"{EscapeMetadata(info.AlbumArtist)}\"");
        else if (!string.IsNullOrEmpty(info.Artist))
            args.Add($"-metadata artist=\"{EscapeMetadata(info.Artist)}\"");

        if (!string.IsNullOrEmpty(info.AlbumArtist))
            args.Add($"-metadata album_artist=\"{EscapeMetadata(info.AlbumArtist)}\"");

        if (!string.IsNullOrEmpty(info.Composer))
            args.Add($"-metadata composer=\"{EscapeMetadata(info.Composer)}\"");

        if (!string.IsNullOrEmpty(info.Genre))
            args.Add($"-metadata genre=\"{EscapeMetadata(info.Genre)}\"");

        if (!string.IsNullOrEmpty(info.Year))
            args.Add($"-metadata date=\"{EscapeMetadata(info.Year)}\"");

        return string.Join(" ", args);
    }

    private string BuildMetadataArgs(M4bChapterInfo info, int trackNumber, string trackTitle)
    {
        var args = new List<string>();

        // Title = "Track XX"
        args.Add($"-metadata title=\"{EscapeMetadata(trackTitle)}\"");

        // Track number
        args.Add($"-metadata track=\"{trackNumber}/{info.Chapters.Count}\"");

        // Album = original title or album
        if (!string.IsNullOrEmpty(info.Album))
            args.Add($"-metadata album=\"{EscapeMetadata(info.Album)}\"");
        else if (!string.IsNullOrEmpty(info.Title))
            args.Add($"-metadata album=\"{EscapeMetadata(info.Title)}\"");

        // Artist = album artist or artist
        if (!string.IsNullOrEmpty(info.AlbumArtist))
            args.Add($"-metadata artist=\"{EscapeMetadata(info.AlbumArtist)}\"");
        else if (!string.IsNullOrEmpty(info.Artist))
            args.Add($"-metadata artist=\"{EscapeMetadata(info.Artist)}\"");

        // Album artist
        if (!string.IsNullOrEmpty(info.AlbumArtist))
            args.Add($"-metadata album_artist=\"{EscapeMetadata(info.AlbumArtist)}\"");

        // Composer (often narrator)
        if (!string.IsNullOrEmpty(info.Composer))
            args.Add($"-metadata composer=\"{EscapeMetadata(info.Composer)}\"");

        // Genre
        if (!string.IsNullOrEmpty(info.Genre))
            args.Add($"-metadata genre=\"{EscapeMetadata(info.Genre)}\"");

        // Year
        if (!string.IsNullOrEmpty(info.Year))
            args.Add($"-metadata date=\"{EscapeMetadata(info.Year)}\"");

        return string.Join(" ", args);
    }

    /// <summary>
    /// Start reading a process's redirected stdout and stderr right away. A redirected pipe nobody reads
    /// fills after 64 kB and the child blocks on its next write — for ffmpeg that is the input dump
    /// (every chapter is listed) or the progress lines of a long encode — and WaitForExit then never
    /// returns. Call this before waiting for exit; both streams must be redirected.
    /// </summary>
    /// <summary>Run ffmpeg to completion with both pipes drained; returns exit code and stderr (-1 if it could not start).</summary>
    private static async Task<(int ExitCode, string StdErr)> RunFfmpegAsync(string ffmpeg, string args, CancellationToken cancellationToken)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = ffmpeg,
            Arguments = args,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        using var process = Process.Start(startInfo);
        if (process == null)
            return (-1, "Failed to start ffmpeg");

        var (stdoutTask, stderrTask) = DrainOutput(process);
        await process.WaitForExitAsync(cancellationToken);
        await Task.WhenAll(stdoutTask, stderrTask);
        return (process.ExitCode, stderrTask.Result);
    }

    /// <summary>The tail of ffmpeg's stderr — the banner and input dump above it are noise in an error message.</summary>
    private static string LastLines(string text, int count)
    {
        var lines = text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return string.Join("\n", lines.Skip(Math.Max(0, lines.Length - count)));
    }

    private static (Task<string> StdOut, Task<string> StdErr) DrainOutput(Process process) =>
        (process.StandardOutput.ReadToEndAsync(), process.StandardError.ReadToEndAsync());

    /// <summary>
    /// Extract embedded cover art to a temp .jpg file. Returns the path on success,
    /// or null if extraction fails (e.g. mis-tagged cover stream where the codec
    /// label doesn't match the data). Caller is responsible for deleting the file.
    /// </summary>
    private async Task<string?> ExtractEmbeddedCoverAsync(string ffmpeg, string filePath, CancellationToken cancellationToken)
    {
        var tempPath = Path.Combine(Path.GetTempPath(), $"cover_{Guid.NewGuid()}.jpg");
        var args = $"-i \"{filePath}\" -an -vcodec copy -y \"{tempPath}\"";
        var startInfo = new ProcessStartInfo
        {
            FileName = ffmpeg,
            Arguments = args,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        try
        {
            using var process = Process.Start(startInfo);
            if (process == null) return null;
            // Drain both pipes while waiting: ffmpeg dumps the whole input description to stderr before it
            // writes anything (a 464-chapter box set ≈ 118 kB), so an unread 64 kB pipe would block it forever.
            var (stdoutTask, stderrTask) = DrainOutput(process);
            await process.WaitForExitAsync(cancellationToken);
            await Task.WhenAll(stdoutTask, stderrTask);
            if (process.ExitCode == 0 && File.Exists(tempPath) && new FileInfo(tempPath).Length > 0)
            {
                Log($"Extracted cover art to temp file");
                return tempPath;
            }
            if (File.Exists(tempPath)) try { File.Delete(tempPath); } catch { }
            return null;
        }
        catch
        {
            if (File.Exists(tempPath)) try { File.Delete(tempPath); } catch { }
            return null;
        }
    }

    /// <summary>
    /// Check if a file has embedded cover art (video stream)
    /// </summary>
    private async Task<bool> HasCoverArtAsync(string filePath)
    {
        var ffprobe = FindFfprobe();
        if (ffprobe == null) return false;

        try
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = ffprobe,
                Arguments = $"-v quiet -select_streams v -show_entries stream=codec_type -of csv=p=0 \"{filePath}\"",
                RedirectStandardOutput = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };

            using var process = Process.Start(startInfo);
            if (process == null) return false;

            var output = await process.StandardOutput.ReadToEndAsync();
            await process.WaitForExitAsync();

            return !string.IsNullOrWhiteSpace(output);
        }
        catch
        {
            return false;
        }
    }

    private static string EscapeMetadata(string value)
    {
        // Escape quotes and backslashes for ffmpeg metadata
        return value.Replace("\\", "\\\\").Replace("\"", "\\\"");
    }

    private static string SanitizeFileName(string fileName)
    {
        // Remove invalid filename characters
        var invalid = Path.GetInvalidFileNameChars();
        var sanitized = new string(fileName.Where(c => !invalid.Contains(c)).ToArray());
        return sanitized.Trim();
    }

    private static string GetAuthorForFileName(M4bChapterInfo info)
    {
        // For audiobooks: `artist` is usually the author, `album_artist` is the narrator/cast.
        // Prefer Artist; fall back to AlbumArtist only if Artist is empty.
        var chosen = !string.IsNullOrWhiteSpace(info.Artist)
            ? info.Artist
            : info.AlbumArtist ?? "";

        if (string.IsNullOrWhiteSpace(chosen)) return "Unknown";

        // Take only the first comma-separated entry (handles "Author, Narrator1, Narrator2…")
        var commaIdx = chosen.IndexOf(',');
        if (commaIdx > 0) chosen = chosen.Substring(0, commaIdx);

        return chosen.Trim();
    }

    // macOS/Linux filename component limit is 255 bytes (UTF-8). Cap conservatively.
    private const int MaxFileNameBytes = 230;

    private static string EnsureFileNameLength(string fileName)
    {
        var bytes = System.Text.Encoding.UTF8.GetByteCount(fileName);
        if (bytes <= MaxFileNameBytes) return fileName;

        var ext = Path.GetExtension(fileName);
        var stem = Path.GetFileNameWithoutExtension(fileName);
        var extBytes = System.Text.Encoding.UTF8.GetByteCount(ext);
        var budget = MaxFileNameBytes - extBytes;

        // Trim characters from the end of the stem until it fits in the byte budget
        while (System.Text.Encoding.UTF8.GetByteCount(stem) > budget && stem.Length > 0)
            stem = stem.Substring(0, stem.Length - 1);

        return stem.TrimEnd() + ext;
    }

    private string? FindFfmpeg()
    {
        if (_ffmpegPath != null)
            return _ffmpegPath;

        foreach (var path in FfmpegPaths)
        {
            if (path == "ffmpeg")
            {
                // Try to find in PATH
                try
                {
                    var startInfo = new ProcessStartInfo
                    {
                        FileName = "which",
                        Arguments = "ffmpeg",
                        RedirectStandardOutput = true,
                        UseShellExecute = false,
                        CreateNoWindow = true
                    };
                    using var process = Process.Start(startInfo);
                    var result = process?.StandardOutput.ReadToEnd().Trim();
                    process?.WaitForExit();
                    if (!string.IsNullOrEmpty(result) && File.Exists(result))
                    {
                        _ffmpegPath = result;
                        return _ffmpegPath;
                    }
                }
                catch { }
            }
            else if (File.Exists(path))
            {
                _ffmpegPath = path;
                return _ffmpegPath;
            }
        }

        return null;
    }

    private string? FindFfprobe()
    {
        if (_ffprobePath != null)
            return _ffprobePath;

        foreach (var path in FfprobePaths)
        {
            if (path == "ffprobe")
            {
                try
                {
                    var startInfo = new ProcessStartInfo
                    {
                        FileName = "which",
                        Arguments = "ffprobe",
                        RedirectStandardOutput = true,
                        UseShellExecute = false,
                        CreateNoWindow = true
                    };
                    using var process = Process.Start(startInfo);
                    var result = process?.StandardOutput.ReadToEnd().Trim();
                    process?.WaitForExit();
                    if (!string.IsNullOrEmpty(result) && File.Exists(result))
                    {
                        _ffprobePath = result;
                        return _ffprobePath;
                    }
                }
                catch { }
            }
            else if (File.Exists(path))
            {
                _ffprobePath = path;
                return _ffprobePath;
            }
        }

        return null;
    }

    /// <summary>
    /// Convert FLAC files to MP3 in a directory
    /// </summary>
    public async Task<ConvertResult> ConvertFlacToMp3Async(
        string directoryPath,
        int bitrate = 128,
        IProgress<ConvertProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var ffmpeg = FindFfmpeg();
        if (ffmpeg == null)
            return new ConvertResult { Success = false, Error = "ffmpeg not found. Install with: brew install ffmpeg" };

        var flacFiles = Directory.GetFiles(directoryPath, "*.flac", SearchOption.TopDirectoryOnly)
            .OrderBy(f => f)
            .ToList();

        if (flacFiles.Count == 0)
            return new ConvertResult { Success = false, Error = "No FLAC files found in directory" };

        var outputFiles = new List<string>();
        using var _sleepInhibitor = new SleepInhibitor("PlxBookCompanion: converting FLAC to MP3");

        try
        {
            for (int i = 0; i < flacFiles.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var flacFile = flacFiles[i];
                var fileName = Path.GetFileNameWithoutExtension(flacFile);
                var outputPath = Path.Combine(directoryPath, $"{fileName}.mp3");

                // Handle duplicates
                if (File.Exists(outputPath))
                {
                    var counter = 1;
                    while (File.Exists(outputPath))
                    {
                        outputPath = Path.Combine(directoryPath, $"{fileName} ({counter}).mp3");
                        counter++;
                    }
                }

                progress?.Report(new ConvertProgress
                {
                    CurrentFile = i + 1,
                    TotalFiles = flacFiles.Count,
                    CurrentFileName = Path.GetFileName(flacFile),
                    PercentComplete = (double)i / flacFiles.Count * 100
                });

                Log($"Converting {i + 1}/{flacFiles.Count}: {Path.GetFileName(flacFile)}");

                // ffmpeg command: convert FLAC to MP3, copy all metadata
                var args = $"-i \"{flacFile}\" -codec:a libmp3lame -b:a {bitrate}k -map_metadata 0 -id3v2_version 3 -y \"{outputPath}\"";

                var startInfo = new ProcessStartInfo
                {
                    FileName = ffmpeg,
                    Arguments = args,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };

                using var process = Process.Start(startInfo);
                if (process == null)
                {
                    return new ConvertResult
                    {
                        Success = false,
                        Error = $"Failed to start ffmpeg for file {Path.GetFileName(flacFile)}"
                    };
                }

                var (stdoutTask, stderrTask) = DrainOutput(process);
                await process.WaitForExitAsync(cancellationToken);
                await Task.WhenAll(stdoutTask, stderrTask);

                if (process.ExitCode != 0)
                {
                    var error = stderrTask.Result;
                    Log($"ffmpeg error: {error}");
                    return new ConvertResult
                    {
                        Success = false,
                        Error = $"ffmpeg failed for {Path.GetFileName(flacFile)}: {error}"
                    };
                }

                outputFiles.Add(outputPath);
            }

            progress?.Report(new ConvertProgress
            {
                CurrentFile = flacFiles.Count,
                TotalFiles = flacFiles.Count,
                CurrentFileName = "Complete",
                PercentComplete = 100
            });

            return new ConvertResult
            {
                Success = true,
                OutputFiles = outputFiles,
                OriginalFiles = flacFiles
            };
        }
        catch (OperationCanceledException)
        {
            // Clean up partially created files
            foreach (var file in outputFiles)
            {
                try { File.Delete(file); } catch { }
            }
            return new ConvertResult { Success = false, Error = "Operation cancelled" };
        }
        catch (Exception ex)
        {
            Log($"Error: {ex.Message}");
            return new ConvertResult { Success = false, Error = ex.Message };
        }
    }

    /// <summary>
    /// Check if directory contains FLAC files
    /// </summary>
    public int GetFlacFileCount(string directoryPath)
    {
        if (!Directory.Exists(directoryPath))
            return 0;

        return Directory.GetFiles(directoryPath, "*.flac", SearchOption.TopDirectoryOnly).Length;
    }

    private static readonly HashSet<string> ConvertableExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".wma", ".ogg", ".flac", ".wav", ".aac", ".opus", ".ape", ".alac", ".m4a"
    };

    /// <summary>
    /// Get count of non-MP3 audio files that can be converted
    /// </summary>
    public (int count, string formats) GetNonMp3AudioFiles(string directoryPath)
    {
        if (!Directory.Exists(directoryPath))
            return (0, "");

        var files = Directory.GetFiles(directoryPath, "*.*", SearchOption.TopDirectoryOnly)
            .Where(f => ConvertableExtensions.Contains(Path.GetExtension(f)))
            .ToList();

        var formats = files
            .Select(f => Path.GetExtension(f).TrimStart('.').ToUpperInvariant())
            .Distinct()
            .OrderBy(f => f);

        return (files.Count, string.Join("/", formats));
    }

    /// <summary>
    /// Minimum bitrate threshold for considering a file as "high bitrate"
    /// Files must be above this to be worth downgrading (accounts for VBR variation)
    /// </summary>
    private const int HighBitrateThreshold = 160;

    /// <summary>
    /// Analyze bitrate of MP3 files in a directory
    /// </summary>
    public async Task<BitrateAnalysis?> AnalyzeBitrateAsync(string directoryPath)
    {
        if (!Directory.Exists(directoryPath))
            return null;

        var ffprobe = FindFfprobe();
        if (ffprobe == null)
            return null;

        var mp3Files = Directory.GetFiles(directoryPath, "*.mp3", SearchOption.TopDirectoryOnly);
        if (mp3Files.Length == 0)
            return null;

        long totalSize = 0;
        long totalBitrate = 0;
        int highBitrateCount = 0;
        var fileBitrates = new List<(string file, int bitrate, long size)>();

        foreach (var file in mp3Files)
        {
            try
            {
                var fileInfo = new FileInfo(file);
                totalSize += fileInfo.Length;

                var startInfo = new ProcessStartInfo
                {
                    FileName = ffprobe,
                    Arguments = $"-v quiet -print_format json -show_format \"{file}\"",
                    RedirectStandardOutput = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };

                using var process = Process.Start(startInfo);
                if (process == null) continue;

                var output = await process.StandardOutput.ReadToEndAsync();
                await process.WaitForExitAsync();

                if (string.IsNullOrEmpty(output)) continue;

                var json = JsonDocument.Parse(output);
                if (json.RootElement.TryGetProperty("format", out var format) &&
                    format.TryGetProperty("bit_rate", out var bitRateElement))
                {
                    var bitRateStr = bitRateElement.GetString();
                    if (int.TryParse(bitRateStr, out var bitRateBps))
                    {
                        var bitRateKbps = bitRateBps / 1000;
                        totalBitrate += bitRateKbps;
                        fileBitrates.Add((file, bitRateKbps, fileInfo.Length));

                        // Only count as high bitrate if significantly above 128 kbps
                        if (bitRateKbps > HighBitrateThreshold)
                            highBitrateCount++;
                    }
                }
            }
            catch (Exception ex)
            {
                Log($"Error analyzing {file}: {ex.Message}");
            }
        }

        if (fileBitrates.Count == 0)
            return null;

        var avgBitrate = (int)(totalBitrate / fileBitrates.Count);

        // Calculate estimated size at 128 kbps
        // Only calculate savings for files above threshold
        long estimatedSize = 0;
        foreach (var (file, bitrate, size) in fileBitrates)
        {
            if (bitrate > HighBitrateThreshold)
                estimatedSize += (long)(size * (128.0 / bitrate));
            else
                estimatedSize += size; // Keep original size for files at or below threshold
        }

        var savings = totalSize - estimatedSize;

        Log($"Analyzed {fileBitrates.Count} files: avg={avgBitrate}kbps, highBitrate={highBitrateCount}, totalSize={totalSize}, estimatedSize={estimatedSize}, savings={savings}");

        return new BitrateAnalysis
        {
            AverageBitrate = avgBitrate,
            TotalSize = totalSize,
            EstimatedSizeAt128 = estimatedSize,
            PotentialSavings = savings,
            HighBitrateFileCount = highBitrateCount,
            TotalFileCount = mp3Files.Length
        };
    }

    /// <summary>
    /// Downgrade MP3 files with bitrate > 128 kbps to 128 kbps
    /// </summary>
    public async Task<ConvertResult> DowngradeMp3BitrateAsync(
        string directoryPath,
        int targetBitrate = 128,
        IProgress<ConvertProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var ffmpeg = FindFfmpeg();
        if (ffmpeg == null)
            return new ConvertResult { Success = false, Error = "ffmpeg not found. Install with: brew install ffmpeg" };

        var ffprobe = FindFfprobe();
        if (ffprobe == null)
            return new ConvertResult { Success = false, Error = "ffprobe not found. Install with: brew install ffmpeg" };

        var mp3Files = Directory.GetFiles(directoryPath, "*.mp3", SearchOption.TopDirectoryOnly)
            .OrderBy(f => f)
            .ToList();

        if (mp3Files.Count == 0)
            return new ConvertResult { Success = false, Error = "No MP3 files found in directory" };

        // Find files that need downgrading (only those above threshold)
        var filesToConvert = new List<string>();
        foreach (var file in mp3Files)
        {
            var bitrate = await GetFileBitrateAsync(ffprobe, file);
            if (bitrate > HighBitrateThreshold)
                filesToConvert.Add(file);
        }

        if (filesToConvert.Count == 0)
            return new ConvertResult { Success = true, OutputFiles = new List<string>(), OriginalFiles = new List<string>() };

        var outputFiles = new List<string>();
        using var _sleepInhibitor = new SleepInhibitor("PlxBookCompanion: downgrading MP3 bitrate");

        try
        {
            for (int i = 0; i < filesToConvert.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var mp3File = filesToConvert[i];
                var tempPath = mp3File + ".tmp.mp3";

                progress?.Report(new ConvertProgress
                {
                    CurrentFile = i + 1,
                    TotalFiles = filesToConvert.Count,
                    CurrentFileName = Path.GetFileName(mp3File),
                    PercentComplete = (double)i / filesToConvert.Count * 100
                });

                Log($"Converting {i + 1}/{filesToConvert.Count}: {Path.GetFileName(mp3File)}");

                // ffmpeg command: convert to lower bitrate, keep all metadata
                var args = $"-i \"{mp3File}\" -codec:a libmp3lame -b:a {targetBitrate}k -map_metadata 0 -id3v2_version 3 -y \"{tempPath}\"";

                var startInfo = new ProcessStartInfo
                {
                    FileName = ffmpeg,
                    Arguments = args,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };

                using var process = Process.Start(startInfo);
                if (process == null)
                {
                    return new ConvertResult
                    {
                        Success = false,
                        Error = $"Failed to start ffmpeg for file {Path.GetFileName(mp3File)}"
                    };
                }

                var (stdoutTask, stderrTask) = DrainOutput(process);
                await process.WaitForExitAsync(cancellationToken);
                await Task.WhenAll(stdoutTask, stderrTask);

                if (process.ExitCode != 0)
                {
                    var error = stderrTask.Result;
                    Log($"ffmpeg error: {error}");
                    // Clean up temp file
                    if (File.Exists(tempPath)) File.Delete(tempPath);
                    return new ConvertResult
                    {
                        Success = false,
                        Error = $"ffmpeg failed for {Path.GetFileName(mp3File)}: {error}"
                    };
                }

                // Replace original with converted file
                File.Delete(mp3File);
                File.Move(tempPath, mp3File);
                outputFiles.Add(mp3File);
            }

            progress?.Report(new ConvertProgress
            {
                CurrentFile = filesToConvert.Count,
                TotalFiles = filesToConvert.Count,
                CurrentFileName = "Complete",
                PercentComplete = 100
            });

            return new ConvertResult
            {
                Success = true,
                OutputFiles = outputFiles,
                OriginalFiles = filesToConvert
            };
        }
        catch (OperationCanceledException)
        {
            return new ConvertResult { Success = false, Error = "Operation cancelled" };
        }
        catch (Exception ex)
        {
            Log($"Error: {ex.Message}");
            return new ConvertResult { Success = false, Error = ex.Message };
        }
    }

    /// <summary>
    /// Convert non-MP3 audio files (WMA, OGG, FLAC, etc.) to MP3 at 128 kbps.
    /// Skips files that already have a corresponding .mp3 (resume after interruption).
    /// Cleans up leftover .tmp files. Continues to next file on error.
    /// </summary>
    public async Task<ConvertResult> ConvertToMp3Async(
        string directoryPath,
        int targetBitrate = 128,
        IProgress<ConvertProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var ffmpeg = FindFfmpeg();
        if (ffmpeg == null)
            return new ConvertResult { Success = false, Error = "ffmpeg not found. Install with: brew install ffmpeg" };

        // Clean up leftover .tmp.mp3 files from previous interrupted runs
        foreach (var tmpFile in Directory.GetFiles(directoryPath, "*.tmp.mp3", SearchOption.TopDirectoryOnly))
        {
            try { File.Delete(tmpFile); Log($"Cleaned up leftover temp file: {Path.GetFileName(tmpFile)}"); }
            catch { /* ignore */ }
        }

        var filesToConvert = Directory.GetFiles(directoryPath, "*.*", SearchOption.TopDirectoryOnly)
            .Where(f => ConvertableExtensions.Contains(Path.GetExtension(f)))
            .Where(f =>
            {
                // Skip if a corresponding .mp3 already exists (already converted)
                var mp3Path = Path.ChangeExtension(f, ".mp3");
                if (File.Exists(mp3Path))
                {
                    Log($"Skipping (MP3 exists): {Path.GetFileName(f)}");
                    return false;
                }
                return true;
            })
            .OrderBy(f => Path.GetFileName(f), NaturalFileNameComparer.Instance)
            .ToList();

        if (filesToConvert.Count == 0)
            return new ConvertResult { Success = true, OutputFiles = new List<string>(), OriginalFiles = new List<string>() };

        var outputFiles = new List<string>();
        var failedFiles = new List<string>();
        using var _sleepInhibitor = new SleepInhibitor("PlxBookCompanion: converting audio to MP3");

        try
        {
            for (int i = 0; i < filesToConvert.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var sourceFile = filesToConvert[i];
                var mp3Path = Path.ChangeExtension(sourceFile, ".mp3");
                var tempPath = mp3Path + ".tmp.mp3";

                progress?.Report(new ConvertProgress
                {
                    CurrentFile = i + 1,
                    TotalFiles = filesToConvert.Count,
                    CurrentFileName = Path.GetFileName(sourceFile),
                    PercentComplete = (double)i / filesToConvert.Count * 100
                });

                Log($"Converting {i + 1}/{filesToConvert.Count}: {Path.GetFileName(sourceFile)}");

                var args = $"-i \"{sourceFile}\" -codec:a libmp3lame -b:a {targetBitrate}k -map_metadata 0 -id3v2_version 3 -y \"{tempPath}\"";

                var startInfo = new ProcessStartInfo
                {
                    FileName = ffmpeg,
                    Arguments = args,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };

                using var process = Process.Start(startInfo);
                if (process == null)
                {
                    failedFiles.Add(Path.GetFileName(sourceFile));
                    continue;
                }

                var (stdoutTask, stderrTask) = DrainOutput(process);

                // Timeout: 2 minutes per file to handle hung ffmpeg on corrupt files
                using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeoutCts.CancelAfter(TimeSpan.FromMinutes(2));

                try
                {
                    await process.WaitForExitAsync(timeoutCts.Token);
                    await Task.WhenAll(stdoutTask, stderrTask);
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    // Timeout - kill the hung process
                    Log($"Timeout converting {Path.GetFileName(sourceFile)}, killing ffmpeg");
                    try { process.Kill(entireProcessTree: true); } catch { }
                    if (File.Exists(tempPath)) try { File.Delete(tempPath); } catch { }
                    failedFiles.Add(Path.GetFileName(sourceFile));
                    continue;
                }

                if (process.ExitCode != 0)
                {
                    var error = stderrTask.Result;
                    Log($"ffmpeg error for {Path.GetFileName(sourceFile)}: {error}");
                    if (File.Exists(tempPath)) try { File.Delete(tempPath); } catch { }
                    failedFiles.Add(Path.GetFileName(sourceFile));
                    continue;
                }

                // Remove original and rename temp to final
                File.Delete(sourceFile);
                if (File.Exists(mp3Path)) File.Delete(mp3Path);
                File.Move(tempPath, mp3Path);
                outputFiles.Add(mp3Path);
            }

            progress?.Report(new ConvertProgress
            {
                CurrentFile = filesToConvert.Count,
                TotalFiles = filesToConvert.Count,
                CurrentFileName = "Complete",
                PercentComplete = 100
            });

            var result = new ConvertResult
            {
                Success = true,
                OutputFiles = outputFiles,
                OriginalFiles = filesToConvert
            };

            if (failedFiles.Count > 0)
            {
                result.Error = $"Failed to convert {failedFiles.Count} file(s): {string.Join(", ", failedFiles)}";
            }

            return result;
        }
        catch (OperationCanceledException)
        {
            return new ConvertResult { Success = false, Error = "Operation cancelled" };
        }
        catch (Exception ex)
        {
            Log($"Error: {ex.Message}");
            return new ConvertResult { Success = false, Error = ex.Message };
        }
    }

    private async Task<int> GetFileBitrateAsync(string ffprobe, string filePath)
    {
        try
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = ffprobe,
                Arguments = $"-v quiet -print_format json -show_format \"{filePath}\"",
                RedirectStandardOutput = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };

            using var process = Process.Start(startInfo);
            if (process == null) return 0;

            var output = await process.StandardOutput.ReadToEndAsync();
            await process.WaitForExitAsync();

            if (string.IsNullOrEmpty(output)) return 0;

            var json = JsonDocument.Parse(output);
            if (json.RootElement.TryGetProperty("format", out var format) &&
                format.TryGetProperty("bit_rate", out var bitRateElement))
            {
                var bitRateStr = bitRateElement.GetString();
                if (int.TryParse(bitRateStr, out var bitRateBps))
                    return bitRateBps / 1000;
            }
        }
        catch { }
        return 0;
    }
}

public class ConvertProgress
{
    public int CurrentFile { get; set; }
    public int TotalFiles { get; set; }
    public string CurrentFileName { get; set; } = "";
    public double PercentComplete { get; set; }
}

public class ConvertResult
{
    public bool Success { get; set; }
    public string? Error { get; set; }
    public List<string> OutputFiles { get; set; } = new();
    public List<string> OriginalFiles { get; set; } = new();
}

public class M4bChapterInfo
{
    public string FilePath { get; set; } = "";
    public List<ChapterInfo> Chapters { get; set; } = new();
    public double DurationSeconds { get; set; }

    /// <summary>
    /// Average bitrate in kbps, 0 when unknown. ffprobe returns it in the same call as the chapters,
    /// so a second sweep purely for the bitrate is unnecessary - which is what the desktop code did.
    /// </summary>
    public int BitRateKbps { get; set; }

    /// <summary>File size in bytes, 0 when unknown.</summary>
    public long FileSizeBytes { get; set; }

    // Metadata from M4B
    public string? Title { get; set; }
    public string? Artist { get; set; }
    public string? Album { get; set; }
    public string? AlbumArtist { get; set; }
    public string? Composer { get; set; }  // Often used for narrator
    public string? Genre { get; set; }
    public string? Year { get; set; }
    public string? Comment { get; set; }
}

public class ChapterInfo
{
    public string StartTime { get; set; } = "0";
    public string EndTime { get; set; } = "0";
    public string? Title { get; set; }
}

public class SplitProgress
{
    public int CurrentChapter { get; set; }
    public int TotalChapters { get; set; }
    public string CurrentTitle { get; set; } = "";
    public double PercentComplete { get; set; }
}

public class SplitResult
{
    public bool Success { get; set; }
    public string? Error { get; set; }
    public List<string> OutputFiles { get; set; } = new();
}

public class BitrateAnalysis
{
    public int AverageBitrate { get; set; }
    public long TotalSize { get; set; }
    public long EstimatedSizeAt128 { get; set; }
    public long PotentialSavings { get; set; }
    public int HighBitrateFileCount { get; set; }
    public int TotalFileCount { get; set; }
}

/// <summary>
/// Natural sort comparer for filenames (e.g. "CD1" before "CD10")
/// </summary>
internal class NaturalFileNameComparer : IComparer<string>
{
    public static readonly NaturalFileNameComparer Instance = new();

    public int Compare(string? x, string? y)
    {
        if (x == null && y == null) return 0;
        if (x == null) return -1;
        if (y == null) return 1;

        int ix = 0, iy = 0;
        while (ix < x.Length && iy < y.Length)
        {
            if (char.IsDigit(x[ix]) && char.IsDigit(y[iy]))
            {
                // Compare numeric segments by value
                int startX = ix, startY = iy;
                while (ix < x.Length && char.IsDigit(x[ix])) ix++;
                while (iy < y.Length && char.IsDigit(y[iy])) iy++;
                var numX = long.Parse(x.AsSpan(startX, ix - startX));
                var numY = long.Parse(y.AsSpan(startY, iy - startY));
                if (numX != numY) return numX.CompareTo(numY);
            }
            else
            {
                var cmp = char.ToLowerInvariant(x[ix]).CompareTo(char.ToLowerInvariant(y[iy]));
                if (cmp != 0) return cmp;
                ix++;
                iy++;
            }
        }
        return x.Length.CompareTo(y.Length);
    }
}
