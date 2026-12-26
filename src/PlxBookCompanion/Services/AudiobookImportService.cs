using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using PlxBookCompanion.Helpers;

namespace PlxBookCompanion.Services;

/// <summary>
/// Service for importing audiobooks from the download folder to Plex library
/// </summary>
public class AudiobookImportService
{
    /// <summary>
    /// Some NFO files store the year as "1992" rather than 1992. Strict number handling would throw,
    /// and a thrown parse means "no NFO" to every caller.
    /// </summary>
    private static readonly JsonSerializerOptions NfoJsonReadOptions = new()
    {
        NumberHandling = JsonNumberHandling.AllowReadingFromString
    };

    private readonly SettingsService _settingsService;
    private readonly FolderPickerService _folderPicker;

    // Cache for pending books scan
    private List<PendingAudiobook>? _cachedPendingBooks;
    private DateTime _cacheTime = DateTime.MinValue;
    private static readonly TimeSpan CacheExpiry = TimeSpan.FromMinutes(5);

    public bool IsConnected { get; private set; }

    /// <summary>
    /// Path that is currently inaccessible (for UI to show which folder needs access)
    /// </summary>
    public string? InaccessiblePath { get; private set; }

    public AudiobookImportService(SettingsService settingsService, FolderPickerService folderPicker)
    {
        _settingsService = settingsService;
        _folderPicker = folderPicker;
        IsConnected = CheckNetworkAccess();
    }

    /// <summary>
    /// Clear the cache to force a fresh scan
    /// </summary>
    public void ClearCache()
    {
        _cachedPendingBooks = null;
        _cacheTime = DateTime.MinValue;
    }

    /// <summary>
    /// Get the path to the "Done" folder where downloaded audiobooks wait for import
    /// </summary>
    public string GetDoneFolderPath()
    {
        return _settingsService.Settings.ReadyFolder;
    }

    /// <summary>
    /// Get the path to the NFO metadata folder
    /// </summary>
    public string GetNfoBasePath()
    {
        return _settingsService.Settings.NfoFolder;
    }

    /// <summary>
    /// Get available library folders (categories) from settings
    /// </summary>
    public List<string> GetAvailableLibraries()
    {
        return _settingsService.GetConfiguredLibraryFolders().ToList();
    }

    /// <summary>
    /// Scan the Done folder for audiobook folders
    /// </summary>
    public List<PendingAudiobook> ScanDoneFolder(bool useCache = true)
    {
        // Return cached result if valid
        if (useCache && _cachedPendingBooks != null && DateTime.Now - _cacheTime < CacheExpiry)
        {
            Console.WriteLine($"[AudiobookImportService] Using cached pending books ({_cachedPendingBooks.Count} items)");
            return _cachedPendingBooks;
        }

        var result = new List<PendingAudiobook>();
        var donePath = GetDoneFolderPath();

        if (!Directory.Exists(donePath))
        {
            Console.WriteLine($"Done folder does not exist: {donePath}");
            return result;
        }

        // Map category folder names (e.g. "English") -> Plex library title. A top-level Done folder whose
        // name is a known category is the NEW layout (Done/<category>/<author>/<book>) and its books get
        // their library straight from the path; anything else is the OLD flat layout (Done/<author>/<book>)
        // and is resolved later via the NFO lookup.
        var libraryByCategory = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var m in _settingsService.Settings.LibraryMappings.Values)
        {
            if (string.IsNullOrEmpty(m.LocalFolderPath)) continue;
            var cat = Path.GetFileName(m.LocalFolderPath.TrimEnd('/', '\\'));
            if (!string.IsNullOrEmpty(cat) && !libraryByCategory.ContainsKey(cat))
                libraryByCategory[cat] = m.PlexLibraryTitle;
        }

        // NOTE: no NFO reading here. Reading ~550 NFO headers over the network share costs about
        // 15 seconds, which used to be paid before the list could render. The scan now returns what
        // the folder names give, and ApplyNfoTo fills in the saved metadata afterwards.
        try
        {
            // @eaDir and dotfolders are skipped at every level - SMB usually hides them from the Mac,
            // but not always, and the server sees them on the raw disk.
            foreach (var topDir in UserFolders(donePath))
            {
                var topName = Path.GetFileName(topDir);

                if (libraryByCategory.TryGetValue(topName, out var libraryTitle))
                {
                    // New layout: Done/<category>/<author>/<book> — library known from the path.
                    foreach (var authorDir in UserFolders(topDir))
                    {
                        var authorName = Path.GetFileName(authorDir);
                        foreach (var bookDir in UserFolders(authorDir))
                        {
                            var audiobook = ParseBookFolder(bookDir, authorName, Path.GetFileName(bookDir));
                            if (audiobook != null)
                            {
                                audiobook.TargetLibrary = libraryTitle;
                                result.Add(audiobook);
                            }
                        }
                    }
                }
                else
                {
                    // Old flat layout: Done/<author>/<book> — TargetLibrary resolved later via NFO lookup.
                    var authorName = topName;
                    foreach (var bookDir in UserFolders(topDir))
                    {
                        var audiobook = ParseBookFolder(bookDir, authorName, Path.GetFileName(bookDir));
                        if (audiobook != null)
                            result.Add(audiobook);
                    }
                }
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Error scanning Done folder: {ex.Message}");
        }

        // Cache the result
        _cachedPendingBooks = result;
        _cacheTime = DateTime.Now;
        Console.WriteLine($"[AudiobookImportService] Cached {result.Count} pending books");

        return result;
    }

    /// <summary>
    /// Parse a book folder to extract metadata
    /// Format: "Author Name (Year) - Book Title - Series Name N"
    /// </summary>
    /// <summary>
    /// Overwrites the values guessed from the folder name with what is actually saved in the book's NFO.
    /// The folder name is a convention, not data: a title that contains a hyphen ("Catch-22",
    /// "Spider-Man: Forever Young") cannot be split back into title and series without guessing,
    /// and guessing produced a series that was never entered. When an NFO exists it is the record of what
    /// was decided for the book, so it wins outright.
    /// </summary>
    private static void ApplyNfo(PendingAudiobook book, Dictionary<string, NfoHeader> nfoIndex)
    {
        if (string.IsNullOrEmpty(book.FolderName)) return;

        if (HeaderFor(book, nfoIndex) is not { } nfo) return;

        book.FromNfo = true;
        book.NfoPath = nfo.FilePath;

        if (!string.IsNullOrWhiteSpace(nfo.Author)) book.Author = nfo.Author;
        if (nfo.Year is > 0) book.Year = nfo.Year.Value;

        // Series is deliberately assigned even when empty: an NFO that says "no series" must clear the
        // one the folder-name parse invented.
        book.Series = string.IsNullOrWhiteSpace(nfo.Series) ? null : nfo.Series;
        // A sequenceNo of 0 (or missing) means "part of this series, position unknown". Showing it as
        // "#0" or defaulting it to "#1" would assert an order the NFO never claimed, so it stays blank.
        book.SeriesNumber = book.Series != null && nfo.SeriesNumber is > 0 ? nfo.SeriesNumber : null;

        if (!string.IsNullOrWhiteSpace(nfo.Title))
            book.Title = StripSeriesSuffix(nfo.Title, book.Series, book.SeriesNumber);
    }

    /// <summary>
    /// NFO titles carry the series as a suffix ("White Nights - Shetland 2") because that is how the book
    /// folder and Plex title are built. The list shows title and series in separate fields, so the suffix
    /// is removed here — using the series name the NFO already stores, never by splitting on a hyphen.
    /// </summary>
    /// <summary>
    /// "Dune - The Dune Sequence 12" back to "Dune". Prepare Book writes the series into the NFO
    /// title; the pending book, the folder name and the edit dialog all work with the bare title,
    /// and the edit path re-appends the series itself - so a title that still carries it gets it
    /// twice.
    /// </summary>
    public static string StripSeriesSuffix(string title, string? series, int? seriesNumber)
    {
        if (string.IsNullOrWhiteSpace(series)) return title;

        foreach (var suffix in seriesNumber.HasValue
                     ? new[] { $" - {series} {seriesNumber}", $" - {series}" }
                     : new[] { $" - {series}" })
        {
            if (title.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            {
                var stripped = title.Substring(0, title.Length - suffix.Length).Trim();
                if (stripped.Length > 0) return stripped;
            }
        }

        return title;
    }

    private PendingAudiobook? ParseBookFolder(string folderPath, string authorName, string folderName)
    {
        try
        {
            // Try to parse folder name: "Author (Year) - Title - Series N"
            // The separator after the year stays loose (some folders are written "(2022) -Titel"), but a
            // SERIES separator requires spaces on both sides. Without that, "Nils Karlsson-Pyssling flyttar
            // in" parsed as title "Nils Karlsson" + series "Pyssling flyttar in".
            var match = Regex.Match(folderName, @"^(.+?)\s*\((\d{4})\)\s*-\s*(.+?)(?:\s+-\s+(.+))?$");

            string title;
            string? series = null;
            int? seriesNumber = null;
            int year = 0;

            if (match.Success)
            {
                year = int.Parse(match.Groups[2].Value);
                title = match.Groups[3].Value.Trim();

                if (match.Groups[4].Success)
                {
                    var seriesPart = match.Groups[4].Value.Trim();
                    // Try to extract series number from end
                    var seriesMatch = Regex.Match(seriesPart, @"^(.+?)\s+(\d+)$");
                    if (seriesMatch.Success)
                    {
                        series = seriesMatch.Groups[1].Value.Trim();
                        seriesNumber = int.Parse(seriesMatch.Groups[2].Value);
                    }
                    else
                    {
                        series = seriesPart;
                    }
                }
            }
            else
            {
                // Can't parse, use folder name as title
                title = folderName;
            }

            // Don't count files here - it's slow over network shares
            // File count and sizes are calculated when the book is selected
            return new PendingAudiobook
            {
                SourcePath = folderPath,
                FolderName = folderName,
                Author = authorName,
                Title = title,
                Year = year,
                Series = series,
                SeriesNumber = seriesNumber,
                FileCount = -1, // Unknown until selected
                AddedAt = SafeFolderWriteTime(folderPath),
                TotalSizeBytes = 0
            };
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Error parsing book folder {folderPath}: {ex.Message}");
            return null;
        }
    }

    /// <summary>
    /// Build the NFO filename base ("{Author}.{Title}" with spaces replaced by dots) used both when
    /// writing the NFO file and when looking it up, so the two always agree. Strips characters that are
    /// invalid in a filename or act as path separators — e.g. a "/" in a title like "Fact/Fiction"
    /// would otherwise be interpreted as a directory and make Path.Combine create a phantom sub-folder,
    /// failing with IO_PathNotFound. Replaces "/", "\" and ":" with "-" (matching SanitizeFileName) and
    /// drops the remaining Windows-invalid characters so the file is also valid on NAS shares.
    /// </summary>
    public static string BuildNfoFileNameBase(string author, string title)
    {
        var name = $"{author}.{title}".Replace(" ", ".").Replace(".-.", "-").Replace("..", ".");
        name = name.Replace('/', '-').Replace('\\', '-').Replace(':', '-');
        foreach (var c in new[] { '*', '?', '"', '<', '>', '|' })
            name = name.Replace(c.ToString(), "");
        return name.Replace("..", ".").Trim().Trim('.', '-');
    }

    /// <summary>
    /// Find NFO file by exact filename (same format as PrepareAudiobook creates)
    /// Searches all library folders for: {Author}.{Title}.html
    /// </summary>
    public NfoMetadata? FindNfoByExactFilename(string authorName, string nfoFileNameBase)
    {
        var nfoBasePath = GetNfoBasePath();
        if (!Directory.Exists(nfoBasePath))
        {
            Console.WriteLine($"[NFO Exact] NFO base path does not exist: {nfoBasePath}");
            return null;
        }

        var expectedFilename = $"{nfoFileNameBase}.html";
        Console.WriteLine($"[NFO Exact] Looking for: {expectedFilename}");

        // Search all library folders
        foreach (var libraryFolder in Directory.GetDirectories(nfoBasePath))
        {
            // Search author folders
            foreach (var authorFolder in Directory.GetDirectories(libraryFolder))
            {
                var authorFolderName = Path.GetFileName(authorFolder);
                // Match author folder (case-insensitive, handle variations like "Jussi Adler-Olsen" vs "Jussi Adler Olsen")
                var normalizedAuthorFolder = authorFolderName.Replace("-", " ").Replace("  ", " ");
                var normalizedAuthorName = authorName.Replace("-", " ").Replace("  ", " ");

                if (string.Equals(normalizedAuthorFolder, normalizedAuthorName, StringComparison.OrdinalIgnoreCase))
                {
                    var nfoFilePath = Path.Combine(authorFolder, expectedFilename);
                    Console.WriteLine($"[NFO Exact] Checking: {nfoFilePath}");

                    if (File.Exists(nfoFilePath))
                    {
                        Console.WriteLine($"[NFO Exact] FOUND: {nfoFilePath}");
                        return ParseNfoHtmlFile(nfoFilePath);
                    }
                }
            }
        }

        Console.WriteLine($"[NFO Exact] Not found: {expectedFilename}");
        return null;
    }

    /// <summary>
    /// Read just targetLibrary + folderName from an NFO WITHOUT loading the embedded base64 cover image
    /// (serialized after both fields and often hundreds of KB). Reads only up to the folderName field, so
    /// it never transfers the big base64 blob — this is what keeps the Move Book load fast even for large
    /// existing NFOs.
    /// </summary>
    public (string? TargetLibrary, string? FolderName) ReadNfoHeader(string filePath)
    {
        var h = ReadNfoHeaderFull(filePath);
        return (h?.TargetLibrary, h?.FolderName);
    }

    /// <summary>
    /// Reads the saved metadata out of an NFO without loading the whole file. Every field we need sits
    /// before the base64 cover thumbnail, so the read stops there — a full NFO is ~40 KB, of which ~35 KB
    /// is the thumbnail, and these files live on a network share.
    /// This is what the pending list displays: the NFO is the record of what was decided for the book.
    /// Nothing here is re-derived from the folder name.
    /// </summary>
    /// <summary>
    /// createdAt is written after the embedded cover, where the header read stops - so it is read from
    /// the file's tail rather than by reading the whole image. The server does the same.
    /// </summary>
    private static string? TailCreatedAt(string filePath)
    {
        const int tail = 32 * 1024;
        using var stream = File.OpenRead(filePath);
        if (stream.Length > tail) stream.Seek(-tail, SeekOrigin.End);
        using var reader = new StreamReader(stream);
        var m = Regex.Match(reader.ReadToEnd(), "\"createdAt\"\\s*:\\s*\"([^\"]*)\"");
        return m.Success ? m.Groups[1].Value : null;
    }

    public NfoHeader? ReadNfoHeaderFull(string filePath)
    {
        try
        {
            var sb = new System.Text.StringBuilder();
            var buffer = new char[8192];
            using (var reader = new StreamReader(filePath))
            {
                int read;
                while ((read = reader.Read(buffer, 0, buffer.Length)) > 0)
                {
                    sb.Append(buffer, 0, read);
                    var s = sb.ToString();
                    // coverImageBase64 comes after every field we read, so it marks the end of useful data.
                    if (s.Contains("\"coverImageBase64\""))
                        break;
                    if (sb.Length > 1_048_576) break; // safety cap for pathological files
                }
            }
            var content = sb.ToString();
            // Capture the FULL JSON string literal (handling escapes) and JSON-decode it, so values
            // serialized with \uXXXX escapes (e.g. "H\u00F6rb\u00FCcher") come back as the real text
            // ("Hörbücher") and match the selected library. A raw regex capture would leave the
            // umlaut escaped and the filter would never match it.
            string? Str(string field)
                => DecodeJsonString(Regex.Match(content, "\"" + field + "\"\\s*:\\s*(\"(?:[^\"\\\\]|\\\\.)*\")"));
            int? Num(string field)
            {
                var m = Regex.Match(content, "\"" + field + "\"\\s*:\\s*(-?\\d+)");
                return m.Success && int.TryParse(m.Groups[1].Value, out var v) ? v : null;
            }

            // folderName is absent in NFOs written before that field existed; those are matched by file name.
            var folderName = Str("folderName") ?? "";

            // year is written as a number by current PlxBookCompanion but as a string by older ones.
            var year = Num("year") ?? (int.TryParse(Str("year"), out var ys) ? ys : (int?)null);

            return new NfoHeader
            {
                FilePath = filePath,
                FolderName = folderName,
                TargetLibrary = Str("targetLibrary"),
                Title = Str("title"),
                Author = Str("author"),
                Narrator = Str("narrator"),
                Publisher = Str("publisher"),
                Year = year,
                Collection = Str("collection"),
                Series = Str("series"),
                SeriesNumber = Num("sequenceNo"),
                CreatedAt = Str("createdAt") ?? TailCreatedAt(filePath)
            };
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[NFO Header] Error reading {filePath}: {ex.Message}");
            return null;
        }
    }

    /// <summary>
    /// One pass over the NFO tree, keyed by the Done folder name each NFO was written for. Built once per
    /// scan so the pending list can show saved metadata without a lookup per book.
    /// </summary>
    private readonly Dictionary<string, NfoHeader> _nfoIndex = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _indexedCategories = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _nfoIndexLock = new();

    /// <summary>Drops the cached NFO index so the next enrichment re-reads it.</summary>
    public void ClearNfoIndex()
    {
        lock (_nfoIndexLock) { _nfoIndex.Clear(); _indexedCategories.Clear(); }
    }

    /// <summary>
    /// Reads the NFO headers for one category folder (or all of them) into the cached index.
    /// The files live on a network share where each open costs ~18 ms, so they are read in
    /// parallel; that turns ~15 seconds of waiting into about two.
    /// </summary>
    public Dictionary<string, NfoHeader> BuildNfoIndexByFolderName(string? onlyCategory = null)
    {
        var nfoBasePath = GetNfoBasePath();
        if (!Directory.Exists(nfoBasePath)) return SnapshotIndex();

        var key = onlyCategory ?? "*";
        lock (_nfoIndexLock)
        {
            if (_indexedCategories.Contains(key) || _indexedCategories.Contains("*"))
                return SnapshotIndex();
        }

        try
        {
            var categories = Directory.GetDirectories(nfoBasePath)
                .Where(c => onlyCategory == null ||
                            string.Equals(Path.GetFileName(c), onlyCategory, StringComparison.OrdinalIgnoreCase))
                .ToArray();

            var files = new System.Collections.Concurrent.ConcurrentBag<string>();
            Parallel.ForEach(categories, new ParallelOptions { MaxDegreeOfParallelism = 6 }, category =>
            {
                foreach (var authorFolder in Directory.GetDirectories(category))
                    foreach (var f in Directory.GetFiles(authorFolder, "*.html"))
                        files.Add(f);
            });

            var sw = System.Diagnostics.Stopwatch.StartNew();
            Parallel.ForEach(files, new ParallelOptions { MaxDegreeOfParallelism = 8 }, htmlFile =>
            {
                var written = File.GetLastWriteTimeUtc(htmlFile);
                var h = ReadNfoHeaderFull(htmlFile);
                if (h == null) return;
                h.WrittenUtc = written;
                lock (_nfoIndexLock)
                {
                    // Newer NFOs carry the exact Done folder name they were written for.
                    if (!string.IsNullOrEmpty(h.FolderName)) _nfoIndex.TryAdd(h.FolderName, h);
                    // Older NFOs (about a fifth) predate that field, so also key by the file name,
                    // which ApplyNfo can rebuild from the folder name without splitting title from series.
                    _nfoIndex.TryAdd(Path.GetFileName(htmlFile), h);
                }
            });
            sw.Stop();

            lock (_nfoIndexLock) { _indexedCategories.Add(key); _nfoIndexBuiltUtc = DateTime.UtcNow; }
            Console.WriteLine($"[NFO Index] {files.Count} files read in {sw.ElapsedMilliseconds}ms (category: {onlyCategory ?? "all"})");
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[NFO Index] Error building index: {ex.Message}");
        }

        return SnapshotIndex();
    }

    /// <summary>The NFO written for a book's folder, or null.</summary>
    private static NfoHeader? HeaderFor(PendingAudiobook book, Dictionary<string, NfoHeader> nfoIndex)
    {
        if (string.IsNullOrEmpty(book.FolderName)) return null;
        if (nfoIndex.TryGetValue(book.FolderName, out var nfo)) return nfo;

        // Older NFOs have no folderName, so rebuild the file name they were saved under. Everything
        // after "Author (Year) - " is used verbatim, which sidesteps the title/series split entirely.
        var m = Regex.Match(book.FolderName, @"^(.+?)\s*\((\d{4})\)\s*-\s*(.+)$");
        if (!m.Success) return null;
        var fileKey = BuildNfoFileNameBase(m.Groups[1].Value.Trim(), m.Groups[3].Value.Trim()) + ".html";
        return nfoIndex.GetValueOrDefault(fileKey);
    }

    private DateTime _nfoIndexBuiltUtc;

    /// <summary>
    /// True when a book's NFO was written after the index was: another app or the server can edit the
    /// same folders. One look at the date per pending book, not a new read of the whole tree.
    /// </summary>
    private bool IsIndexStale(IEnumerable<PendingAudiobook> books, Dictionary<string, NfoHeader> index)
    {
        // Just built. Also keeps a book that has no NFO at all from causing a new read every time.
        if (DateTime.UtcNow - _nfoIndexBuiltUtc < TimeSpan.FromMinutes(1)) return false;
        return books.Any(b => HeaderFor(b, index) is not { } h || File.GetLastWriteTimeUtc(h.FilePath) != h.WrittenUtc);
    }

    private Dictionary<string, NfoHeader> SnapshotIndex()
    {
        lock (_nfoIndexLock) return new Dictionary<string, NfoHeader>(_nfoIndex, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Fills in saved metadata for the given books. Call it after ScanDoneFolder so the list can be
    /// shown first; pass the category the user is looking at to read that folder before the rest.
    /// Returns how many books were updated.
    /// </summary>
    public int ApplyNfoTo(IEnumerable<PendingAudiobook> books, string? onlyCategory = null)
    {
        var list = books.ToList();
        var index = BuildNfoIndexByFolderName(onlyCategory);
        var reread = IsIndexStale(list, index);
        if (reread)
        {
            ClearNfoIndex();
            index = BuildNfoIndexByFolderName(onlyCategory);
        }
        var n = 0;
        foreach (var b in list)
        {
            if (b.FromNfo && !reread) continue;
            ApplyNfo(b, index);
            if (b.FromNfo) n++;
        }
        return n;
    }

    // Decode a captured JSON string literal (incl. \uXXXX / \" escapes) to its real text.
    private static string? DecodeJsonString(System.Text.RegularExpressions.Match m)
    {
        if (!m.Success) return null;
        try { return System.Text.Json.JsonSerializer.Deserialize<string>(m.Groups[1].Value); }
        catch { return m.Groups[1].Value.Trim('"'); }
    }

    /// <summary>
    /// Find an NFO by its embedded folderName (the exact "Done" book folder name it was created for),
    /// scoped to the book's author folder for speed. The lossless way to match a scanned book back to its
    /// NFO when the reconstructed filename diverges (parsed title/series run through two different
    /// sanitizers). Uses the cheap header read (no base64) — only a fallback when the fast filename match
    /// misses. Returns a minimal NfoMetadata (FilePath + TargetLibrary + FolderName) or null.
    /// </summary>
    public NfoMetadata? FindNfoByFolderName(string authorName, string folderName)
    {
        if (string.IsNullOrEmpty(folderName)) return null;
        var nfoBasePath = GetNfoBasePath();
        if (!Directory.Exists(nfoBasePath)) return null;

        var normalizedAuthorName = authorName.Replace("-", " ").Replace("  ", " ");
        foreach (var libraryFolder in Directory.GetDirectories(nfoBasePath))
        {
            foreach (var authorFolder in Directory.GetDirectories(libraryFolder))
            {
                var normalizedAuthorFolder = Path.GetFileName(authorFolder).Replace("-", " ").Replace("  ", " ");
                if (!string.Equals(normalizedAuthorFolder, normalizedAuthorName, StringComparison.OrdinalIgnoreCase))
                    continue;

                foreach (var htmlFile in Directory.GetFiles(authorFolder, "*.html"))
                {
                    var (lib, folder) = ReadNfoHeader(htmlFile);
                    if (string.Equals(folder, folderName, StringComparison.OrdinalIgnoreCase))
                    {
                        Console.WriteLine($"[NFO FolderName] FOUND: {htmlFile}");
                        return new NfoMetadata { FilePath = htmlFile, TargetLibrary = lib, FolderName = folder };
                    }
                }
            }
        }

        Console.WriteLine($"[NFO FolderName] Not found in author '{authorName}': {folderName}");
        return null;
    }

    /// <summary>
    /// Resolve which NFO category folder (e.g. "English") physically holds this book's NFO — folder-as-truth.
    /// Fast: a File.Exists probe per category by the reconstructed filename, with a stable-folderName fallback
    /// (header reads only) for divergent names. Returns the category folder name, or null if not found.
    /// </summary>
    public string? ResolveNfoCategory(PendingAudiobook book, string[] categoryFolders)
    {
        var searchTitle = book.Title;
        if (!string.IsNullOrEmpty(book.Series))
            searchTitle = book.SeriesNumber.HasValue
                ? $"{book.Title} - {book.Series} {book.SeriesNumber}"
                : $"{book.Title} - {book.Series}";
        var expectedFile = BuildNfoFileNameBase(book.Author, searchTitle) + ".html";

        foreach (var category in categoryFolders)
        {
            if (File.Exists(Path.Combine(category, book.Author, expectedFile)))
                return Path.GetFileName(category);
        }

        if (!string.IsNullOrEmpty(book.FolderName))
        {
            var match = FindNfoByFolderName(book.Author, book.FolderName)?.FilePath;
            if (!string.IsNullOrEmpty(match))
                return Path.GetFileName(Path.GetDirectoryName(Path.GetDirectoryName(match)) ?? "");
        }
        return null;
    }

    /// <summary>
    /// Find matching NFO metadata for an audiobook (searches ALL library folders)
    /// </summary>
    public NfoMetadata? FindNfoMetadata(string authorName, string bookTitle, string library)
    {
        var nfoBasePath = GetNfoBasePath();

        // Search ALL library folders, not just the selected one
        var libraryFolders = new List<string>();
        if (Directory.Exists(nfoBasePath))
        {
            libraryFolders.AddRange(Directory.GetDirectories(nfoBasePath));
        }

        Console.WriteLine($"[NFO Search] Searching {libraryFolders.Count} library folders for: {authorName} - {bookTitle}");

        foreach (var libraryFolder in libraryFolders)
        {
            var result = FindNfoInLibraryFolder(libraryFolder, authorName, bookTitle);
            if (result != null)
            {
                Console.WriteLine($"[NFO Search] Found in: {libraryFolder}");
                return result;
            }
        }

        Console.WriteLine($"No matching NFO file found for: {authorName} - {bookTitle}");
        return null;
    }

    /// <summary>
    /// Search for NFO in a specific library folder
    /// </summary>
    private NfoMetadata? FindNfoInLibraryFolder(string libraryNfoPath, string authorName, string bookTitle)
    {
        if (!Directory.Exists(libraryNfoPath))
        {
            return null;
        }

        // Normalize author name for comparison
        var normalizedAuthor = NormalizeForComparison(authorName);
        Console.WriteLine($"[NFO Search] Looking for author '{authorName}' (normalized: '{normalizedAuthor}') in {libraryNfoPath}");

        // Find author folder (case-insensitive, with fuzzy matching)
        string? authorFolder = null;
        foreach (var dir in Directory.GetDirectories(libraryNfoPath))
        {
            var dirName = Path.GetFileName(dir);
            var normalizedDirName = NormalizeForComparison(dirName);

            // Exact match
            if (normalizedDirName == normalizedAuthor)
            {
                authorFolder = dir;
                Console.WriteLine($"[NFO Search] Exact author match: {dirName}");
                break;
            }

            // Contains match (either direction)
            if (normalizedDirName.Contains(normalizedAuthor) || normalizedAuthor.Contains(normalizedDirName))
            {
                authorFolder = dir;
                Console.WriteLine($"[NFO Search] Partial author match: {dirName}");
                break;
            }
        }

        if (authorFolder == null)
        {
            Console.WriteLine($"[NFO Search] No author folder found for '{authorName}'");
            return null;
        }

        var normalizedTitle = NormalizeForComparison(bookTitle);

        // First try HTML/JSON files (preferred format)
        var jsonResult = FindNfoJsonFile(authorFolder, normalizedTitle, bookTitle);
        if (jsonResult != null)
        {
            return jsonResult;
        }

        // Fall back to TXT files - using scoring approach
        var titleWords = bookTitle.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Where(w => w.Length > 3)
            .Select(w => NormalizeForComparison(w))
            .ToList();
        var firstSignificantWord = titleWords.FirstOrDefault() ?? "";

        var txtCandidates = new List<(string file, int score)>();

        foreach (var file in Directory.GetFiles(authorFolder, "*.txt"))
        {
            var fileName = Path.GetFileNameWithoutExtension(file);
            var normalizedFileName = NormalizeForComparison(fileName.Replace(".", " "));

            // Exact/contains match - highest score
            if (normalizedFileName.Contains(normalizedTitle) || normalizedTitle.Contains(normalizedFileName))
            {
                txtCandidates.Add((file, 100));
                continue;
            }

            // Word match - must include first significant word
            var matchCount = titleWords.Count(word => normalizedFileName.Contains(word));
            var hasFirstWord = !string.IsNullOrEmpty(firstSignificantWord) && normalizedFileName.Contains(firstSignificantWord);
            if (hasFirstWord && matchCount >= 2)
            {
                var score = 50 + (matchCount * 10);
                txtCandidates.Add((file, score));
            }
        }

        // Return best TXT candidate
        if (txtCandidates.Count > 0)
        {
            var best = txtCandidates.OrderByDescending(c => c.score).First();
            Console.WriteLine($"[NFO Search] Best TXT match (score {best.score}): {best.file}");
            return ParseNfoFile(best.file);
        }

        return null;
    }

    /// <summary>
    /// Find and parse a JSON NFO file (from HTML or legacy JSON format)
    /// Uses scoring to find best match instead of returning first match
    /// </summary>
    private NfoMetadata? FindNfoJsonFile(string authorFolder, string normalizedTitle, string bookTitle)
    {
        var titleWords = bookTitle.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Where(w => w.Length > 3)
            .Select(w => NormalizeForComparison(w))
            .ToList();

        // Get the first significant word for stricter matching
        var firstSignificantWord = titleWords.FirstOrDefault() ?? "";

        Console.WriteLine($"[NFO Search] Looking for: '{bookTitle}' (normalized: '{normalizedTitle}')");
        Console.WriteLine($"[NFO Search] Title words: {string.Join(", ", titleWords)}");
        Console.WriteLine($"[NFO Search] First significant word: '{firstSignificantWord}'");
        Console.WriteLine($"[NFO Search] In folder: {authorFolder}");

        // Collect all candidates with their scores
        var candidates = new List<(NfoMetadata result, int score, string reason)>();

        // First try HTML files (new format with embedded JSON)
        var htmlFiles = Directory.GetFiles(authorFolder, "*.html");
        Console.WriteLine($"[NFO Search] Found {htmlFiles.Length} HTML files");

        foreach (var file in htmlFiles)
        {
            var fileName = Path.GetFileNameWithoutExtension(file);
            var normalizedFileName = NormalizeForComparison(fileName.Replace(".", " "));
            Console.WriteLine($"[NFO Search] Checking HTML: '{fileName}' (normalized: '{normalizedFileName}')");

            // Check exact match or contains - highest score
            if (normalizedFileName.Contains(normalizedTitle) || normalizedTitle.Contains(normalizedFileName))
            {
                Console.WriteLine($"[NFO Search] Candidate (contains): {file}");
                var result = ParseNfoHtmlFile(file);
                if (result != null)
                {
                    candidates.Add((result, 100, "filename contains full title"));
                    continue;
                }
            }

            // Check word match - must include first significant word
            var matchCount = titleWords.Count(word => normalizedFileName.Contains(word));
            var hasFirstWord = !string.IsNullOrEmpty(firstSignificantWord) && normalizedFileName.Contains(firstSignificantWord);
            Console.WriteLine($"[NFO Search] Word match count: {matchCount}/{titleWords.Count}, hasFirstWord: {hasFirstWord}");

            if (hasFirstWord && matchCount >= 2)
            {
                Console.WriteLine($"[NFO Search] Candidate (words+firstWord): {file}");
                var result = ParseNfoHtmlFile(file);
                if (result != null)
                {
                    // Score based on percentage of words matched
                    var score = 50 + (matchCount * 10);
                    candidates.Add((result, score, $"filename words ({matchCount}/{titleWords.Count})"));
                    continue;
                }
            }

            // Also try matching against title inside the HTML file (parse and check)
            var htmlResult = ParseNfoHtmlFile(file);
            if (htmlResult != null)
            {
                var nfoTitle = NormalizeForComparison(htmlResult.Title ?? "");
                if (!string.IsNullOrEmpty(nfoTitle))
                {
                    // Check if NFO title matches book title
                    if (nfoTitle.Contains(normalizedTitle) || normalizedTitle.Contains(nfoTitle))
                    {
                        Console.WriteLine($"[NFO Search] Candidate (internal title '{htmlResult.Title}'): {file}");
                        candidates.Add((htmlResult, 90, "internal title contains"));
                        continue;
                    }

                    // Check word overlap with NFO title - must include first significant word
                    var nfoTitleMatchCount = titleWords.Count(word => nfoTitle.Contains(word));
                    var nfoHasFirstWord = !string.IsNullOrEmpty(firstSignificantWord) && nfoTitle.Contains(firstSignificantWord);
                    if (nfoHasFirstWord && nfoTitleMatchCount >= 2)
                    {
                        Console.WriteLine($"[NFO Search] Candidate (internal title words): {file}");
                        var score = 40 + (nfoTitleMatchCount * 10);
                        candidates.Add((htmlResult, score, $"internal title words ({nfoTitleMatchCount}/{titleWords.Count})"));
                    }
                }
            }
        }

        // Return best candidate from HTML files
        if (candidates.Count > 0)
        {
            var best = candidates.OrderByDescending(c => c.score).First();
            Console.WriteLine($"[NFO Search] Best HTML match (score {best.score}): {best.result.FilePath} - {best.reason}");
            return best.result;
        }

        // Fall back to legacy JSON files - using same scoring approach
        var jsonFiles = Directory.GetFiles(authorFolder, "*.json");
        Console.WriteLine($"[NFO Search] Found {jsonFiles.Length} JSON files");

        var jsonCandidates = new List<(NfoMetadata result, int score, string reason)>();

        foreach (var file in jsonFiles)
        {
            var fileName = Path.GetFileNameWithoutExtension(file);
            var normalizedFileName = NormalizeForComparison(fileName.Replace(".", " "));

            // Check exact match or contains - highest score
            if (normalizedFileName.Contains(normalizedTitle) || normalizedTitle.Contains(normalizedFileName))
            {
                var result = ParseNfoJsonFile(file);
                if (result != null)
                {
                    jsonCandidates.Add((result, 100, "filename contains full title"));
                    continue;
                }
            }

            // Check word match - must include first significant word
            var matchCount = titleWords.Count(word => normalizedFileName.Contains(word));
            var hasFirstWord = !string.IsNullOrEmpty(firstSignificantWord) && normalizedFileName.Contains(firstSignificantWord);
            if (hasFirstWord && matchCount >= 2)
            {
                var result = ParseNfoJsonFile(file);
                if (result != null)
                {
                    var score = 50 + (matchCount * 10);
                    jsonCandidates.Add((result, score, $"filename words ({matchCount}/{titleWords.Count})"));
                }
            }
        }

        // Return best JSON candidate
        if (jsonCandidates.Count > 0)
        {
            var best = jsonCandidates.OrderByDescending(c => c.score).First();
            Console.WriteLine($"[NFO Search] Best JSON match (score {best.score}): {best.result.FilePath} - {best.reason}");
            return best.result;
        }

        Console.WriteLine($"[NFO Search] No match found");
        return null;
    }

    /// <summary>
    /// Parse an HTML NFO file that contains embedded JSON in a script tag
    /// </summary>
    private NfoMetadata? ParseNfoHtmlFile(string filePath)
    {
        try
        {
            var html = File.ReadAllText(filePath);

            // Extract JSON from <script type='application/json' id='book-data'>...</script>
            var match = Regex.Match(html, @"<script[^>]*id=['""]book-data['""][^>]*>(.*?)</script>", RegexOptions.Singleline);
            if (!match.Success)
            {
                // Try alternative pattern without id attribute order
                match = Regex.Match(html, @"<script[^>]*type=['""]application/json['""][^>]*id=['""]book-data['""][^>]*>(.*?)</script>", RegexOptions.Singleline);
            }

            if (!match.Success)
            {
                Console.WriteLine($"No book-data script tag found in HTML NFO: {filePath}");
                return null;
            }

            var json = match.Groups[1].Value.Trim();
            return ParseNfoJson(json, filePath);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Error parsing HTML NFO {filePath}: {ex.Message}");
            return null;
        }
    }

    /// <summary>
    /// Parse a legacy JSON NFO file
    /// </summary>
    private NfoMetadata? ParseNfoJsonFile(string filePath)
    {
        try
        {
            var json = File.ReadAllText(filePath);
            return ParseNfoJson(json, filePath);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Error parsing JSON NFO {filePath}: {ex.Message}");
            return null;
        }
    }

    /// <summary>
    /// Parse JSON content into NfoMetadata
    /// </summary>
    private NfoMetadata? ParseNfoJson(string json, string filePath)
    {
        try
        {
            var nfoJson = JsonSerializer.Deserialize<NfoJsonFile>(json, NfoJsonReadOptions);

            if (nfoJson == null)
            {
                Console.WriteLine($"Failed to deserialize JSON NFO: {filePath}");
                return null;
            }

            Console.WriteLine($"Loaded JSON NFO: {filePath}");

            // Handle narrator - prefer singular field, fall back to narrators list
            var narrator = nfoJson.Narrator;
            if (string.IsNullOrEmpty(narrator) && nfoJson.Narrators?.Count > 0)
            {
                narrator = string.Join(", ", nfoJson.Narrators);
            }

            // Handle author - prefer singular field, fall back to authors list
            var author = nfoJson.Author;
            if (string.IsNullOrEmpty(author) && nfoJson.Authors?.Count > 0)
            {
                author = string.Join(", ", nfoJson.Authors);
            }

            Console.WriteLine($"[NFO Parse] Title='{nfoJson.Title}', TargetFolder='{nfoJson.TargetFolder}', Category='{nfoJson.Category}'");

            return new NfoMetadata
            {
                FilePath = filePath,
                RawContent = $"[JSON NFO]\n{json}",
                Title = nfoJson.Title,
                Author = author,
                Publisher = nfoJson.Publisher,
                Year = nfoJson.Year,
                Review = nfoJson.Review,
                Narrator = narrator,
                Genres = nfoJson.Genres ?? new List<string>(),
                Collection = nfoJson.Collection,
                Series = nfoJson.Series,
                SeriesNumber = nfoJson.SequenceNo,
                FileCount = nfoJson.FileCount,
                TotalSize = nfoJson.TotalSizeFormatted,
                Category = nfoJson.Category,
                TargetFolder = nfoJson.TargetFolder,
                TargetLibrary = nfoJson.TargetLibrary,
                FolderName = nfoJson.FolderName
            };
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Error parsing JSON NFO {filePath}: {ex.Message}");
            return null;
        }
    }

    /// <summary>
    /// Read metadata from ID3 tags in MP3 files (fallback when NFO not found)
    /// </summary>
    public NfoMetadata? ReadId3Metadata(string audiobookFolderPath)
    {
        try
        {
            // The first audio file of ANY supported type, in natural order, not just *.mp3. A book
            // that arrives as a single m4b is the common case for the split flow, and looking only
            // for mp3 meant those folders fell back to the folder name and searched on it.
            // ReadStyle.Average keeps this to a header read even for a multi-gigabyte m4b.
            var mp3File = Directory.GetFiles(audiobookFolderPath)
                .Where(f => !Path.GetFileName(f).StartsWith('.') && IsAudioFile(f))
                .OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase)
                .FirstOrDefault();
            if (mp3File == null)
            {
                Console.WriteLine($"No audio files found in: {audiobookFolderPath}");
                return null;
            }

            using var tagFile = TagLib.File.Create(mp3File, TagLib.ReadStyle.Average);
            var tag = tagFile.Tag;

            if (tag == null)
            {
                Console.WriteLine($"No ID3 tags found in: {mp3File}");
                return null;
            }

            var metadata = new NfoMetadata
            {
                FilePath = mp3File,
                Title = tag.Album,  // Album = Book title
                Author = string.Join(", ", tag.Performers),  // Artist = Author
                Year = (int?)tag.Year,
                Publisher = string.Join(", ", tag.Composers),  // TCOM often has publisher
            };

            // Parse genres (may be semicolon-separated in single genre string)
            if (tag.Genres?.Length > 0)
            {
                metadata.Genres = tag.Genres
                    .SelectMany(g => g.Split(';', StringSplitOptions.RemoveEmptyEntries))
                    .Select(g => g.Trim())
                    .ToList();
            }

            // Check comment for narrator info
            if (!string.IsNullOrEmpty(tag.Comment))
            {
                var narratorValue = tag.Comment;

                // Strip common prefixes like "Narrator:", "Read by:" etc.
                var prefixes = new[] { "Uppläsare:", "Uppläsare", "Narrator:", "Narrator", "Read by:", "Read by" };
                foreach (var prefix in prefixes)
                {
                    if (narratorValue.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    {
                        narratorValue = narratorValue.Substring(prefix.Length).Trim();
                        break;
                    }
                }

                // Only set if we have an actual value
                if (!string.IsNullOrWhiteSpace(narratorValue))
                {
                    metadata.Narrator = narratorValue;
                }
            }

            // Build raw content summary
            metadata.RawContent = $"[ID3 tags from {Path.GetFileName(mp3File)}]\n" +
                                  $"Titel: {metadata.Title}\n" +
                                  $"Author: {metadata.Author}\n" +
                                  $"Year: {metadata.Year}\n" +
                                  $"Publisher: {metadata.Publisher}\n" +
                                  $"Narrator: {metadata.Narrator}\n" +
                                  $"Genrer: {string.Join("; ", metadata.Genres)}";

            Console.WriteLine($"Read ID3 metadata from: {mp3File}");
            return metadata;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Error reading ID3 tags from {audiobookFolderPath}: {ex.Message}");
            return null;
        }
    }

    /// <summary>
    /// Find metadata - tries NFO first, then falls back to ID3 tags
    /// </summary>
    public NfoMetadata? FindMetadata(string authorName, string bookTitle, string library, string? audiobookFolderPath = null)
    {
        // Try NFO first
        var nfoMetadata = FindNfoMetadata(authorName, bookTitle, library);
        if (nfoMetadata != null)
        {
            return nfoMetadata;
        }

        // Fall back to ID3 tags if folder path provided
        if (!string.IsNullOrEmpty(audiobookFolderPath))
        {
            Console.WriteLine($"NFO not found, trying ID3 tags for: {authorName} - {bookTitle}");
            return ReadId3Metadata(audiobookFolderPath);
        }

        return null;
    }

    /// <summary>
    /// Parse an NFO txt file to extract metadata
    /// </summary>
    private NfoMetadata? ParseNfoFile(string filePath)
    {
        try
        {
            var content = File.ReadAllText(filePath);
            var metadata = new NfoMetadata
            {
                FilePath = filePath,
                RawContent = content
            };

            // Parse key-value pairs
            var lines = content.Split('\n');
            string? currentKey = null;
            var currentValue = new List<string>();

            foreach (var line in lines)
            {
                var trimmedLine = line.Trim();

                // Check if this is a new key
                if (trimmedLine.EndsWith(":") && !trimmedLine.Contains(" "))
                {
                    // Save previous key-value
                    if (currentKey != null)
                    {
                        SetMetadataValue(metadata, currentKey, string.Join("\n", currentValue).Trim());
                    }

                    currentKey = trimmedLine.TrimEnd(':');
                    currentValue.Clear();
                }
                else if (currentKey != null)
                {
                    currentValue.Add(trimmedLine);
                }
            }

            // Save last key-value
            if (currentKey != null)
            {
                SetMetadataValue(metadata, currentKey, string.Join("\n", currentValue).Trim());
            }

            return metadata;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Error parsing NFO file {filePath}: {ex.Message}");
            return null;
        }
    }

    private void SetMetadataValue(NfoMetadata metadata, string key, string value)
    {
        switch (key.ToLower())
        {
            case "title":
                metadata.Title = value;
                break;
            case "author":
                metadata.Author = value;
                break;
            case "publisher":
                metadata.Publisher = value;
                break;
            case "year":
                if (int.TryParse(value, out var year))
                    metadata.Year = year;
                break;
            case "review":
                metadata.Review = value;
                break;
            case "narrator":
                metadata.Narrator = value;
                break;
            case "genres":
                metadata.Genres = value.Split(';', StringSplitOptions.RemoveEmptyEntries)
                    .Select(g => g.Trim())
                    .ToList();
                break;
            case "collection":
                metadata.Collection = value;
                break;
            case "number of files":
                if (int.TryParse(value, out var fileCount))
                    metadata.FileCount = fileCount;
                break;
            case "total size":
                metadata.TotalSize = value;
                break;
        }
    }

    /// <summary>
    /// Move audiobook to the Plex library
    /// </summary>
    /// <param name="audiobook">The audiobook to import</param>
    /// <param name="targetLibraryPath">Full path to the library folder</param>
    /// <summary>
    /// Copies a file to another volume while reporting bytes as they land, then removes the
    /// source — a move that can actually be followed on a progress bar. The copy is fully
    /// flushed before the source is deleted, so an interrupted transfer leaves the original in
    /// place and the next run simply overwrites the partial target.
    /// </summary>
    public static async Task MoveAcrossVolumesAsync(string sourceFile, string targetFile, Action<long> onProgress)
    {
        const int bufferSize = 1024 * 1024;

        await using (var source = new FileStream(sourceFile, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize, useAsync: true))
        await using (var target = new FileStream(targetFile, FileMode.Create, FileAccess.Write, FileShare.None, bufferSize, useAsync: true))
        {
            var buffer = new byte[bufferSize];
            long copied = 0;
            // A fast local disk would otherwise fire a UI update per megabyte; the eye cannot use
            // more than a handful per second and every report re-renders the page.
            var lastReport = DateTime.UtcNow;

            int read;
            while ((read = await source.ReadAsync(buffer)) > 0)
            {
                await target.WriteAsync(buffer.AsMemory(0, read));
                copied += read;

                if ((DateTime.UtcNow - lastReport).TotalMilliseconds >= 150)
                {
                    lastReport = DateTime.UtcNow;
                    onProgress(copied);
                }
            }

            await target.FlushAsync();
        }

        // Never delete the original on a hunch. A short write (full disk, dropped network share)
        // would otherwise destroy the only copy of the book, so the target has to match the
        // source byte for byte first — the streams are closed and flushed at this point.
        var sourceLength = new FileInfo(sourceFile).Length;
        var targetLength = new FileInfo(targetFile).Length;
        if (targetLength != sourceLength)
        {
            throw new IOException(
                $"Copy of '{Path.GetFileName(sourceFile)}' is incomplete: {targetLength} of {sourceLength} bytes. Source left untouched.");
        }

        File.Delete(sourceFile);
    }

    /// <summary>
    /// True when both paths live on the same mounted volume. Path roots are useless for this on
    /// macOS (everything starts with "/"), so the longest matching mount point wins. On anything
    /// unexpected we answer false, which only costs us the slower copy path that reports progress.
    /// </summary>
    public static bool IsSameVolume(string pathA, string pathB)
    {
        try
        {
            return string.Equals(GetVolumeRoot(pathA), GetVolumeRoot(pathB), StringComparison.Ordinal);
        }
        catch
        {
            return false;
        }
    }

    private static string GetVolumeRoot(string path)
    {
        var full = Path.GetFullPath(path);
        var best = Path.GetPathRoot(full) ?? "/";

        foreach (var drive in DriveInfo.GetDrives())
        {
            var mountPoint = drive.RootDirectory.FullName;
            if (full.StartsWith(mountPoint, StringComparison.Ordinal) && mountPoint.Length > best.Length)
                best = mountPoint;
        }

        return best;
    }

    /// <param name="progress">Progress reporter</param>
    public async Task<ImportResult> ImportAudiobookAsync(
        PendingAudiobook audiobook,
        string targetLibraryPath,
        IProgress<ImportProgress>? progress = null)
    {
        using var _sleepInhibitor = new SleepInhibitor("PlxBookCompanion: importing audiobook to library");
        try
        {
            if (!Directory.Exists(targetLibraryPath))
            {
                return new ImportResult { Success = false, Error = $"Library path does not exist: {targetLibraryPath}" };
            }

            // Find or create author folder
            var authorFolder = FindOrCreateAuthorFolder(targetLibraryPath, audiobook.Author);

            // Create book folder name: "Author (Year) - Title - Series N"
            var bookFolderName = CreateBookFolderName(audiobook);
            var targetPath = Path.Combine(authorFolder, bookFolderName);

            Directory.CreateDirectory(targetPath);

            // Move all files (overwrite if target already exists from partial move). The pictures
            // (folder.jpg, background.jpg) go first, so no Plex scan finds the book without its
            // cover - same order as the server's AudiobookImport.MoveOrder.
            string[] pictureExtensions = { ".jpg", ".jpeg", ".png", ".gif", ".bmp", ".webp" };
            var files = Directory.GetFiles(audiobook.SourcePath)
                .OrderBy(f => pictureExtensions.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase) ? 0 : 1)
                .ThenBy(f => Path.GetFileName(f), StringComparer.Ordinal)
                .ToArray();
            var totalFiles = files.Length;

            // Size everything up front so progress can be reported in bytes rather than in files.
            var fileSizes = new long[files.Length];
            for (int i = 0; i < files.Length; i++)
            {
                try { fileSizes[i] = new FileInfo(files[i]).Length; }
                catch { fileSizes[i] = 0; }
            }
            var totalBytes = fileSizes.Sum();
            long movedBytes = 0;

            // Within one volume File.Move is an instant rename, so there is nothing to report
            // mid-file. ACROSS volumes it silently degrades to a full copy — which is the normal
            // case here (download disk → library share) and precisely where the bar used to sit
            // frozen for minutes on a large chapter. Those we copy ourselves so the progress
            // reflects real bytes as they land.
            var sameVolume = IsSameVolume(audiobook.SourcePath, targetPath);

            for (int i = 0; i < files.Length; i++)
            {
                var sourceFile = files[i];
                var fileName = Path.GetFileName(sourceFile);
                var targetFile = Path.Combine(targetPath, fileName);
                var doneBefore = movedBytes;

                void Report(long bytesIntoCurrentFile) => progress?.Report(new ImportProgress
                {
                    CurrentFile = fileName,
                    CurrentFileIndex = i + 1,
                    TotalFiles = totalFiles,
                    BytesTransferred = doneBefore + bytesIntoCurrentFile,
                    TotalBytes = totalBytes
                });

                Report(0);

                if (sameVolume)
                {
                    // Rename: atomic and instant, overwrite=true handles resume after a partial move.
                    await Task.Run(() => File.Move(sourceFile, targetFile, overwrite: true));
                }
                else
                {
                    await MoveAcrossVolumesAsync(sourceFile, targetFile, Report);
                }

                movedBytes = doneBefore + fileSizes[i];
                Report(fileSizes[i]);
            }

            progress?.Report(new ImportProgress
            {
                CurrentFile = "Klar",
                CurrentFileIndex = totalFiles,
                TotalFiles = totalFiles,
                BytesTransferred = totalBytes,
                TotalBytes = totalBytes
            });

            // Delete empty source folder and potentially empty author folder
            try
            {
                // Check if book folder is empty (ignoring hidden files like .DS_Store)
                if (Directory.Exists(audiobook.SourcePath) && !HasNonHiddenEntries(audiobook.SourcePath))
                {
                    Directory.Delete(audiobook.SourcePath, recursive: true); // recursive to delete .DS_Store etc
                    Console.WriteLine($"Deleted empty book folder: {audiobook.SourcePath}");
                }

                // Check if author folder is empty - only the author's own folder, never a category
                // folder or Done itself when a book sat directly in it (see IsAuthorFolderName).
                var sourceAuthorFolder = Path.GetDirectoryName(audiobook.SourcePath);
                if (!string.IsNullOrEmpty(sourceAuthorFolder) && Directory.Exists(sourceAuthorFolder) &&
                    IsAuthorFolderName(Path.GetFileName(sourceAuthorFolder), audiobook.Author) &&
                    !HasNonHiddenEntries(sourceAuthorFolder))
                {
                    Directory.Delete(sourceAuthorFolder, recursive: true);
                    Console.WriteLine($"Deleted empty author folder: {sourceAuthorFolder}");
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Cleanup warning: {ex.Message}");
            }

            return new ImportResult
            {
                Success = true,
                TargetPath = targetPath,
                FilesMoved = totalFiles
            };
        }
        catch (Exception ex)
        {
            return new ImportResult { Success = false, Error = ex.Message };
        }
    }

    /// <summary>
    /// Delete the source folder after successful import
    /// </summary>
    public bool DeleteSourceFolder(PendingAudiobook audiobook)
    {
        try
        {
            if (Directory.Exists(audiobook.SourcePath))
            {
                Directory.Delete(audiobook.SourcePath, recursive: true);

                // Also try to delete empty author folder
                var authorFolder = Path.GetDirectoryName(audiobook.SourcePath);
                if (!string.IsNullOrEmpty(authorFolder) && Directory.Exists(authorFolder))
                {
                    if (!Directory.EnumerateFileSystemEntries(authorFolder).Any())
                    {
                        Directory.Delete(authorFolder);
                    }
                }

                return true;
            }
            return false;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Error deleting source folder: {ex.Message}");
            return false;
        }
    }

    private string FindOrCreateAuthorFolder(string libraryPath, string authorName)
    {
        // Try to find existing author folder (case-insensitive)
        var normalizedAuthor = NormalizeForComparison(authorName);

        foreach (var dir in Directory.GetDirectories(libraryPath))
        {
            var dirName = Path.GetFileName(dir);
            if (NormalizeForComparison(dirName) == normalizedAuthor)
            {
                return dir;
            }
        }

        // Create new author folder
        var newAuthorPath = Path.Combine(libraryPath, authorName);
        Directory.CreateDirectory(newAuthorPath);
        return newAuthorPath;
    }

    /// <summary>
    /// Find existing author folder without creating it
    /// </summary>
    private string? FindAuthorFolder(string libraryPath, string authorName)
    {
        if (!Directory.Exists(libraryPath))
            return null;

        // Try to find existing author folder (case-insensitive)
        var normalizedAuthor = NormalizeForComparison(authorName);

        foreach (var dir in Directory.GetDirectories(libraryPath))
        {
            var dirName = Path.GetFileName(dir);
            if (NormalizeForComparison(dirName) == normalizedAuthor)
            {
                return dir;
            }
        }

        return null;
    }

    /// <summary>
    /// Calculate target path without creating any folders.
    /// Used to check if target already exists before import.
    /// </summary>
    public string? CalculateTargetPath(PendingAudiobook audiobook, string libraryPath)
    {
        if (!Directory.Exists(libraryPath))
            return null;

        // Find existing author folder or calculate expected path
        var authorFolder = FindAuthorFolder(libraryPath, audiobook.Author)
            ?? Path.Combine(libraryPath, audiobook.Author);

        var bookFolderName = CreateBookFolderName(audiobook);
        return Path.Combine(authorFolder, bookFolderName);
    }

    /// <summary>
    /// Format: "Author (Year) - Title - Series N". Every part goes through <see cref="SanitizeFileName"/>,
    /// as the Done folder and the file names already did: the title here is the NFO's, which can hold a
    /// colon. Many file servers store ":" as
    /// another character, and then Plex's scan of the folder path finds nothing.
    /// </summary>
    private string CreateBookFolderName(PendingAudiobook audiobook)
    {
        var parts = new List<string>
        {
            $"{SanitizeFileName(audiobook.Author)} ({audiobook.Year})",
            SanitizeFileName(audiobook.Title)
        };

        if (!string.IsNullOrEmpty(audiobook.Series))
        {
            var seriesPart = SanitizeFileName(audiobook.Series);
            if (audiobook.SeriesNumber.HasValue)
            {
                seriesPart += $" {audiobook.SeriesNumber}";
            }
            parts.Add(seriesPart);
        }

        return string.Join(" - ", parts);
    }

    private bool CheckNetworkAccess()
    {
        // Check if we can access the Ready folder using the more reliable CanAccessFolder check
        var readyFolder = _settingsService.Settings.ReadyFolder;
        if (string.IsNullOrEmpty(readyFolder))
        {
            InaccessiblePath = null;
            return false;
        }

        var canAccess = _folderPicker.CanAccessFolder(readyFolder);
        InaccessiblePath = canAccess ? null : readyFolder;
        return canAccess;
    }

    public bool TryReconnect()
    {
        IsConnected = CheckNetworkAccess();
        return IsConnected;
    }

    /// <summary>
    /// Request access to the Ready folder via folder picker dialog.
    /// This is needed on macOS after app restart to regain sandbox permissions.
    /// IMPORTANT: This method does NOT change settings - it only grants temporary access.
    /// To change the Ready folder, use the Settings page.
    /// </summary>
    public async Task<bool> RequestFolderAccessAsync()
    {
        var configuredPath = _settingsService.Settings.ReadyFolder;
        Console.WriteLine($"[AudiobookImportService] Requesting access to: {configuredPath}");

        var selectedPath = await _folderPicker.PickFolderAsync(configuredPath);

        if (!string.IsNullOrEmpty(selectedPath))
        {
            // Check if user selected the configured folder or a parent that grants access
            if (!string.IsNullOrEmpty(configuredPath) &&
                (selectedPath == configuredPath || configuredPath.StartsWith(selectedPath + "/")))
            {
                Console.WriteLine($"[AudiobookImportService] Access granted to: {selectedPath}");
            }
            else
            {
                // User selected a different folder - log warning but don't change settings
                Console.WriteLine($"[AudiobookImportService] User selected different folder: {selectedPath} (expected: {configuredPath})");
                Console.WriteLine($"[AudiobookImportService] To change the Ready folder, use the Settings page.");
            }

            // Recheck access - the folder picker may have granted access regardless of which folder was selected
            IsConnected = CheckNetworkAccess();
            Console.WriteLine($"[AudiobookImportService] Access check result: {IsConnected}");
            return IsConnected;
        }

        return false;
    }

    private static string NormalizeForComparison(string input)
    {
        if (string.IsNullOrEmpty(input)) return "";

        return input
            .ToLowerInvariant()
            .Replace("ø", "o")
            .Replace("ö", "o")
            .Replace("ä", "a")
            .Replace("å", "a")
            .Replace("æ", "ae")
            .Replace("ü", "u")
            .Replace("é", "e")
            .Replace("è", "e")
            .Replace("ê", "e")
            .Replace("-", " ")
            .Replace("_", " ")
            .Replace(".", " ")
            .Trim();
    }

    private static bool IsAudioFile(string filePath)
    {
        var ext = Path.GetExtension(filePath).ToLowerInvariant();
        return ext is ".mp3" or ".m4a" or ".m4b" or ".flac" or ".ogg" or ".opus" or ".wav" or ".aac";
    }

    /// <summary>
    /// Check if directory has any non-hidden entries (ignores .DS_Store, ._ files etc)
    /// </summary>
    private static bool IsSystemEntry(string name) => name.StartsWith('.') || name.StartsWith('@');

    /// <summary>Subfolders that are the user's: no @eaDir, no dotfolders.</summary>
    private static IEnumerable<string> UserFolders(string path)
        => Directory.GetDirectories(path).Where(d => !IsSystemEntry(Path.GetFileName(d)));

    private static bool HasNonHiddenEntries(string path)
    {
        // Dotfiles and Synology's @eaDir do not count as contents; a folder holding only those is empty.
        return Directory.EnumerateFileSystemEntries(path)
            .Any(entry => !IsSystemEntry(Path.GetFileName(entry)));
    }

    /// <summary>
    /// Write metadata to an NFO JSON file in the audiobook folder.
    /// If <paramref name="fileCount"/> / <paramref name="totalSizeBytes"/> are provided,
    /// they are written to the NFO so consumers know how many tracks the book has on disk.
    /// </summary>
    public void WriteNfoFile(
        string audiobookFolderPath,
        NfoMetadata metadata,
        int? fileCount = null,
        long? totalSizeBytes = null)
    {
        var (nfoFilePath, json) = BuildNfoJson(audiobookFolderPath, metadata, fileCount, totalSizeBytes);
        File.WriteAllText(nfoFilePath, json);

        Console.WriteLine($"Wrote NFO file: {nfoFilePath}");
    }

    /// <summary>
    /// The JSON NFO kept inside a book folder, and the path it belongs at - built without writing,
    /// so the caller can hand it to whichever side holds the folder.
    /// </summary>
    public static (string FilePath, string Json) BuildNfoJson(
        string audiobookFolderPath,
        NfoMetadata metadata,
        int? fileCount = null,
        long? totalSizeBytes = null)
    {
        var nfoFileName = Path.GetFileName(audiobookFolderPath) + ".json";
        var nfoFilePath = Path.Combine(audiobookFolderPath, nfoFileName);

        var nfoJson = new NfoJsonFile
        {
            Title = metadata.Title,
            Author = metadata.Author,
            Narrator = metadata.Narrator,
            Publisher = metadata.Publisher,
            Year = metadata.Year,
            Series = metadata.Series,
            SequenceNo = metadata.SeriesNumber,
            Genres = metadata.Genres,
            Review = metadata.Description ?? metadata.Review,
            Collection = metadata.Collection,
            Collections = metadata.Collections.Count > 0 ? metadata.Collections : null,
            Category = metadata.Category,
            FolderName = Path.GetFileName(audiobookFolderPath),
            FileCount = fileCount,
            TotalSizeBytes = totalSizeBytes,
            TotalSizeFormatted = totalSizeBytes.HasValue ? FormatHelper.FileSize(totalSizeBytes.Value) : null
        };

        var options = new JsonSerializerOptions
        {
            WriteIndented = true,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
        };

        return (nfoFilePath, JsonSerializer.Serialize(nfoJson, options));
    }

    // ─────────────────────────────────────────────────────────────────────────────────────
    // Move Book page: cover and metadata corrections for a book waiting in the Done folder
    // ─────────────────────────────────────────────────────────────────────────────────────

    private static readonly string[] AudioExtensions = { ".mp3", ".m4a", ".m4b", ".flac", ".ogg", ".opus", ".wma", ".aac" };

    /// <summary>
    /// File-system-safe form of a title/author. The single definition behind both Prepare Book (which
    /// names the Done folder and files with it) and the Move Book edit (which must reproduce exactly the
    /// same strings when it renames them).
    /// </summary>
    /// <summary>
    /// True when <paramref name="folderName"/> is the folder named after <paramref name="author"/> —
    /// the only parent the cleanup after a move may delete once it is empty. An empty
    /// working folder of the user's own must stay.
    /// </summary>
    public static bool IsAuthorFolderName(string folderName, string? author)
    {
        if (string.IsNullOrWhiteSpace(author)) return false;

        // Names that came over SMB from the Mac can be decomposed (NFD); compare composed forms.
        return string.Equals(
            folderName.Normalize(System.Text.NormalizationForm.FormC),
            SanitizeFileName(author).Normalize(System.Text.NormalizationForm.FormC),
            StringComparison.OrdinalIgnoreCase);
    }

    public static string SanitizeFileName(string name)
    {
        if (string.IsNullOrEmpty(name)) return name;

        var invalid = Path.GetInvalidFileNameChars();
        var sanitized = string.Join("", name.Select(c => invalid.Contains(c) ? '_' : c));

        // Also replace some additional problematic characters
        sanitized = sanitized.Replace(":", " -").Replace("/", "-").Replace("\\", "-");

        return sanitized.Trim();
    }

    /// <summary>
    /// Cover for a pending book: folder.jpg/cover.jpg in the book folder, else the first audio file's
    /// embedded picture, else the thumbnail stored in the NFO. Null when nothing is found.
    /// </summary>
    public (byte[] Data, string MimeType)? LoadCoverImage(string bookFolderPath, NfoMetadata? nfo)
    {
        try
        {
            if (Directory.Exists(bookFolderPath))
            {
                foreach (var name in new[] { "folder.jpg", "folder.jpeg", "folder.png", "cover.jpg", "cover.jpeg", "cover.png" })
                {
                    var path = Path.Combine(bookFolderPath, name);
                    if (File.Exists(path))
                        return (File.ReadAllBytes(path), name.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ? "image/png" : "image/jpeg");
                }

                var firstAudio = GetAudioFiles(bookFolderPath).FirstOrDefault();
                if (firstAudio != null)
                {
                    using var tagFile = TagLib.File.Create(firstAudio);
                    var picture = tagFile.Tag.Pictures.FirstOrDefault();
                    if (picture?.Data?.Count > 0)
                        return (picture.Data.Data, string.IsNullOrEmpty(picture.MimeType) ? "image/jpeg" : picture.MimeType);
                }
            }

            // NFO thumbnail: "data:image/jpeg;base64,...."
            var dataUrl = ParseNfoJsonObject(nfo)?["coverImageBase64"]?.GetValue<string>();
            var comma = dataUrl?.IndexOf(',') ?? -1;
            if (dataUrl != null && dataUrl.StartsWith("data:") && comma > 0)
            {
                var semicolon = dataUrl.IndexOf(';');
                var mime = semicolon > 5 ? dataUrl.Substring(5, semicolon - 5) : "image/jpeg";
                return (Convert.FromBase64String(dataUrl[(comma + 1)..]), mime);
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[Cover] Could not load cover for {bookFolderPath}: {ex.Message}");
        }
        return null;
    }

    private static List<string> GetAudioFiles(string folder) =>
        Directory.GetFiles(folder)
            .Where(f => AudioExtensions.Contains(Path.GetExtension(f).ToLowerInvariant()))
            .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
            .ToList();

    /// <summary>
    /// The NFO's "releaseDate" (yyyy-MM-dd), or null. Read from the raw JSON like the cover, so it is
    /// there in both modes: the server's NFO model does not carry the field.
    /// </summary>
    public static string? NfoReleaseDate(NfoMetadata? nfo) =>
        ParseNfoJsonObject(nfo)?["releaseDate"] is JsonValue v && v.TryGetValue<string>(out var s) ? ReleaseDates.Normalize(s) : null;

    private static JsonObject? ParseNfoJsonObject(NfoMetadata? nfo)
    {
        const string prefix = "[JSON NFO]";
        if (nfo?.RawContent == null || !nfo.RawContent.StartsWith(prefix)) return null;
        try { return JsonNode.Parse(nfo.RawContent[prefix.Length..].Trim()) as JsonObject; }
        catch { return null; }
    }

    /// <summary>
    /// Edit the JSON embedded in an HTML NFO (&lt;script id='book-data'&gt;) in place, keeping the HTML
    /// wrapper and every field the mutation doesn't touch — the cover thumbnail among them, which a
    /// round trip through <see cref="NfoJsonFile"/> silently dropped. Returns the updated JSON text,
    /// or null when the file has no book-data block.
    /// </summary>
    public static string? UpdateNfoHtmlJson(string filePath, Action<JsonObject> mutate)
    {
        var html = File.ReadAllText(filePath);
        var match = Regex.Match(html, @"(<script[^>]*id=['""]book-data['""][^>]*>)(.*?)(</script>)", RegexOptions.Singleline);
        if (!match.Success)
        {
            Console.WriteLine($"[NFO] No book-data script tag found in: {filePath}");
            return null;
        }

        if (JsonNode.Parse(match.Groups[2].Value.Trim()) is not JsonObject json)
            return null;

        mutate(json);

        // Default encoder on purpose: it escapes '<' and '>' so the JSON can never close the script tag.
        var updatedJson = json.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
        var updatedHtml = html.Substring(0, match.Groups[2].Index)
            + "\n" + updatedJson + "\n    "
            + html.Substring(match.Groups[2].Index + match.Groups[2].Length);

        File.WriteAllText(filePath, updatedHtml);
        return updatedJson;
    }

    /// <summary>
    /// Apply corrections to a book waiting in the Done folder so it lands right in Plex without a trip
    /// back through Prepare Book. Re-tags the audio files the way Prepare does (album, artist, year,
    /// disc, comment, genres — track titles, numbers and cover untouched), rewrites the NFO's JSON, and
    /// when author, title or year changed, renames the files, the book folder (moving it under the new
    /// author folder) and the NFO file so both the Move Book scan and the import find them again.
    /// Updates <paramref name="book"/> and <paramref name="nfo"/> in place on success.
    /// </summary>
    public async Task<MetadataEditResult> ApplyMetadataEditAsync(PendingAudiobook book, NfoMetadata? nfo, PendingBookEdit edit, IProgress<string>? status = null)
    {
        var result = new MetadataEditResult();
        // The dialog holds the bare title and the series apart; everything written carries both, as
        // Prepare writes it. A series already typed into the title, old or new, is not doubled.
        var newSeries = SeriesTitles.NameOf(edit.Collection);
        var newPart = newSeries != null && edit.SequenceNo is > 0 ? edit.SequenceNo : null;
        var newTitle = SeriesTitles.Bare(SeriesTitles.Bare(edit.Title, book.Series, book.SeriesNumber), newSeries, newPart);
        var fullTitle = SeriesTitles.Full(newTitle, newSeries, newPart);
        var newAuthor = edit.Author.Trim();
        if (string.IsNullOrWhiteSpace(newTitle) || string.IsNullOrWhiteSpace(newAuthor))
            return new MetadataEditResult { Error = "Title and author are required." };
        if (!Directory.Exists(book.SourcePath))
            return new MetadataEditResult { Error = $"Book folder not found: {book.SourcePath}" };

        // book.Title/Author come from the folder name, i.e. they already are the sanitized strings
        // Prepare wrote — compare against the sanitized new values.
        var safeTitle = SanitizeFileName(newTitle);
        var safeAuthor = SanitizeFileName(newAuthor);
        var safeFullTitle = SanitizeFileName(fullTitle);
        var oldTitle = book.Title;
        var oldFullTitle = SanitizeFileName(SeriesTitles.Full(book.Title, book.Series, book.SeriesNumber));
        var oldAuthor = book.Author;
        // What the names on disk say decides, not the NFO: the two can differ after an edit that only
        // reached the NFO, and saving again must then put the names right.
        var newFolderName = $"{safeAuthor} ({edit.Year}) - {safeTitle}{SeriesTitles.Suffix(newSeries is null ? null : SanitizeFileName(newSeries), newPart)}";
        var folderOnDisk = Path.GetFileName(book.SourcePath.TrimEnd('/', '\\'));
        var titleOnDisk = Regex.Match(folderOnDisk, @"^.+?\s*\(\d{4}\)\s*-\s*(.+)$") is { Success: true } named
            ? named.Groups[1].Value.Trim() : oldFullTitle;
        var textChanged = safeFullTitle != titleOnDisk || safeFullTitle != oldFullTitle || safeAuthor != oldAuthor;
        var namesChanged = textChanged || newFolderName != folderOnDisk;

        try
        {
            // 1. Tags — same mapping as Prepare Book's Update and move
            status?.Report("Updating tags...");
            var audioFiles = GetAudioFiles(book.SourcePath);
            var disc = (uint)(edit.SequenceNo is > 0 ? edit.SequenceNo.Value : 1);
            var genres = edit.Genres.Select(g => g.Trim()).Where(g => g.Length > 0).ToArray();
            var year = (uint)Math.Max(0, edit.Year);
            await Task.Run(() =>
            {
                foreach (var file in audioFiles)
                {
                    using var tagFile = TagLib.File.Create(file);
                    tagFile.Tag.Album = fullTitle;
                    tagFile.Tag.AlbumArtists = new[] { newAuthor };
                    tagFile.Tag.Performers = new[] { newAuthor };
                    tagFile.Tag.Year = year;
                    tagFile.Tag.Disc = disc;
                    tagFile.Tag.Comment = edit.Description;
                    if (genres.Length > 0)
                        tagFile.Tag.Genres = genres;
                    tagFile.Save();
                    result.FilesTagged++;
                }
            });

            // 2. File names: "{Title} - {track title} - {Author}{ext}" — swap the fixed parts, keep the middle.
            //    Files that don't follow Prepare's pattern are left alone.
            if (textChanged)
            {
                status?.Report("Renaming files...");
                // With the series in the name, as Prepare writes them, else with the bare title.
                Regex Pattern(string title) => new($"^{Regex.Escape(title)} - (.+) - {Regex.Escape(oldAuthor)}(\\.[^.]+)$");
                var asFolder = Pattern(titleOnDisk);
                var withSeries = Pattern(oldFullTitle);
                var withoutSeries = Pattern(oldTitle);
                foreach (var file in audioFiles)
                {
                    var fileTitle = safeFullTitle;
                    var m = asFolder.Match(Path.GetFileName(file));
                    if (!m.Success) m = withSeries.Match(Path.GetFileName(file));
                    if (!m.Success)
                    {
                        m = withoutSeries.Match(Path.GetFileName(file));
                        fileTitle = safeTitle;
                    }
                    if (!m.Success) continue;
                    var newPath = Path.Combine(book.SourcePath, $"{fileTitle} - {m.Groups[1].Value} - {safeAuthor}{m.Groups[2].Value}");
                    if (newPath == file) continue;
                    if (MoveEntry(file, newPath, isDirectory: false))
                        result.FilesRenamed++;
                }
            }

            // 3. Book folder: "{Author} ({Year}) - {Title}[ - Series N]" under the (possibly new) author folder
            var newSourcePath = book.SourcePath;
            if (namesChanged)
            {
                status?.Report("Renaming folder...");
                var oldAuthorDir = Path.GetDirectoryName(book.SourcePath)!;
                var parentDir = Path.GetDirectoryName(oldAuthorDir)!; // Done/<category>, or Done in the old flat layout
                var newAuthorDir = Path.Combine(parentDir, safeAuthor);
                newSourcePath = Path.Combine(newAuthorDir, newFolderName);
                if (newSourcePath != book.SourcePath)
                {
                    if (!string.Equals(newSourcePath, book.SourcePath, StringComparison.OrdinalIgnoreCase) && Directory.Exists(newSourcePath))
                        return Fail(result, $"A folder already exists at {newSourcePath}");
                    Directory.CreateDirectory(newAuthorDir);
                    MoveEntry(book.SourcePath, newSourcePath, isDirectory: true);
                    result.FolderRenamed = true;
                    if (!string.Equals(oldAuthorDir, newAuthorDir, StringComparison.OrdinalIgnoreCase))
                        TryDeleteEmptyDirectory(oldAuthorDir);
                }
            }

            // 4. NFO: rewrite the JSON, then rename/move the file to match the new author/title
            var collection = edit.Collection.Trim();
            var narrator = edit.Narrator.Trim();
            if (nfo != null && !string.IsNullOrEmpty(nfo.FilePath) && File.Exists(nfo.FilePath) && nfo.RawContent.StartsWith("[JSON NFO]"))
            {
                status?.Report("Updating NFO...");
                var narrators = narrator.Split(',').Select(n => n.Trim()).Where(n => n.Length > 0).ToArray();
                var authors = newAuthor.Split(';').Select(a => a.Trim()).Where(a => a.Length > 0).ToArray();
                var updatedJson = UpdateNfoHtmlJson(nfo.FilePath, json =>
                {
                    json["title"] = fullTitle;
                    json["author"] = newAuthor;
                    json["authors"] = new JsonArray(authors.Select(a => (JsonNode)a).ToArray());
                    json["narrator"] = narrator;
                    json["narrators"] = new JsonArray(narrators.Select(n => (JsonNode)n).ToArray());
                    json["publisher"] = edit.Publisher.Trim();
                    json["year"] = edit.Year;
                    json["genres"] = new JsonArray(genres.Select(g => (JsonNode)g).ToArray());
                    json["collection"] = collection;
                    // Null from a client that only knows the one collection: the others are left alone.
                    if (edit.Collections != null)
                        json["collections"] = new JsonArray(edit.Collections.Select(c => (JsonNode)c).ToArray());
                    json["series"] = newSeries;
                    json["sequenceNo"] = newPart;
                    json["review"] = edit.Description;
                    json["folderName"] = newFolderName;
                });
                result.NfoUpdated = updatedJson != null;

                if (result.NfoUpdated && textChanged)
                {
                    var oldNfoAuthorDir = Path.GetDirectoryName(nfo.FilePath)!;
                    var nfoCategoryDir = Path.GetDirectoryName(oldNfoAuthorDir)!;
                    var newNfoDir = Path.Combine(nfoCategoryDir, safeAuthor);
                    var newNfoPath = Path.Combine(newNfoDir, $"{BuildNfoFileNameBase(newAuthor, fullTitle)}.html");
                    if (newNfoPath != nfo.FilePath)
                    {
                        Directory.CreateDirectory(newNfoDir);
                        if (!string.Equals(newNfoPath, nfo.FilePath, StringComparison.OrdinalIgnoreCase) && File.Exists(newNfoPath))
                            File.Delete(newNfoPath); // a stale duplicate would confuse the next scan
                        MoveEntry(nfo.FilePath, newNfoPath, isDirectory: false);
                        if (!string.Equals(oldNfoAuthorDir, newNfoDir, StringComparison.OrdinalIgnoreCase))
                            TryDeleteEmptyDirectory(oldNfoAuthorDir);
                        nfo.FilePath = newNfoPath;
                    }
                }

                if (result.NfoUpdated)
                {
                    CopyEditToNfo(nfo, edit, fullTitle);
                    nfo.FolderName = newFolderName;
                    nfo.RawContent = $"[JSON NFO]\n{updatedJson}";
                }
            }

            // 5. The pending entry (the same instance sits in the scan cache, so that stays consistent too)
            book.Title = safeTitle;
            book.Author = safeAuthor;
            book.Year = edit.Year;
            book.Series = newSeries;
            book.SeriesNumber = newPart;
            book.FolderName = newFolderName;
            book.SourcePath = newSourcePath;

            result.Success = true;
            return result;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[Edit] Failed for '{book.Title}': {ex}");
            return Fail(result, ex.Message);
        }
    }

    /// <summary>
    /// The NFO in memory after an edit. Move Book writes it to Plex, so it must say what the file on disk
    /// says - after an edit on the server too, where the old year otherwise went to Plex.
    /// </summary>
    public static void CopyEditToNfo(NfoMetadata nfo, PendingBookEdit edit, string fullTitle)
    {
        var series = SeriesTitles.NameOf(edit.Collection);
        nfo.Title = fullTitle;
        nfo.Author = edit.Author.Trim();
        nfo.Narrator = edit.Narrator.Trim();
        nfo.Publisher = edit.Publisher.Trim();
        nfo.Year = edit.Year;
        nfo.Genres = edit.Genres.Select(g => g.Trim()).Where(g => g.Length > 0).ToList();
        nfo.Collection = edit.Collection.Trim();
        if (edit.Collections != null) nfo.Collections = edit.Collections.ToList();
        nfo.Series = series;
        nfo.SeriesNumber = series != null && edit.SequenceNo is > 0 ? edit.SequenceNo : null;
        nfo.Review = edit.Description;
    }

    private static MetadataEditResult Fail(MetadataEditResult partial, string error)
    {
        partial.Success = false;
        partial.Error = error;
        return partial;
    }

    /// <summary>
    /// Rename/move a file or directory, including case-only renames, which a plain Move refuses on the
    /// case-insensitive file systems (APFS, SMB shares) these folders live on. Returns false if the
    /// target already exists as a different entry.
    /// </summary>
    private static bool MoveEntry(string from, string to, bool isDirectory)
    {
        var caseOnly = from != to && string.Equals(from, to, StringComparison.OrdinalIgnoreCase);
        if (!caseOnly && (isDirectory ? Directory.Exists(to) : File.Exists(to)))
            return false;

        if (caseOnly)
        {
            var temp = from + ".renaming";
            if (isDirectory) { Directory.Move(from, temp); Directory.Move(temp, to); }
            else { File.Move(from, temp); File.Move(temp, to); }
            return true;
        }

        if (isDirectory) Directory.Move(from, to);
        else File.Move(from, to);
        return true;
    }

    private static void TryDeleteEmptyDirectory(string? dir)
    {
        try
        {
            if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir) && !HasNonHiddenEntries(dir))
                Directory.Delete(dir, recursive: true); // only hidden leftovers (.DS_Store) remain
        }
        catch { /* leave it */ }
    }

    /// <summary>Folder timestamp for the pending list's sort, or default when it cannot be read.</summary>
    private static DateTime SafeFolderWriteTime(string path)
    {
        try { return System.IO.Directory.GetLastWriteTime(path); }
        catch { return default; }
    }

}

/// <summary>
/// Represents an audiobook waiting to be imported
/// </summary>
public class PendingAudiobook
{
    public string SourcePath { get; set; } = "";
    public string FolderName { get; set; } = "";
    public string Author { get; set; } = "";
    public string Title { get; set; } = "";
    public int Year { get; set; }
    public string? Series { get; set; }
    public int? SeriesNumber { get; set; }
    public int FileCount { get; set; }
    public long TotalSizeBytes { get; set; }
    public string? TargetLibrary { get; set; }

    /// <summary>True when Title/Series/Year came from the book's saved NFO rather than its folder name.</summary>
    public bool FromNfo { get; set; }

    /// <summary>The book's NFO, when it has one. Null means nothing has been saved for it yet.</summary>
    public string? NfoPath { get; set; }

    /// <summary>When the book folder last changed, which for a pending book is when it landed in Done.</summary>
    public DateTime AddedAt { get; set; }

    public string FormattedSize => FormatBytes(TotalSizeBytes);

    private static string FormatBytes(long bytes)
    {
        string[] sizes = { "B", "KB", "MB", "GB" };
        int order = 0;
        double size = bytes;
        while (size >= 1024 && order < sizes.Length - 1)
        {
            order++;
            size /= 1024;
        }
        return $"{size:0.##} {sizes[order]}";
    }
}

/// <summary>
/// Metadata parsed from NFO file (JSON, TXT, or ID3)
/// </summary>
/// <summary>
/// The saved metadata read straight out of an NFO. This is what the pending list shows — the folder name
/// is only a key, never a source of title or series.
/// </summary>
public class NfoHeader
{
    public string FilePath { get; set; } = "";
    public string FolderName { get; set; } = "";
    public string? TargetLibrary { get; set; }
    public string? Title { get; set; }
    public string? Author { get; set; }
    public string? Narrator { get; set; }
    public string? Publisher { get; set; }
    public int? Year { get; set; }
    public string? Collection { get; set; }
    public string? Series { get; set; }
    public int? SeriesNumber { get; set; }

    /// <summary>When Prepare Book wrote the NFO ("yyyy-MM-dd HH:mm:ss"); null in NFOs older than the field.</summary>
    public string? CreatedAt { get; set; }

    /// <summary>The file's date when this was read, to notice a later edit by another app.</summary>
    public DateTime WrittenUtc { get; set; }
}

public class NfoMetadata
{
    public string FilePath { get; set; } = "";
    public string RawContent { get; set; } = "";
    public string? Title { get; set; }
    public string? Author { get; set; }
    public string? Publisher { get; set; }
    public int? Year { get; set; }
    public string? Review { get; set; }
    public string? Narrator { get; set; }
    public string? Description { get; set; }
    public List<string> Genres { get; set; } = new();
    public string? Collection { get; set; }
    public string? Series { get; set; }
    public int? SeriesNumber { get; set; }
    public int? FileCount { get; set; }
    public string? TotalSize { get; set; }
    public string? Category { get; set; }
    public string? TargetFolder { get; set; }
    public string? TargetLibrary { get; set; }
    // The exact "Done" book folder name this NFO was created for. A stable, lossless key for matching an
    // NFO back to a scanned book (unlike reconstructing the filename from parsed title/series).
    public string? FolderName { get; set; }

    // Plex duplicate detection info
    public bool ExistsInPlex { get; set; }
    public string? PlexBookPath { get; set; }
    public string? PlexRatingKey { get; set; }

    /// <summary>Every collection the book belongs to, primary first.</summary>
    public List<string> Collections { get; set; } = new();
}

/// <summary>
/// The fields the Move Book page lets you correct before a book goes into Plex
/// </summary>
public class PendingBookEdit
{
    public string Title { get; set; } = "";
    public string Author { get; set; } = "";
    public string Narrator { get; set; } = "";
    public string Publisher { get; set; } = "";
    public int Year { get; set; }
    public string Collection { get; set; } = "";
    /// <summary>Every collection, the series first. Null leaves the ones beside <see cref="Collection"/> as they are.</summary>
    public List<string>? Collections { get; set; }
    public int? SequenceNo { get; set; }
    public List<string> Genres { get; set; } = new();
    public string Description { get; set; } = "";
}

/// <summary>
/// Outcome of <see cref="AudiobookImportService.ApplyMetadataEditAsync"/>
/// </summary>
public class MetadataEditResult
{
    public bool Success { get; set; }
    public string? Error { get; set; }
    public int FilesTagged { get; set; }
    public int FilesRenamed { get; set; }
    public bool FolderRenamed { get; set; }
    public bool NfoUpdated { get; set; }

    /// <summary>
    /// "12 files re-tagged, 12 files renamed, folder renamed, NFO updated" - the line the page shows.
    /// Built by whichever side did the work, so the counts above need not travel individually.
    /// </summary>
    public string? Summary { get; set; }

    /// <summary>Where the book folder ended up; it moves when author, title or year change.</summary>
    public string? NewSourcePath { get; set; }

    public string? NewNfoPath { get; set; }
}

/// <summary>
/// JSON NFO file structure
/// </summary>
public class NfoJsonFile
{
    [JsonPropertyName("title")]
    public string? Title { get; set; }

    [JsonPropertyName("author")]
    public string? Author { get; set; }

    [JsonPropertyName("authors")]
    public List<string>? Authors { get; set; }

    [JsonPropertyName("narrator")]
    public string? Narrator { get; set; }

    [JsonPropertyName("narrators")]
    public List<string>? Narrators { get; set; }

    [JsonPropertyName("publisher")]
    public string? Publisher { get; set; }

    [JsonPropertyName("year")]
    public int? Year { get; set; }

    [JsonPropertyName("genres")]
    public List<string>? Genres { get; set; }

    [JsonPropertyName("collection")]
    public string? Collection { get; set; }

    /// <summary>
    /// Every collection the book belongs to, primary first. Written alongside "collection" rather
    /// than replacing it, so an NFO written before this existed still reads correctly.
    /// </summary>
    [JsonPropertyName("collections")]
    public List<string>? Collections { get; set; }

    [JsonPropertyName("series")]
    public string? Series { get; set; }

    [JsonPropertyName("sequenceNo")]
    public int? SequenceNo { get; set; }

    [JsonPropertyName("review")]
    public string? Review { get; set; }

    [JsonPropertyName("category")]
    public string? Category { get; set; }

    [JsonPropertyName("targetFolder")]
    public string? TargetFolder { get; set; }

    [JsonPropertyName("targetLibrary")]
    public string? TargetLibrary { get; set; }

    [JsonPropertyName("fileCount")]
    public int? FileCount { get; set; }

    [JsonPropertyName("totalSizeBytes")]
    public long? TotalSizeBytes { get; set; }

    [JsonPropertyName("totalSizeFormatted")]
    public string? TotalSizeFormatted { get; set; }

    [JsonPropertyName("folderName")]
    public string? FolderName { get; set; }

    [JsonPropertyName("createdAt")]
    public string? CreatedAt { get; set; }

    // Plex duplicate detection info
    [JsonPropertyName("existsInPlex")]
    public bool ExistsInPlex { get; set; }

    [JsonPropertyName("plexBookPath")]
    public string? PlexBookPath { get; set; }

    [JsonPropertyName("plexRatingKey")]
    public string? PlexRatingKey { get; set; }
}

/// <summary>
/// Progress information during import
/// </summary>
public class ImportProgress
{
    public string CurrentFile { get; set; } = "";
    public int CurrentFileIndex { get; set; }
    public int TotalFiles { get; set; }

    /// <summary>Bytes moved so far across the WHOLE book.</summary>
    public long BytesTransferred { get; set; }

    /// <summary>Total bytes to move, measured before the first file starts.</summary>
    public long TotalBytes { get; set; }

    /// <summary>
    /// Progress over the whole transfer, measured in bytes. Counting files was misleading: an
    /// audiobook mixes a 2-minute intro with 90-minute chapters, so "3 of 12 files" says almost
    /// nothing about how far along the move actually is. Falls back to the file count only when
    /// sizes are unavailable.
    /// </summary>
    public double PercentComplete => TotalBytes > 0
        ? (double)BytesTransferred / TotalBytes * 100
        : (TotalFiles > 0 ? (double)CurrentFileIndex / TotalFiles * 100 : 0);
}

/// <summary>
/// Result of import operation
/// </summary>
public class ImportResult
{
    public bool Success { get; set; }
    public string? Error { get; set; }
    public string? TargetPath { get; set; }
    public int FilesMoved { get; set; }
}
