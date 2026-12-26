using System.IO;

namespace PlxBookCompanion.Services;

/// <summary>
/// Move Book against the mounted folders, through <see cref="AudiobookImportService"/> - the behaviour
/// the page has always had, lifted out of it so the two modes are the same shape. The directory
/// reads that used to sit in the page (category folders, file counts, target inspection, NFO
/// relocation) live here now, which is what makes them replaceable.
/// </summary>
public class LocalPendingBookSource(AudiobookImportService importService, SettingsService settingsService) : IPendingBookSource
{
    /// <summary>What Move Book counts as a book's audio when measuring a folder. Matches the page's list.</summary>
    private static readonly string[] AudioExtensions = { ".mp3", ".m4a", ".m4b", ".flac" };

    public string DisplayName => "local disk";

    // ------------------------------------------------------------------ reachability

    public bool IsConnected => importService.IsConnected;
    public string? InaccessiblePath => importService.InaccessiblePath;

    public Task<bool> TryReconnectAsync(CancellationToken cancellationToken = default)
        => Task.FromResult(importService.TryReconnect());

    public Task<bool> RequestAccessAsync(CancellationToken cancellationToken = default)
        => importService.RequestFolderAccessAsync();

    public string DoneFolderPath => importService.GetDoneFolderPath();
    public string NfoBasePath => importService.GetNfoBasePath();

    // ------------------------------------------------------------------ the pending list

    public Task<List<PendingAudiobook>> ScanDoneFolderAsync(bool forceRefresh, CancellationToken cancellationToken = default)
        => Task.Run(() =>
        {
            var books = importService.ScanDoneFolder(useCache: !forceRefresh);

            // Books in the current Done layout get their library from their path. Anything left is an
            // old flat-layout book: its library is whichever NFO category folder holds its file
            // (folder-as-truth) - a cheap existence probe per category, no file content read.
            var unresolved = books.Where(b => b.TargetLibrary == null).ToList();
            if (unresolved.Count == 0) return books;

            var libraryByCategory = LibraryByCategory();
            var nfoBasePath = NfoBasePath;
            var categoryFolders = Directory.Exists(nfoBasePath) ? Directory.GetDirectories(nfoBasePath) : Array.Empty<string>();

            foreach (var book in unresolved)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    var category = importService.ResolveNfoCategory(book, categoryFolders);
                    if (!string.IsNullOrEmpty(category))
                    {
                        book.TargetLibrary = libraryByCategory.TryGetValue(category, out var title) ? title : category;
                    }
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[PendingBooks] Could not resolve the library for '{book.Title}': {ex.Message}");
                }
            }

            return books;
        }, cancellationToken);

    public Task<int> ApplyNfoAsync(IReadOnlyList<PendingAudiobook> books, string? onlyCategory, CancellationToken cancellationToken = default)
        => Task.Run(() => importService.ApplyNfoTo(books, onlyCategory), cancellationToken);

    public void ClearCaches()
    {
        importService.ClearCache();
        importService.ClearNfoIndex();
    }

    // ------------------------------------------------------------------ one book

    public Task<(int FileCount, long TotalBytes)> MeasureAsync(PendingAudiobook book, CancellationToken cancellationToken = default)
        => Task.Run(() =>
        {
            try
            {
                var files = Directory.GetFiles(book.SourcePath)
                    .Where(f => AudioExtensions.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase))
                    .ToArray();
                return (files.Length, files.Sum(f => new FileInfo(f).Length));
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[PendingBooks] Could not measure {book.SourcePath}: {ex.Message}");
                return (0, 0L);
            }
        }, cancellationToken);

    public Task<NfoMetadata?> FindNfoAsync(PendingAudiobook book, bool exactOnly, CancellationToken cancellationToken = default)
        => Task.Run(() =>
        {
            var searchTitle = SearchTitle(book);

            // Exact file name (the format Prepare Book writes) - one File.Exists.
            var nfo = importService.FindNfoByExactFilename(book.Author, AudiobookImportService.BuildNfoFileNameBase(book.Author, searchTitle));
            if (nfo != null) return nfo;

            // The embedded folderName: lossless, scoped to the author folder.
            if (!string.IsNullOrEmpty(book.FolderName))
            {
                nfo = importService.FindNfoByFolderName(book.Author, book.FolderName);
                if (nfo != null) return nfo;
            }

            if (exactOnly) return null;

            // Fuzzy word-score search across every category, then the files' own ID3 tags.
            return importService.FindMetadata(book.Author, searchTitle, book.TargetLibrary ?? "", book.SourcePath);
        }, cancellationToken);

    public Task<NfoMetadata?> FindNfoByTitleAsync(string author, string title, CancellationToken cancellationToken = default)
        => Task.Run(() => importService.FindNfoMetadata(author, title, ""), cancellationToken);

    public Task<(byte[] Data, string MimeType)?> LoadCoverAsync(PendingAudiobook book, NfoMetadata? nfo, CancellationToken cancellationToken = default)
        => Task.Run(() => importService.LoadCoverImage(book.SourcePath, nfo), cancellationToken);

    // ------------------------------------------------------------------ writing

    public async Task<MetadataEditResult> ApplyMetadataEditAsync(PendingAudiobook book, NfoMetadata? nfo, PendingBookEdit edit, IProgress<string>? status = null, CancellationToken cancellationToken = default)
    {
        var result = await importService.ApplyMetadataEditAsync(book, nfo, edit, status);
        if (result.Success)
        {
            // The service mutates book and nfo in place; report where they are now, and say what
            // happened in the same words the server uses.
            result.NewSourcePath = book.SourcePath;
            result.NewNfoPath = nfo?.FilePath;
            result.Summary = $"{result.FilesTagged} files re-tagged"
                             + (result.FilesRenamed > 0 ? $", {result.FilesRenamed} files renamed" : "")
                             + (result.FolderRenamed ? ", folder renamed" : "")
                             + (result.NfoUpdated ? ", NFO updated" : ", NFO not updated");
        }
        return result;
    }

    public Task<ImportTargetInfo> InspectImportTargetAsync(PendingAudiobook book, string libraryFolderPath, CancellationToken cancellationToken = default)
        => Task.Run(() =>
        {
            var info = new ImportTargetInfo();

            try
            {
                if (Directory.Exists(book.SourcePath))
                {
                    info.SourceFiles = Directory.GetFiles(book.SourcePath).Select(Path.GetFileName).Select(n => n!).ToList();
                }

                info.TargetPath = importService.CalculateTargetPath(book, libraryFolderPath);
                if (info.TargetPath != null && Directory.Exists(info.TargetPath))
                {
                    info.Exists = true;
                    info.TargetFiles = Directory.GetFiles(info.TargetPath).Select(Path.GetFileName).Select(n => n!).ToList();
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[PendingBooks] Could not inspect the import target: {ex.Message}");
            }

            return info;
        }, cancellationToken);

    public Task<ImportResult> ImportAsync(PendingAudiobook book, string libraryFolderPath, IProgress<ImportProgress>? progress = null, CancellationToken cancellationToken = default)
        => importService.ImportAudiobookAsync(book, libraryFolderPath, progress);

    public Task<string> ReassignNfoAsync(string nfoFilePath, string targetLibraryTitle, string? categoryFolder, CancellationToken cancellationToken = default)
        => Task.Run(() =>
        {
            // 1. The embedded JSON the next scan reads. If this throws, the change truly didn't persist.
            AudiobookImportService.UpdateNfoHtmlJson(nfoFilePath, json =>
            {
                json["targetLibrary"] = targetLibraryTitle;
                if (!string.IsNullOrEmpty(categoryFolder))
                    json["targetFolder"] = categoryFolder;
            });

            if (string.IsNullOrEmpty(categoryFolder))
            {
                Console.WriteLine($"[PendingBooks] No category for '{targetLibraryTitle}'; updated JSON only, left NFO at {nfoFilePath}");
                return nfoFilePath;
            }

            // 2. Relocate the file under the new library so there is one NFO in the right folder. A move
            //    failure is non-fatal: the JSON already says the right thing and the scan finds the file
            //    by folderName wherever it is.
            try
            {
                var authorFolderName = Path.GetFileName(Path.GetDirectoryName(nfoFilePath) ?? "");
                var newDir = Path.Combine(NfoBasePath, categoryFolder, authorFolderName);
                var newPath = Path.Combine(newDir, Path.GetFileName(nfoFilePath));

                if (string.Equals(Path.GetFullPath(newPath), Path.GetFullPath(nfoFilePath), StringComparison.OrdinalIgnoreCase))
                    return nfoFilePath;

                Directory.CreateDirectory(newDir);
                if (File.Exists(newPath))
                    File.Delete(newPath); // a stale duplicate would confuse the next scan
                File.Move(nfoFilePath, newPath);

                var oldDir = Path.GetDirectoryName(nfoFilePath);
                if (!string.IsNullOrEmpty(oldDir) && Directory.Exists(oldDir)
                    && !Directory.EnumerateFileSystemEntries(oldDir).Any(e => !Path.GetFileName(e).StartsWith('.')))
                {
                    Directory.Delete(oldDir, recursive: true);
                }

                return newPath;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[PendingBooks] NFO JSON updated but move failed ({nfoFilePath} -> {categoryFolder}): {ex.Message}");
                return nfoFilePath;
            }
        }, cancellationToken);

    // ------------------------------------------------------------------ helpers

    /// <summary>Title plus series, the way Prepare Book named the NFO.</summary>
    internal static string SearchTitle(PendingAudiobook book)
    {
        if (string.IsNullOrEmpty(book.Series)) return book.Title;
        return book.SeriesNumber.HasValue
            ? $"{book.Title} - {book.Series} {book.SeriesNumber}"
            : $"{book.Title} - {book.Series}";
    }

    /// <summary>Category folder name ("English") to Plex library title, from the library mappings.</summary>
    internal Dictionary<string, string> LibraryByCategory()
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var m in settingsService.Settings.LibraryMappings.Values)
        {
            if (string.IsNullOrEmpty(m.LocalFolderPath)) continue;
            var category = Path.GetFileName(m.LocalFolderPath.TrimEnd('/', '\\'));
            if (!string.IsNullOrEmpty(category) && !map.ContainsKey(category))
                map[category] = m.PlexLibraryTitle;
        }
        return map;
    }
}
