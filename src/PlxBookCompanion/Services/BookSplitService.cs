using PlxBookCompanion.Helpers;
using PlxBookCompanion.Models;

namespace PlxBookCompanion.Services;

public enum SplitMode
{
    Chapters,
    Time
}

/// <summary>
/// Service for splitting single-track audiobooks into multiple tracks
/// while preserving Plex metadata.
/// </summary>
public class BookSplitService
{
    private readonly PlexService _plexService;
    private readonly SettingsService _settingsService;
    private readonly BookOperationsService _bookOps;
    private readonly AudioAnalysisService _analysis;
    private readonly AudiobookFileService _files;
    private readonly PendingBookService _pendingBooks;

    /// <summary>
    /// The Plex steps (save, rescan, restore, verify) run here against the Plex API. Everything that touches the files - the split, the moves, the cover, the NFO - goes
    /// through the same services as the pages.
    /// </summary>
    public BookSplitService(
        PlexService plexService,
        SettingsService settingsService,
        BookOperationsService bookOps,
        AudioAnalysisService analysis,
        AudiobookFileService files,
        PendingBookService pendingBooks)
    {
        _plexService = plexService;
        _settingsService = settingsService;
        _bookOps = bookOps;
        _analysis = analysis;
        _files = files;
        _pendingBooks = pendingBooks;
    }

    /// <summary>
    /// Complete workflow to split a single-track book into multiple tracks
    /// </summary>
    public async Task<BookSplitResult> SplitBookAsync(
        string libraryKey,
        Metadata book,
        M4bChapterInfo chapterInfo,
        string localFilePath,
        IProgress<BookSplitProgress>? progress = null,
        CancellationToken cancellationToken = default,
        SplitMode splitMode = SplitMode.Chapters,
        int intervalMinutes = 15)
    {
        var result = new BookSplitResult();
        var folderPath = Path.GetDirectoryName(localFilePath)!;
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        var splitStartTime = TimeSpan.Zero;  // Track when splitting actually starts
        using var _sleepInhibitor = new SleepInhibitor("PlxBookCompanion: splitting + scanning Plex library");

        // Helper to report progress with timing
        void ReportProgress(string step, double percent, int currentChapter = 0, int totalChapters = 0)
        {
            var elapsed = stopwatch.Elapsed;
            DateTime? estimatedCompletion = null;

            // Calculate estimated completion time based on chapter progress
            // Only calculate once we've completed at least 2 chapters
            if (currentChapter >= 2 && totalChapters > 0 && splitStartTime > TimeSpan.Zero)
            {
                var splitElapsed = elapsed - splitStartTime;
                var msPerChapter = splitElapsed.TotalMilliseconds / currentChapter;
                var remainingChapters = totalChapters - currentChapter;
                // Add ~15% extra time for post-split operations (scan, metadata restore)
                var remainingMs = (msPerChapter * remainingChapters) * 1.15;
                estimatedCompletion = DateTime.Now.AddMilliseconds(remainingMs);
            }

            progress?.Report(new BookSplitProgress
            {
                Step = step,
                Percent = percent,
                CurrentChapter = currentChapter,
                TotalChapters = totalChapters,
                ElapsedTime = elapsed,
                EstimatedCompletionTime = estimatedCompletion
            });
        }

        try
        {
            // Step 1: Save current Plex metadata
            ReportProgress("Saving metadata...", 0);

            var savedMetadata = await SaveBookMetadataAsync(book.RatingKey!);
            if (savedMetadata == null)
            {
                return new BookSplitResult { Success = false, Error = "Failed to save book metadata from Plex" };
            }
            result.SavedMetadata = savedMetadata;

            // Step 2: Load existing NFO or write a new one as ground-truth snapshot
            ReportProgress("Preparing NFO snapshot...", 3);

            var groundTruth = await LoadOrCreateNfoAsync(folderPath, savedMetadata, cancellationToken);

            // Step 3: Check/save cover image
            ReportProgress("Checking cover image...", 5);

            var coverPath = Path.Combine(folderPath, "folder.jpg");
            if (!await _files.ExistsAsync(coverPath, cancellationToken))
            {
                await SaveCoverImageAsync(book, coverPath, cancellationToken);
            }

            // Step 4: Move the original out of the way of its own output. Prepare Book names a
            // single-track mp3 "... - Track 001 - Author.mp3", which is exactly the first file the
            // chapter split wants to write - ffmpeg then refuses to overwrite its input. The working
            // name keeps the audio extension (".splitting.mp3"), because the server accepts a file
            // by its extension and ".tmp" is turned away.
            ReportProgress("Preparing files...", 10);

            var dot = localFilePath.LastIndexOf('.');
            var workingPath = dot > 0 ? localFilePath.Insert(dot, ".splitting") : localFilePath + ".splitting";
            if (!await _files.MoveFileAsync(localFilePath, workingPath, overwrite: false, cancellationToken))
            {
                return new BookSplitResult { Success = false, Error = $"Could not rename the original to {Path.GetFileName(workingPath)} before splitting." };
            }

            // Step 5: Split the file (chapter or time-based)
            splitStartTime = stopwatch.Elapsed;  // Mark when splitting begins for accurate ETA
            var splitProgress = new Progress<SplitStep>(p =>
            {
                // Map split progress (0-100%) to our progress (15-80%)
                var mappedPercent = 15 + (p.PercentComplete * 0.65);
                ReportProgress($"Splitting: {p.Title}", mappedPercent, p.Current, p.Total);
            });

            // Output names come from the ORIGINAL file name (time mode) or from the tags (chapter
            // mode), never from the working name.
            var outputBaseName = Path.GetFileNameWithoutExtension(localFilePath);

            var splitResult = splitMode == SplitMode.Time
                ? await _bookOps.SplitByTimeAsync(workingPath, intervalMinutes, trackOffset: 0, totalTracksOverride: 0,
                    moveOriginalToSubfolder: false, outputBaseName, splitProgress, cancellationToken)
                : await _bookOps.SplitByChaptersAsync(workingPath, books: null, splitProgress, cancellationToken);

            if (!splitResult.Success)
            {
                // Put the original back under its own name so the book is exactly as it was.
                await _files.MoveFileAsync(workingPath, localFilePath, overwrite: false, cancellationToken);
                return new BookSplitResult { Success = false, Error = splitResult.Error };
            }

            result.CreatedFiles = splitResult.OutputFiles;
            if (splitResult.EmptySegments.Count > 0)
            {
                result.Warning = $"{splitResult.EmptySegments.Count} segment(s) came out with no audio and were discarded - the source claims to be longer than it is.";
            }

            // Step 6: Archive the original as .org so Plex ignores it but it is still recoverable.
            // Plex creates a NEW album for the split tracks, even with the
            // original still in the folder and identical tags: the new album appeared one second after
            // the scan started and the old one was dropped. So there is no album to keep alive; the
            // added date is written back onto the new one in step 9 instead.
            ReportProgress("Archiving original file...", 82);
            var orgFilePath = localFilePath + ".org";
            if (!await _files.MoveFileAsync(workingPath, orgFilePath, overwrite: false, cancellationToken))
            {
                // Leaving the original next to its own split would make Plex see the book twice.
                return new BookSplitResult { Success = false, Error = $"Split succeeded but the original could not be archived as {Path.GetFileName(orgFilePath)}. Remove it by hand before rescanning.", CreatedFiles = splitResult.OutputFiles };
            }
            result.BackupFilePath = orgFilePath;

            // Step 7: Trigger Plex library scan
            ReportProgress("Scanning library...", 85);
            var plexFolderPath = GetPlexServerPath(libraryKey, folderPath);
            if (string.IsNullOrEmpty(plexFolderPath))
            {
                return new BookSplitResult { Success = false, Error = "Could not determine Plex server path" };
            }
            await _plexService.RefreshLibraryPathAsync(libraryKey, plexFolderPath);

            // Step 8: Wait for scan to complete and find the (new) book
            ReportProgress("Waiting for scan...", 88);
            var newBook = await WaitForBookAfterScanAsync(libraryKey, plexFolderPath, savedMetadata.Title!, savedMetadata.Author, cancellationToken);
            if (newBook == null)
            {
                result.Success = true;
                result.Warning = "Split completed but could not find book after scan. Metadata not restored. Original kept as .org for safety.";
                await UpdateNfoAfterSplitAsync(folderPath, groundTruth, splitResult.OutputFiles, cancellationToken);
                return result;
            }

            result.NewRatingKey = newBook.RatingKey;

            // Step 9: Restore metadata using NFO-merged ground truth (NFO wins over Plex pre-split state)
            ReportProgress("Restoring metadata...", 92);

            var effectiveMetadata = BuildEffectiveMetadata(savedMetadata, groundTruth);
            var metadataRestored = await RestoreBookMetadataAsync(libraryKey, newBook.RatingKey!, effectiveMetadata);

            // Step 10: Verify Plex completeness — retry once on failure
            ReportProgress("Verifying Plex metadata...", 95);

            var verify = await VerifyPlexBookAsync(newBook.RatingKey!, effectiveMetadata, savedMetadata.AddedAt);
            if (!verify.Success)
            {
                Console.WriteLine($"[BookSplitService] Verify failed first attempt; missing: {string.Join(", ", verify.MissingFields)}. Retrying restore...");
                await Task.Delay(2000, cancellationToken);
                await RestoreBookMetadataAsync(libraryKey, newBook.RatingKey!, effectiveMetadata);
                await Task.Delay(2000, cancellationToken);
                verify = await VerifyPlexBookAsync(newBook.RatingKey!, effectiveMetadata, savedMetadata.AddedAt);
            }

            // Step 11: Update NFO with post-split file count and total size (always)
            await UpdateNfoAfterSplitAsync(folderPath, groundTruth, splitResult.OutputFiles, cancellationToken);

            // Step 12: Cleanup .org if verify succeeded; otherwise keep it as safety net
            if (verify.Success)
            {
                if (!await _files.DeleteFileAsync(orgFilePath, cancellationToken))
                    Console.WriteLine("[BookSplitService] Failed to delete .org file");
                result.BackupFilePath = null;
            }
            else
            {
                result.Warning = $"Verification failed: missing {string.Join(", ", verify.MissingFields)}. Original kept as .org.";
            }

            ReportProgress("Complete!", 100);

            result.Success = true;
            if (string.IsNullOrEmpty(result.Warning) && !metadataRestored)
            {
                result.Warning = "Metadata restoration returned false from Plex API. Verify result: OK.";
            }
            return result;
        }
        catch (OperationCanceledException)
        {
            result.Success = false;
            result.Error = "Operation cancelled";
            return result;
        }
        catch (Exception ex)
        {
            result.Success = false;
            result.Error = ex.Message;
            return result;
        }
    }

    /// <summary>
    /// Save all metadata from a book for later restoration
    /// </summary>
    private async Task<SavedBookMetadata?> SaveBookMetadataAsync(string ratingKey)
    {
        var book = await _plexService.GetBookDetailsAsync(ratingKey);
        if (book == null) return null;

        return new SavedBookMetadata
        {
            Title = book.Title,
            Author = book.ParentTitle,  // In Plex audiobooks, author = artist = parentTitle
            Summary = book.Summary,
            Studio = book.Studio,
            Year = book.Year,
            ReleaseDate = book.OriginallyAvailableAt,
            Genres = book.Genre?.Select(g => g.tag!).Where(t => !string.IsNullOrEmpty(t)).ToList() ?? new List<string>(),
            Narrators = book.Style?.Select(s => s.tag!).Where(t => !string.IsNullOrEmpty(t)).ToList() ?? new List<string>(),
            Collections = book.Collection?.Select(c => c.tag!).Where(t => !string.IsNullOrEmpty(t)).ToList() ?? new List<string>(),
            ThumbUrl = book.Thumb,
            AddedAt = book.AddedAt
        };
    }

    /// <summary>
    /// Save cover image to folder.jpg
    /// </summary>
    private async Task SaveCoverImageAsync(Metadata book, string coverPath, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(book.Thumb)) return;

        try
        {
            // Fetched from Plex here and written where the files are: the server makes no outbound calls.
            var imageBytes = await _plexService.GetImageAsBytesAsync(book.Thumb);
            if (imageBytes != null && imageBytes.Length > 0
                && await _files.WriteFileAsync(coverPath, imageBytes, overwrite: false, cancellationToken))
            {
                Console.WriteLine($"[BookSplitService] Saved cover to {coverPath}");
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[BookSplitService] Failed to save cover: {ex.Message}");
        }
    }

    /// <summary>
    /// Convert local path to Plex server path
    /// </summary>
    private string? GetPlexServerPath(string libraryKey, string localPath)
    {
        var settings = _settingsService.Settings;
        if (!settings.LibraryMappings.TryGetValue(libraryKey, out var mapping))
            return null;

        if (!string.IsNullOrEmpty(mapping.LocalFolderPath) && localPath.StartsWith(mapping.LocalFolderPath))
        {
            var relativePath = localPath.Substring(mapping.LocalFolderPath.Length);
            return mapping.PlexServerPath + relativePath;
        }

        return null;
    }

    /// <summary>
    /// Wait for Plex to finish scanning and find the book by author/title match
    /// </summary>
    private async Task<Metadata?> WaitForBookAfterScanAsync(
        string libraryKey,
        string plexFolderPath,
        string bookTitle,
        string? bookAuthor,
        CancellationToken cancellationToken)
    {
        // Wait a bit for scan to start
        await Task.Delay(2000, cancellationToken);

        Console.WriteLine($"[BookSplitService] Looking for book: '{bookTitle}' by '{bookAuthor}' in folder '{plexFolderPath}'");

        // Try to find the book by searching for it
        for (int attempt = 0; attempt < 15; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            // Wait between attempts
            if (attempt > 0)
                await Task.Delay(2000, cancellationToken);

            // Search by author first (more specific), then by title as fallback
            var searchQuery = !string.IsNullOrEmpty(bookAuthor) ? bookAuthor : bookTitle;
            var books = await _plexService.SearchBooksAsync(libraryKey, searchQuery);
            Console.WriteLine($"[BookSplitService] Search for '{searchQuery}' returned {books.Count} results");

            // If searching by author, try title search too if no results
            if (books.Count == 0 && !string.IsNullOrEmpty(bookAuthor))
            {
                books = await _plexService.SearchBooksAsync(libraryKey, bookTitle);
                Console.WriteLine($"[BookSplitService] Fallback search for '{bookTitle}' returned {books.Count} results");
            }

            // Find a book that matches by title AND author (in Plex, author = parentTitle)
            foreach (var book in books)
            {
                Console.WriteLine($"[BookSplitService] Checking book: '{book.Title}' by '{book.ParentTitle}' (RatingKey: {book.RatingKey})");

                // Match by title and author
                var titleMatches = string.Equals(book.Title, bookTitle, StringComparison.OrdinalIgnoreCase);
                var authorMatches = string.IsNullOrEmpty(bookAuthor) ||
                                   string.Equals(book.ParentTitle, bookAuthor, StringComparison.OrdinalIgnoreCase);

                if (titleMatches && authorMatches)
                {
                    // Double-check by verifying tracks exist (book has been scanned)
                    var tracks = await _plexService.GetBookTracksAsync(book.RatingKey!);
                    Console.WriteLine($"[BookSplitService]   Found {tracks.Count} tracks");

                    if (tracks.Count > 1)  // We split into multiple tracks
                    {
                        Console.WriteLine($"[BookSplitService] Found book after scan: {book.Title} by {book.ParentTitle} (RatingKey: {book.RatingKey})");
                        return book;
                    }
                    else
                    {
                        Console.WriteLine($"[BookSplitService]   Title/author match but only {tracks.Count} tracks - still scanning?");
                    }
                }
                else
                {
                    Console.WriteLine($"[BookSplitService]   No match: title={titleMatches}, author={authorMatches}");
                }
            }

            Console.WriteLine($"[BookSplitService] Waiting for scan... attempt {attempt + 1}/15");
        }

        Console.WriteLine("[BookSplitService] Could not find book after scan timeout");
        return null;
    }

    /// <summary>
    /// Restore saved metadata to a book
    /// </summary>
    private async Task<bool> RestoreBookMetadataAsync(string libraryKey, string ratingKey, SavedBookMetadata metadata)
    {
        try
        {
            Console.WriteLine($"[BookSplitService] Restoring metadata for ratingKey={ratingKey}");
            Console.WriteLine($"[BookSplitService]   Genres: {string.Join(", ", metadata.Genres)}");
            Console.WriteLine($"[BookSplitService]   Narrators: {string.Join(", ", metadata.Narrators)}");
            Console.WriteLine($"[BookSplitService]   Collections: {string.Join(", ", metadata.Collections)}");
            Console.WriteLine($"[BookSplitService]   Summary: {metadata.Summary?.Substring(0, Math.Min(50, metadata.Summary?.Length ?? 0))}...");
            Console.WriteLine($"[BookSplitService]   Publisher: {metadata.Studio}");
            Console.WriteLine($"[BookSplitService]   Year: {metadata.Year}");

            var success = await _plexService.UpdateBookMetadataAsync(
                ratingKey,
                newGenres: metadata.Genres,
                narrators: metadata.Narrators,
                summary: metadata.Summary,
                publisher: metadata.Studio,
                collections: metadata.Collections.Count > 0 ? metadata.Collections : null,
                originalYear: metadata.Year,
                releaseDate: metadata.ReleaseDate
            );

            // The rescan made a new album with today's date; put the original date back so the book
            // keeps its place in the library's history instead of surfacing as newly added.
            if (metadata.AddedAt is > 0)
            {
                var dateRestored = await _plexService.UpdateBookAddedAtAsync(libraryKey, ratingKey, metadata.AddedAt.Value);
                Console.WriteLine($"[BookSplitService] addedAt restore: {(dateRestored ? "ok" : "FAILED")}");
                success &= dateRestored;
            }

            if (success)
            {
                Console.WriteLine($"[BookSplitService] Successfully restored metadata for {metadata.Title}");
            }
            else
            {
                Console.WriteLine($"[BookSplitService] Failed to restore metadata for {metadata.Title} (API returned false)");
            }

            return success;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[BookSplitService] Exception restoring metadata: {ex.Message}");
            return false;
        }
    }

    /// <summary>
    /// Load existing NFO metadata for the book or, if missing, write a snapshot from current Plex state.
    /// Returned object is the ground-truth used for verification and post-split NFO updates.
    /// </summary>
    private async Task<NfoMetadata> LoadOrCreateNfoAsync(string folderPath, SavedBookMetadata savedMetadata, CancellationToken cancellationToken)
    {
        // Try to find an existing NFO across configured library folders
        NfoMetadata? existing = null;
        if (!string.IsNullOrEmpty(savedMetadata.Author) && !string.IsNullOrEmpty(savedMetadata.Title))
        {
            try
            {
                existing = await _pendingBooks.FindNfoByTitleAsync(savedMetadata.Author, savedMetadata.Title!, cancellationToken);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[BookSplitService] NFO lookup failed: {ex.Message}");
            }
        }

        if (existing != null)
        {
            Console.WriteLine($"[BookSplitService] Using existing NFO as ground-truth: {existing.FilePath}");
            return existing;
        }

        // No NFO found — snapshot current Plex metadata to a new NFO inside the book folder
        var snapshot = new NfoMetadata
        {
            Title = savedMetadata.Title,
            Author = savedMetadata.Author,
            Narrator = savedMetadata.Narrators.Count > 0 ? string.Join(", ", savedMetadata.Narrators) : null,
            Publisher = savedMetadata.Studio,
            Year = savedMetadata.Year,
            Genres = savedMetadata.Genres.ToList(),
            Description = savedMetadata.Summary,
            Review = savedMetadata.Summary,
            Collection = savedMetadata.Collections.Count > 0 ? savedMetadata.Collections[0] : null
        };

        try
        {
            var (nfoPath, json) = AudiobookImportService.BuildNfoJson(folderPath, snapshot);
            if (await _analysis.WriteTextFileAsync(nfoPath, json, cancellationToken) != null)
                Console.WriteLine($"[BookSplitService] Wrote NFO snapshot to {nfoPath}");
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[BookSplitService] Failed to write NFO snapshot: {ex.Message}");
        }

        return snapshot;
    }

    /// <summary>
    /// Merge NFO ground-truth over the Plex pre-split snapshot. NFO is treated as authoritative when
    /// it has a non-empty value for a field; otherwise the Plex-saved value is used as fallback.
    /// </summary>
    private static SavedBookMetadata BuildEffectiveMetadata(SavedBookMetadata saved, NfoMetadata nfo)
    {
        var nfoNarrators = new List<string>();
        if (!string.IsNullOrWhiteSpace(nfo.Narrator))
        {
            nfoNarrators.AddRange(nfo.Narrator.Split(new[] { ',', ';' }, StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries));
        }

        var nfoSummary = !string.IsNullOrWhiteSpace(nfo.Description) ? nfo.Description : nfo.Review;

        // The date the book sorts by. A date set by hand is kept.
        var year = nfo.Year ?? saved.Year;
        var inSeries = !string.IsNullOrWhiteSpace(nfo.Series) || !string.IsNullOrWhiteSpace(nfo.Collection);
        var releaseDate = year is > 0
            ? ReleaseDates.Keep(saved.ReleaseDate, year.Value, inSeries ? nfo.SeriesNumber : null, AudiobookImportService.NfoReleaseDate(nfo))
            : null;

        return new SavedBookMetadata
        {
            Title = !string.IsNullOrWhiteSpace(nfo.Title) ? nfo.Title : saved.Title,
            Author = !string.IsNullOrWhiteSpace(nfo.Author) ? nfo.Author : saved.Author,
            Summary = !string.IsNullOrWhiteSpace(nfoSummary) ? nfoSummary : saved.Summary,
            Studio = !string.IsNullOrWhiteSpace(nfo.Publisher) ? nfo.Publisher : saved.Studio,
            Year = year,
            ReleaseDate = releaseDate,
            Genres = nfo.Genres.Count > 0 ? nfo.Genres : saved.Genres,
            Narrators = nfoNarrators.Count > 0 ? nfoNarrators : saved.Narrators,
            Collections = !string.IsNullOrWhiteSpace(nfo.Collection)
                ? new List<string> { nfo.Collection }
                : saved.Collections,
            ThumbUrl = saved.ThumbUrl,  // NFO has no thumb; always use Plex value
            // Not a metadata field the NFO could know: the date Plex first saw the book. It fell
            // out of the merge, so the restore never wrote it back - Glenda Young's book turned up
            // as "recently added" while the verify step (which read the SAVED value) kept the .org.
            AddedAt = saved.AddedAt
        };
    }

    /// <summary>
    /// Update NFO file with post-split file count and total size while preserving all other metadata.
    /// </summary>
    private async Task UpdateNfoAfterSplitAsync(string folderPath, NfoMetadata groundTruth, List<string> outputFiles, CancellationToken cancellationToken)
    {
        try
        {
            // One listing of the folder gives every output's size; the files are wherever the split ran.
            var names = outputFiles.Select(Path.GetFileName).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var listing = await _files.ListAsync(folderPath, cancellationToken) ?? new List<FileSystemEntry>();
            var totalBytes = listing.Where(e => !e.IsDirectory && names.Contains(e.Name)).Sum(e => e.FileSize);

            var (nfoPath, json) = AudiobookImportService.BuildNfoJson(folderPath, groundTruth, fileCount: outputFiles.Count, totalSizeBytes: totalBytes);
            if (await _analysis.WriteTextFileAsync(nfoPath, json, cancellationToken) != null)
                Console.WriteLine($"[BookSplitService] Updated NFO: {outputFiles.Count} files, {totalBytes} bytes");
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[BookSplitService] Failed to update NFO post-split: {ex.Message}");
        }
    }

    /// <summary>
    /// Verify that Plex has all expected metadata fields after scan/restore. Returns missing fields if any.
    /// </summary>
    private static string Unix(int? seconds) => seconds is > 0
        ? DateTimeOffset.FromUnixTimeSeconds(seconds.Value).ToLocalTime().ToString("yyyy-MM-dd HH:mm")
        : "none";

    /// <summary>
    /// The new album must carry EVERYTHING the book had before the split - the saved Plex state merged
    /// with the NFO - or the .org original stays and the user is told which field is off. Plex creates
    /// a fresh album for the split tracks, so nothing survives on its own; every field here is one
    /// that RestoreBookMetadataAsync wrote back and this checks it landed.
    /// </summary>
    private async Task<VerifyResult> VerifyPlexBookAsync(string ratingKey, SavedBookMetadata expected, int? expectedAddedAt)
    {
        var missing = new List<string>();
        try
        {
            var plexBook = await _plexService.GetBookDetailsAsync(ratingKey);
            if (plexBook == null)
            {
                return new VerifyResult { Success = false, MissingFields = new List<string> { "book details (Plex returned null)" } };
            }

            static HashSet<string> Tags(IEnumerable<Tag>? tags) =>
                tags?.Select(t => t.tag ?? "").Where(t => t.Length > 0).Select(t => t.ToLowerInvariant()).ToHashSet() ?? new HashSet<string>();
            static bool Same(string? a, string? b) => string.Equals((a ?? "").Trim(), (b ?? "").Trim(), StringComparison.OrdinalIgnoreCase);

            if (expectedAddedAt is > 0 && plexBook.AddedAt != expectedAddedAt)
                missing.Add($"AddedAt (Plex has {Unix(plexBook.AddedAt)}, expected {Unix(expectedAddedAt)})");

            if (!string.IsNullOrEmpty(expected.Title) && !Same(plexBook.Title, expected.Title))
                missing.Add("Title");
            if (!string.IsNullOrEmpty(expected.Author) && !Same(plexBook.ParentTitle, expected.Author))
                missing.Add("Author");
            if (!string.IsNullOrWhiteSpace(expected.Summary) && !Same(plexBook.Summary, expected.Summary))
                missing.Add(string.IsNullOrWhiteSpace(plexBook.Summary) ? "Summary (empty)" : "Summary (differs)");
            if (!string.IsNullOrWhiteSpace(expected.Studio) && !Same(plexBook.Studio, expected.Studio))
                missing.Add("Publisher");
            if (expected.Year is > 0 && plexBook.Year != expected.Year)
                missing.Add("Year");
            if (expected.Year is > 0 && expected.ReleaseDate is { } date && plexBook.OriginallyAvailableAt != date)
                missing.Add($"Release date (Plex has {plexBook.OriginallyAvailableAt ?? "none"}, expected {date})");

            var plexGenres = Tags(plexBook.Genre);
            foreach (var g in expected.Genres.Where(g => !string.IsNullOrWhiteSpace(g)))
                if (!plexGenres.Contains(g.ToLowerInvariant())) missing.Add($"Genre:{g}");

            var plexNarrators = Tags(plexBook.Style);
            foreach (var n in expected.Narrators.Where(n => !string.IsNullOrWhiteSpace(n)))
                if (!plexNarrators.Contains(n.ToLowerInvariant())) missing.Add($"Narrator:{n}");

            var plexCollections = Tags(plexBook.Collection);
            foreach (var c in expected.Collections.Where(c => !string.IsNullOrWhiteSpace(c)))
                if (!plexCollections.Contains(c.ToLowerInvariant())) missing.Add($"Collection:{c}");
        }
        catch (Exception ex)
        {
            missing.Add($"verify failed: {ex.Message}");
        }

        return new VerifyResult { Success = missing.Count == 0, MissingFields = missing };
    }
    private class VerifyResult
    {
        public bool Success { get; set; }
        public List<string> MissingFields { get; set; } = new();
    }
}

/// <summary>
/// Progress information for book split operation
/// </summary>
public class BookSplitProgress
{
    public string Step { get; set; } = "";
    public double Percent { get; set; }
    public int CurrentChapter { get; set; }
    public int TotalChapters { get; set; }
    public TimeSpan? ElapsedTime { get; set; }
    public DateTime? EstimatedCompletionTime { get; set; }
}

/// <summary>
/// Result of a book split operation
/// </summary>
public class BookSplitResult
{
    public bool Success { get; set; }
    public string? Error { get; set; }
    public string? Warning { get; set; }
    public SavedBookMetadata? SavedMetadata { get; set; }
    public List<string> CreatedFiles { get; set; } = new();
    public string? BackupFilePath { get; set; }
    public string? NewRatingKey { get; set; }
}

/// <summary>
/// Saved metadata from a book for restoration after split
/// </summary>
public class SavedBookMetadata
{
    public string? Title { get; set; }
    public string? Author { get; set; }
    public string? Summary { get; set; }
    public string? Studio { get; set; }
    public int? Year { get; set; }

    /// <summary>Plex's originallyAvailableAt, yyyy-MM-dd - what the author's books sort by.</summary>
    public string? ReleaseDate { get; set; }
    public List<string> Genres { get; set; } = new();
    public List<string> Narrators { get; set; } = new();
    public List<string> Collections { get; set; } = new();
    public string? ThumbUrl { get; set; }

    /// <summary>When Plex first added the book, unix seconds. The split creates a new album; this is written back so it does not look new.</summary>
    public int? AddedAt { get; set; }
}
