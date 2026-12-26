using PlxBookCompanion.Models;

namespace PlxBookCompanion.Services;

/// <summary>
/// The prepare step run on this machine, against the mounted folders. This is the behaviour the app
/// has always had; the code is the same, lifted out of PrepareAudiobook.UpdateAndRenameAsync so both
/// modes go through one contract.
///
/// The byte-based progress and the calibrated estimate for TagLib's opaque rewrite are kept exactly
/// as they were: for a same-volume move that rewrite IS the work, and without the estimate the bar
/// sat still for minutes.
/// </summary>
public class LocalBookOperations(ImageResizeService resizer, HtmlNfoWriter nfoWriter, M4bSplitterService splitter) : IBookOperations
{
    public string DisplayName => "local disk";

    private static readonly string[] AudioExtensions = { ".mp3", ".m4a", ".m4b", ".flac", ".ogg", ".opus", ".wav", ".aac" };
    private static readonly string[] ImageExtensions = { ".jpg", ".jpeg", ".png", ".gif", ".bmp", ".webp" };

    // Kept identical to AudiobookNames.LeftoverExtensions in NASfiles: both modes must agree on
    // what a finished book may leave behind, or the folder survives in one and not the other.
    private static readonly string[] LeftoverExtensions =
    {
        ".wax", ".m3u", ".m3u8", ".pls", ".wpl", ".asx", ".cue",
        ".nfo", ".sfv", ".md5", ".url", ".txt", ".log", ".torrent"
    };
    private static readonly string[] LeftoverFileNames = { "Thumbs.db", "desktop.ini" };

    public async Task<PrepareResult> PrepareAndMoveAsync(
        PrepareRequest request,
        IProgress<PrepareProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(request.Title) || string.IsNullOrWhiteSpace(request.Author))
            return new PrepareResult { Error = "Title and author are required" };
        if (string.IsNullOrEmpty(request.ReadyFolder))
            return new PrepareResult { Error = "Ready folder not configured. Please configure it in Settings." };

        var result = new PrepareResult();

        try
        {
            var safeTitle = AudiobookImportService.SanitizeFileName(request.Title);
            var safeAuthor = AudiobookImportService.SanitizeFileName(request.Author);

            // Done/<category>/<author>/<book> so the Move Book page knows each book's library
            // straight from its path - no NFO lookup needed.
            var categoryPath = Path.Combine(request.ReadyFolder, request.TargetFolderName);
            var authorPath = Path.Combine(categoryPath, safeAuthor);
            var bookFolderName = $"{safeAuthor} ({request.Year}) - {safeTitle}";
            var targetPath = Path.Combine(authorPath, bookFolderName);

            System.IO.Directory.CreateDirectory(targetPath);

            var audioFiles = System.IO.Directory.GetFiles(request.SourceFolder)
                .Where(f => AudioExtensions.Contains(Path.GetExtension(f).ToLowerInvariant()))
                .Where(f => !Path.GetFileName(f).StartsWith("."))
                .OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase)
                .ToList();

            // Progress runs in BYTES across the whole flow, not in files - a four-file book with
            // gigabyte tracks fills the bar continuously instead of jumping 25% per file.
            var fileSizes = new Dictionary<string, long>(StringComparer.Ordinal);
            foreach (var f in audioFiles)
            {
                try { fileSizes[f] = new FileInfo(f).Length; }
                catch { fileSizes[f] = 0; }
            }
            var totalAudioBytes = fileSizes.Values.Sum();

            void Report(long done, int index, string status) => progress?.Report(new PrepareProgress
            {
                Status = status,
                CurrentFile = index,
                TotalFiles = audioFiles.Count,
                BytesTransferred = done,
                TotalBytes = totalAudioBytes
            });

            Report(0, 0, "Starting...");

            var resizedCover = request.CoverImage.Length > 0
                ? await resizer.ResizeAsync(request.CoverImage, 450)
                : Array.Empty<byte>();

            var discNumber = request.SequenceNo > 0 ? request.SequenceNo : 1;
            var genres = request.Genres.ToArray();

            var sameVolume = AudiobookImportService.IsSameVolume(request.SourceFolder, targetPath);
            long doneBytes = 0;
            uint trackNumber = 1;
            var fileIndex = 0;

            // TagLib.Save rewrites the whole file when the tag block grows and exposes no progress.
            // For a same-volume move that rewrite is all the work, so the bar advances on an estimate
            // calibrated against the files already done, capped below the file's budget so the exact
            // snap on completion always lands forward.
            var tagBytesPerSecond = 80.0 * 1024 * 1024;

            foreach (var audioFile in audioFiles)
            {
                cancellationToken.ThrowIfCancellationRequested();

                fileIndex++;
                var fileName = Path.GetFileName(audioFile);
                var preSize = fileSizes[audioFile];
                var tagBudget = sameVolume ? preSize : preSize / 2;
                var moveBudget = preSize - tagBudget;

                try
                {
                    string trackTitle;
                    if (request.KeepTrackTitles && request.TrackTitles.TryGetValue(fileName, out var existing)
                        && !string.IsNullOrWhiteSpace(existing))
                    {
                        trackTitle = existing;
                    }
                    else
                    {
                        trackTitle = $"Track {trackNumber:D3}";
                    }

                    Report(doneBytes, fileIndex, $"Updating tags ({fileIndex}/{audioFiles.Count}): {fileName}");

                    var track = trackNumber;
                    var tagTask = Task.Run(() =>
                    {
                        using var tagFile = TagLib.File.Create(audioFile);
                        tagFile.Tag.Title = trackTitle;
                        tagFile.Tag.Album = request.Title;
                        tagFile.Tag.AlbumArtists = new[] { request.Author };
                        tagFile.Tag.Performers = new[] { request.Author };
                        tagFile.Tag.Year = request.Year;
                        tagFile.Tag.Track = track;
                        tagFile.Tag.Disc = discNumber;
                        tagFile.Tag.Comment = request.Description;

                        if (!string.IsNullOrEmpty(genres.FirstOrDefault()))
                            tagFile.Tag.Genres = genres;

                        if (resizedCover.Length > 0)
                        {
                            var existingPicture = tagFile.Tag.Pictures.FirstOrDefault();
                            var skipCoverWrite = request.UsingEmbeddedCover && existingPicture?.Data?.Count > 0;

                            if (!skipCoverWrite)
                            {
                                tagFile.Tag.Pictures = new TagLib.IPicture[] { new TagLib.Picture
                                {
                                    Type = TagLib.PictureType.FrontCover,
                                    MimeType = "image/jpeg",
                                    Data = new TagLib.ByteVector(resizedCover)
                                }};
                            }
                        }

                        tagFile.Save();
                    }, cancellationToken);

                    var tagWatch = System.Diagnostics.Stopwatch.StartNew();
                    while (!tagTask.IsCompleted)
                    {
                        await Task.WhenAny(tagTask, Task.Delay(200, cancellationToken));
                        var estimated = (long)(tagWatch.Elapsed.TotalSeconds * tagBytesPerSecond);
                        Report(doneBytes + Math.Min(estimated, (long)(tagBudget * 0.95)), fileIndex,
                            $"Updating tags ({fileIndex}/{audioFiles.Count}): {fileName}");
                    }
                    await tagTask;
                    tagWatch.Stop();

                    if (tagWatch.Elapsed.TotalSeconds > 0.3 && preSize > 0)
                    {
                        // Blend rather than replace: one anomalous file must not swing the estimate.
                        tagBytesPerSecond = 0.5 * tagBytesPerSecond + 0.5 * (preSize / tagWatch.Elapsed.TotalSeconds);
                    }

                    Report(doneBytes + tagBudget, fileIndex, $"Moving ({fileIndex}/{audioFiles.Count}): {fileName}");

                    var ext = Path.GetExtension(audioFile);
                    var newFilePath = Path.Combine(targetPath, $"{safeTitle} - {trackTitle} - {safeAuthor}{ext}");

                    if (sameVolume)
                    {
                        await Task.Run(() => File.Move(audioFile, newFilePath, overwrite: true), cancellationToken);
                    }
                    else
                    {
                        var baseline = doneBytes + tagBudget;
                        await AudiobookImportService.MoveAcrossVolumesAsync(audioFile, newFilePath,
                            copied => Report(baseline + (long)(Math.Min(copied, preSize) * (double)moveBudget / Math.Max(preSize, 1)),
                                fileIndex, $"Moving ({fileIndex}/{audioFiles.Count}): {fileName}"));
                    }

                    trackNumber++;
                    result.FilesMoved++;
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex)
                {
                    Console.WriteLine($"Error processing {audioFile}: {ex.Message}");
                }

                doneBytes += preSize;
                Report(doneBytes, fileIndex, $"Moved ({fileIndex}/{audioFiles.Count}): {fileName}");
            }

            Report(doneBytes, fileIndex, "Saving cover image...");
            if (request.CoverImage.Length > 0)
                await File.WriteAllBytesAsync(Path.Combine(targetPath, "folder.jpg"), request.CoverImage, cancellationToken);

            Report(doneBytes, fileIndex, "Creating NFO file...");
            var nfoAuthorPath = Path.Combine(request.NfoFolder, request.TargetFolderName, safeAuthor);
            System.IO.Directory.CreateDirectory(nfoAuthorPath);
            var nfoPath = Path.Combine(nfoAuthorPath,
                $"{AudiobookImportService.BuildNfoFileNameBase(request.Author, request.Title)}.html");

            var movedFiles = System.IO.Directory.GetFiles(targetPath)
                .Where(f => AudioExtensions.Contains(Path.GetExtension(f).ToLowerInvariant()))
                .ToList();
            var totalBytes = movedFiles.Sum(f => new FileInfo(f).Length);

            // The page may have built it already; otherwise build it here. Same generator either way.
            var html = request.NfoHtml
                       ?? await nfoWriter.BuildAsync(request, movedFiles.Count, totalBytes,
                              $"{safeAuthor} ({request.Year}) - {safeTitle.Replace(":", " -")}");
            await File.WriteAllTextAsync(nfoPath, html, cancellationToken);

            Report(doneBytes, fileIndex, "Cleaning up source folder...");
            result.SourceDeleted = CleanUpSource(request.SourceFolder, request.Author);

            Report(totalAudioBytes, audioFiles.Count, "Done!");

            result.Success = true;
            result.TargetPath = targetPath;
            result.BookFolderName = bookFolderName;
            result.NfoPath = nfoPath;
            return result;
        }
        catch (OperationCanceledException)
        {
            result.Error = "Operation cancelled";
            return result;
        }
        catch (Exception ex)
        {
            result.Error = ex.Message;
            return result;
        }
    }

    /// <summary>
    /// Clears the source folder after its book was published. Three rules:
    /// unmoved audio keeps everything, original/ is superseded and goes, and the folder goes when
    /// only audio, images and download junk remain. The parent goes too only when it is empty and is
    /// the author's own folder.
    /// </summary>
    private static bool CleanUpSource(string sourceFolder, string? author)
    {
        try
        {
            if (!System.IO.Directory.Exists(sourceFolder)) return false;

            static bool Visible(string e) => !Path.GetFileName(e).StartsWith(".") && !Path.GetFileName(e).StartsWith("@");

            var unmoved = System.IO.Directory.GetFiles(sourceFolder)
                .Where(Visible)
                .Where(f => AudioExtensions.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase))
                .ToList();
            if (unmoved.Count > 0)
            {
                Console.WriteLine($"[Cleanup] {unmoved.Count} audio file(s) were not moved, source kept untouched");
                return false;
            }

            var originalDir = Path.Combine(sourceFolder, "original");
            if (System.IO.Directory.Exists(originalDir))
                System.IO.Directory.Delete(originalDir, true);

            var disposable = AudioExtensions.Concat(ImageExtensions).Concat(LeftoverExtensions)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            var remaining = System.IO.Directory.GetFileSystemEntries(sourceFolder)
                .Where(Visible)
                .Where(e => System.IO.Directory.Exists(e)
                            || !(LeftoverFileNames.Contains(Path.GetFileName(e), StringComparer.OrdinalIgnoreCase)
                                 || disposable.Contains(Path.GetExtension(e))))
                .ToList();

            if (remaining.Count > 0)
            {
                Console.WriteLine($"[Cleanup] Source folder not empty, {remaining.Count} entries remain");
                return false;
            }

            var parentDir = Path.GetDirectoryName(sourceFolder);
            System.IO.Directory.Delete(sourceFolder, true);

            if (!string.IsNullOrEmpty(parentDir) && System.IO.Directory.Exists(parentDir)
                && AudiobookImportService.IsAuthorFolderName(Path.GetFileName(parentDir), author)
                && !System.IO.Directory.GetFileSystemEntries(parentDir).Any(Visible))
                System.IO.Directory.Delete(parentDir, true);

            return true;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Error cleaning up source folder: {ex.Message}");
            return false;
        }
    }

    // ------------------------------------------------------------------ ffmpeg

    public Task<bool> IsSplitterAvailableAsync(CancellationToken cancellationToken = default)
        => Task.FromResult(splitter.IsAvailable);

    public async Task<SplitOutcome> SplitByChaptersAsync(
        string absoluteFilePath,
        IReadOnlyList<BookSegment>? books,
        IProgress<SplitStep>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var info = await splitter.GetChapterInfoAsync(absoluteFilePath);
        if (info == null)
            return new SplitOutcome { Error = "ffprobe could not read the file" };

        var result = await splitter.SplitToMp3Async(info, Wrap(progress), cancellationToken, books);

        return DropEmptySegments(new SplitOutcome { Success = result.Success, Error = result.Error, OutputFiles = result.OutputFiles });
    }

    public async Task<SplitOutcome> SplitByTimeAsync(
        string absoluteFilePath,
        int intervalMinutes,
        int trackOffset,
        int totalTracksOverride,
        bool moveOriginalToSubfolder,
        string? outputBaseName,
        IProgress<SplitStep>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var info = await splitter.GetChapterInfoAsync(absoluteFilePath);
        if (info == null)
            return new SplitOutcome { Error = "ffprobe could not read the file" };

        var result = await splitter.SplitByTimeAsync(info, intervalMinutes, Wrap(progress), cancellationToken,
            trackOffset, totalTracksOverride, moveOriginalToSubfolder, outputBaseName);

        return DropEmptySegments(new SplitOutcome { Success = result.Success, Error = result.Error, OutputFiles = result.OutputFiles });
    }

    public async Task<SplitOutcome> ConvertAsync(
        string absoluteFolder,
        string kind,
        int bitrate,
        IProgress<SplitStep>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var reporter = progress == null ? null : new Progress<ConvertProgress>(p => progress.Report(new SplitStep
        {
            Current = p.CurrentFile, Total = p.TotalFiles, Title = p.CurrentFileName, PercentComplete = p.PercentComplete
        }));

        var result = kind.ToLowerInvariant() switch
        {
            "flac" => await splitter.ConvertFlacToMp3Async(absoluteFolder, bitrate, reporter, cancellationToken),
            "downgrade" => await splitter.DowngradeMp3BitrateAsync(absoluteFolder, bitrate, reporter, cancellationToken),
            _ => await splitter.ConvertToMp3Async(absoluteFolder, bitrate, reporter, cancellationToken)
        };

        return new SplitOutcome
        {
            Success = result.Success,
            Error = result.Error,
            OutputFiles = result.OutputFiles,
            OriginalFiles = result.OriginalFiles
        };
    }

    /// <summary>
    /// Below this a freshly split file cannot hold audio worth keeping: at the lowest bitrate these
    /// books use, 2 KiB is half a second, and nothing has written tags or a cover yet.
    /// </summary>
    private const long MinimumSegmentBytes = 2048;

    /// <summary>
    /// ffmpeg exits 0 for a segment it wrote no frames into, which is what a source with a lying
    /// header produces past its real end. Those files are deleted and named in the outcome rather
    /// than passed on - left in place they get tagged, given a cover and moved into the library as
    /// silent tracks. The same check runs on the server; this one lives out here rather than inside
    /// M4bSplitterService, whose 1700 lines are deliberately left alone.
    /// </summary>
    private static SplitOutcome DropEmptySegments(SplitOutcome outcome)
    {
        var kept = new List<string>(outcome.OutputFiles.Count);

        foreach (var path in outcome.OutputFiles)
        {
            try
            {
                var info = new FileInfo(path);
                if (info.Exists && info.Length >= MinimumSegmentBytes)
                {
                    kept.Add(path);
                    continue;
                }

                outcome.EmptySegments.Add(Path.GetFileName(path));
                if (info.Exists) info.Delete();
            }
            catch (Exception ex)
            {
                // Unreadable is not the same as empty; keep it and let the next step complain.
                Console.WriteLine($"[Split] Could not check {Path.GetFileName(path)}: {ex.Message}");
                kept.Add(path);
            }
        }

        outcome.OutputFiles = kept;
        return outcome;
    }

    private static IProgress<SplitProgress>? Wrap(IProgress<SplitStep>? progress)
        => progress == null ? null : new Progress<SplitProgress>(p => progress.Report(new SplitStep
        {
            Current = p.CurrentChapter, Total = p.TotalChapters, Title = p.CurrentTitle, PercentComplete = p.PercentComplete
        }));
}
