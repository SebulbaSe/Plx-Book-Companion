using System.Diagnostics;
using System.Text.Json;

namespace PlxBookCompanion.Services;

/// <summary>
/// Root data structure with save date for conflict detection
/// </summary>
public class CompletedBooksData
{
    public DateTime SavedAt { get; set; } = DateTime.UtcNow;

    /// <summary>
    /// Libraries keyed by library key (e.g., "1", "2")
    /// </summary>
    public Dictionary<string, CompletedLibraryData> Libraries { get; set; } = new();

    /// <summary>
    /// Legacy: Authors without library grouping (for backwards compatibility)
    /// Will be migrated to Libraries on first save
    /// </summary>
    public Dictionary<string, CompletedAuthorData>? Authors { get; set; }
}

/// <summary>
/// Tracks completed books per library
/// </summary>
public class CompletedLibraryData
{
    public string? LibraryName { get; set; }
    public Dictionary<string, CompletedAuthorData> Authors { get; set; } = new();
}

/// <summary>
/// Tracks completed books per author with total book counts
/// </summary>
public class CompletedAuthorData
{
    public int TotalBooks { get; set; }
    public HashSet<string> CompletedBookIds { get; set; } = new();

    public bool IsFullyCompleted => TotalBooks > 0 && CompletedBookIds.Count >= TotalBooks;
}

/// <summary>
/// Service for tracking which books have been processed/completed.
/// Uses AppDataFolder as the master file location.
/// Local backup is kept in app container for safety.
/// </summary>
public class CompletedBooksService
{
    private const string FileName = "completed_books.json";

    private readonly SettingsService _settingsService;
    private string _appDataFilePath = "";  // Master file in AppDataFolder
    private string _localBackupPath = "";  // Backup copy in app container
    private CompletedBooksData _data = new();
    private bool _isAppDataAccessible;

    /// <summary>
    /// Event fired when file is empty/corrupt and user has previously marked books
    /// </summary>
    public event Func<string, Task<bool>>? OnEmptyFileWarning;

    public string CurrentStoragePath => _isAppDataAccessible ? _appDataFilePath : "Not accessible";
    public bool IsConnected => _isAppDataAccessible;

    /// <summary>
    /// Current library key - must be set before calling mark methods
    /// </summary>
    public string? CurrentLibraryKey { get; set; }
    public string? CurrentLibraryName { get; set; }

    public CompletedBooksService(SettingsService settingsService)
    {
        _settingsService = settingsService;
        UpdatePaths();

        // Try to connect - but don't load data yet (will be done async)
        _isAppDataAccessible = CheckAppDataAccess();
    }

    /// <summary>
    /// Update file paths based on current settings
    /// </summary>
    private void UpdatePaths()
    {
        var appDataFolder = _settingsService.Settings.AppDataFolder;
        if (string.IsNullOrEmpty(appDataFolder))
        {
            appDataFolder = AppPaths.Data;
        }

        _appDataFilePath = Path.Combine(appDataFolder, FileName);
        _localBackupPath = Path.Combine(AppPaths.Data, FileName);
    }

    /// <summary>
    /// Initialize the service - must be called after construction to load data
    /// </summary>
    public async Task InitializeAsync()
    {
        if (!_isAppDataAccessible)
        {
            // AppDataFolder not accessible - open Finder to let user connect
            OpenAppDataFolderInExplorer();
            return;
        }

        await LoadFromAppDataAsync();
    }

    /// <summary>
    /// Load data from AppDataFolder
    /// </summary>
    private async Task LoadFromAppDataAsync()
    {
        try
        {
            if (File.Exists(_appDataFilePath))
            {
                var fileInfo = new FileInfo(_appDataFilePath);

                // Check for 0-byte or very small file (corrupt)
                if (fileInfo.Length == 0)
                {
                    Console.WriteLine("WARNING: AppData file is 0 bytes!");

                    // Only warn if user has previously marked books
                    if (_settingsService.Settings.HasMarkedAnyBookComplete)
                    {
                        // Try to restore from local backup
                        var restored = await TryRestoreFromBackupAsync();
                        if (restored)
                        {
                            Console.WriteLine("Restored data from local backup");
                            return;
                        }

                        // Warn user
                        if (OnEmptyFileWarning != null)
                        {
                            await OnEmptyFileWarning.Invoke(
                                "The file in the app data folder is empty (0 bytes), possibly after an interrupted save. " +
                                "No local backup was found. You may have to mark your completed books again.");
                        }
                    }

                    _data = new CompletedBooksData();
                    return;
                }

                var json = await File.ReadAllTextAsync(_appDataFilePath);

                // Validate JSON is not empty
                if (string.IsNullOrWhiteSpace(json))
                {
                    Console.WriteLine("WARNING: AppData file contains empty JSON!");
                    _data = new CompletedBooksData();
                    return;
                }

                _data = JsonSerializer.Deserialize<CompletedBooksData>(json) ?? new CompletedBooksData();

                Console.WriteLine($"[CompletedBooks] Loaded {_data.Libraries.Count} libraries from {_appDataFilePath}");
                foreach (var lib in _data.Libraries)
                {
                    Console.WriteLine($"[CompletedBooks] Library '{lib.Key}' ({lib.Value.LibraryName}): {lib.Value.Authors.Count} authors");
                }

                // If file loaded successfully and has data, save local backup immediately
                if (_data.Libraries.Count > 0)
                {
                    await SaveLocalBackupAsync();
                }
            }
            else
            {
                _data = new CompletedBooksData();
            }

        }
        catch (Exception ex)
        {
            Console.WriteLine($"Error loading from network: {ex.Message}");
            _data = new CompletedBooksData();
        }
    }

    /// <summary>
    /// Try to restore data from local backup
    /// </summary>
    private async Task<bool> TryRestoreFromBackupAsync()
    {
        try
        {
            if (!File.Exists(_localBackupPath))
                return false;

            var fileInfo = new FileInfo(_localBackupPath);
            if (fileInfo.Length == 0)
                return false;

            var json = await File.ReadAllTextAsync(_localBackupPath);
            var backupData = JsonSerializer.Deserialize<CompletedBooksData>(json);

            if (backupData != null && backupData.Libraries.Count > 0)
            {
                _data = backupData;
                // Restore AppData file from backup
                await SaveToAppDataAsync();
                return true;
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Error restoring from backup: {ex.Message}");
        }
        return false;
    }

    /// <summary>
    /// Save only the local backup file.
    /// Will not overwrite if local backup has more completed books than current data.
    /// </summary>
    private async Task SaveLocalBackupAsync()
    {
        try
        {
            var localDir = Path.GetDirectoryName(_localBackupPath);
            if (!string.IsNullOrEmpty(localDir) && !Directory.Exists(localDir))
            {
                Directory.CreateDirectory(localDir);
            }

            // Safety check: don't overwrite local backup if it has more data
            if (File.Exists(_localBackupPath))
            {
                var localFileInfo = new FileInfo(_localBackupPath);
                if (localFileInfo.Length > 0)
                {
                    try
                    {
                        var localJson = await File.ReadAllTextAsync(_localBackupPath);
                        var localData = JsonSerializer.Deserialize<CompletedBooksData>(localJson);

                        if (localData != null)
                        {
                            var localCount = localData.Libraries.Values.Sum(lib => lib.Authors.Values.Sum(a => a.CompletedBookIds.Count));
                            var currentCount = _data.Libraries.Values.Sum(lib => lib.Authors.Values.Sum(a => a.CompletedBookIds.Count));

                            if (localCount > currentCount)
                            {
                                Console.WriteLine($"[CompletedBooks] WARNING: Local backup has {localCount} books, network has {currentCount}. Not overwriting local backup.");
                                return;
                            }
                        }
                    }
                    catch
                    {
                        // If local file can't be parsed (old format), it's safe to overwrite
                        Console.WriteLine("[CompletedBooks] Local backup has invalid format, will be replaced with network data");
                    }
                }
            }

            var options = new JsonSerializerOptions { WriteIndented = true };
            var json = JsonSerializer.Serialize(_data, options);
            await File.WriteAllTextAsync(_localBackupPath, json);
            Console.WriteLine($"[CompletedBooks] Local backup updated: {_localBackupPath}");
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Error saving local backup: {ex.Message}");
        }
    }

    /// <summary>
    /// Save data to AppDataFolder and create local backup.
    /// Uses atomic write pattern (temp file + rename) to prevent data loss.
    /// </summary>
    private async Task SaveToAppDataAsync()
    {
        if (!_isAppDataAccessible)
        {
            Console.WriteLine("Cannot save - AppDataFolder not accessible");
            return;
        }

        try
        {
            // Protection: Never overwrite existing file with empty/smaller data
            if (File.Exists(_appDataFilePath))
            {
                var existingFileInfo = new FileInfo(_appDataFilePath);

                // Only check content if file is not 0 bytes
                if (existingFileInfo.Length > 0)
                {
                    var existingJson = await File.ReadAllTextAsync(_appDataFilePath);
                    var existingData = JsonSerializer.Deserialize<CompletedBooksData>(existingJson);

                    if (existingData != null)
                    {
                        var existingCount = existingData.Libraries.Values.Sum(lib => lib.Authors.Values.Sum(a => a.CompletedBookIds.Count));
                        var newCount = _data.Libraries.Values.Sum(lib => lib.Authors.Values.Sum(a => a.CompletedBookIds.Count));

                        if (newCount < existingCount)
                        {
                            Console.WriteLine($"WARNING: Refusing to overwrite completedbooks - existing has {existingCount} books, new has {newCount}");
                            return;
                        }
                    }
                }
            }

            _data.SavedAt = DateTime.UtcNow;

            var options = new JsonSerializerOptions { WriteIndented = true };
            var json = JsonSerializer.Serialize(_data, options);

            // Atomic write: write to temp file first, then rename
            var tempPath = _appDataFilePath + ".tmp";

            // Write to temp file
            await File.WriteAllTextAsync(tempPath, json);

            // Verify temp file was written correctly
            var tempFileInfo = new FileInfo(tempPath);
            if (tempFileInfo.Length == 0)
            {
                Console.WriteLine("ERROR: Temp file is 0 bytes - aborting save");
                File.Delete(tempPath);
                return;
            }

            // Atomic rename (overwrites existing file)
            File.Move(tempPath, _appDataFilePath, overwrite: true);

            // Also save local backup
            await SaveLocalBackupAsync();

            var totalBooks = _data.Libraries.Values.Sum(lib => lib.Authors.Values.Sum(a => a.CompletedBookIds.Count));
            Console.WriteLine($"Saved {totalBooks} completed books across {_data.Libraries.Count} libraries");
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Error saving to network: {ex.Message}");
        }
    }

    /// <summary>
    /// Fire-and-forget save - doesn't block UI thread
    /// </summary>
    private void SaveData()
    {
        // Fire and forget - don't block UI
        _ = Task.Run(async () =>
        {
            try
            {
                await SaveToAppDataAsync();
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Background save error: {ex.Message}");
            }
        });
    }

    private bool CheckAppDataAccess()
    {
        var appDataFolder = _settingsService.Settings.AppDataFolder;
        if (string.IsNullOrEmpty(appDataFolder))
        {
            return false;
        }
        return Directory.Exists(appDataFolder);
    }

    /// <summary>
    /// Open Finder/Explorer to the AppDataFolder
    /// </summary>
    public void OpenAppDataFolderInExplorer()
    {
        var appDataFolder = _settingsService.Settings.AppDataFolder;
        if (string.IsNullOrEmpty(appDataFolder))
        {
            return;
        }

#if MACCATALYST
        Process.Start(new ProcessStartInfo
        {
            FileName = "open",
            Arguments = $"\"{appDataFolder}\"",
            UseShellExecute = false
        });
#elif WINDOWS
        Process.Start(new ProcessStartInfo
        {
            FileName = "explorer.exe",
            Arguments = $"\"{appDataFolder}\"",
            UseShellExecute = true
        });
#endif
    }

    /// <summary>
    /// Try to reconnect to AppDataFolder
    /// </summary>
    public async Task<bool> TryReconnectAsync()
    {
        _isAppDataAccessible = CheckAppDataAccess();

        if (_isAppDataAccessible)
        {
            await LoadFromAppDataAsync();
        }

        return _isAppDataAccessible;
    }

    /// <summary>
    /// Synchronous reconnect wrapper
    /// </summary>
    public bool TryReconnectToNetworkShare()
    {
        return TryReconnectAsync().GetAwaiter().GetResult();
    }

    /// <summary>
    /// Save data before app closes. Call this from App lifecycle events.
    /// Returns validation message if there's a problem, null if OK.
    /// </summary>
    public async Task<string?> SaveBeforeCloseAsync()
    {
        if (!_isAppDataAccessible)
        {
            return null; // Nothing to save
        }

        var bookCount = _data.Libraries.Values.Sum(lib => lib.Authors.Values.Sum(a => a.CompletedBookIds.Count));

        // Warn if data is empty but user has marked books before
        if (bookCount == 0 && _settingsService.Settings.HasMarkedAnyBookComplete)
        {
            return "Warning: there are no marked books to save. This may indicate a problem.";
        }

        // Save with validation
        await SaveToAppDataAsync();

        // Verify the save was successful
        if (File.Exists(_appDataFilePath))
        {
            var fileInfo = new FileInfo(_appDataFilePath);
            if (fileInfo.Length == 0)
            {
                return "Warning: the saved file is 0 bytes. Something went wrong while saving.";
            }
        }

        return null; // All OK
    }

    /// <summary>
    /// Get or create library data for the current library
    /// </summary>
    private CompletedLibraryData GetCurrentLibrary()
    {
        var libraryKey = CurrentLibraryKey ?? "default";

        if (!_data.Libraries.TryGetValue(libraryKey, out var library))
        {
            library = new CompletedLibraryData { LibraryName = CurrentLibraryName };
            _data.Libraries[libraryKey] = library;
        }

        // Update library name if changed
        if (!string.IsNullOrEmpty(CurrentLibraryName) && library.LibraryName != CurrentLibraryName)
        {
            library.LibraryName = CurrentLibraryName;
        }

        return library;
    }

    /// <summary>
    /// Get author data from the current library
    /// </summary>
    private CompletedAuthorData? GetAuthorData(string authorRatingKey)
    {
        var library = GetCurrentLibrary();
        library.Authors.TryGetValue(authorRatingKey, out var data);
        return data;
    }

    /// <summary>
    /// Get or create author data in the current library
    /// </summary>
    private CompletedAuthorData GetOrCreateAuthorData(string authorRatingKey)
    {
        var library = GetCurrentLibrary();

        if (!library.Authors.TryGetValue(authorRatingKey, out var data))
        {
            data = new CompletedAuthorData();
            library.Authors[authorRatingKey] = data;
        }

        return data;
    }

    #region Public API

    public void UpdateAuthorBookCount(string authorRatingKey, int totalBooks)
    {
        if (!_isAppDataAccessible) return;

        var data = GetOrCreateAuthorData(authorRatingKey);

        if (data.TotalBooks != totalBooks)
        {
            data.TotalBooks = totalBooks;
            SaveData();
        }
    }

    public bool IsBookCompleted(string authorRatingKey, string bookRatingKey)
    {
        var data = GetAuthorData(authorRatingKey);
        var result = data?.CompletedBookIds.Contains(bookRatingKey) ?? false;
        // Only log if book IS completed to reduce noise
        if (result)
        {
            Console.WriteLine($"[CompletedBooks] IsBookCompleted: LibraryKey={CurrentLibraryKey}, Author={authorRatingKey}, Book={bookRatingKey} => {result}");
        }
        return result;
    }

    public bool IsAuthorFullyCompleted(string authorRatingKey)
    {
        var data = GetAuthorData(authorRatingKey);
        return data?.IsFullyCompleted ?? false;
    }

    public (int completed, int total) GetAuthorStats(string authorRatingKey)
    {
        var data = GetAuthorData(authorRatingKey);
        if (data != null)
        {
            return (data.CompletedBookIds.Count, data.TotalBooks);
        }
        return (0, 0);
    }

    public void MarkBookAsCompleted(string authorRatingKey, string bookRatingKey, int authorTotalBooks)
    {
        Console.WriteLine($"[CompletedBooks] MarkBookAsCompleted called - LibraryKey: {CurrentLibraryKey}, AuthorKey: {authorRatingKey}, BookKey: {bookRatingKey}, IsConnected: {_isAppDataAccessible}");

        if (!_isAppDataAccessible)
        {
            Console.WriteLine("[CompletedBooks] Not connected, returning without marking");
            return;
        }

        var data = GetOrCreateAuthorData(authorRatingKey);
        Console.WriteLine($"[CompletedBooks] Author data - TotalBooks: {data.TotalBooks}, CompletedCount: {data.CompletedBookIds.Count}");

        if (data.TotalBooks != authorTotalBooks)
        {
            data.TotalBooks = authorTotalBooks;
        }

        if (data.CompletedBookIds.Add(bookRatingKey))
        {
            Console.WriteLine($"[CompletedBooks] Book added to completed list, new count: {data.CompletedBookIds.Count}");

            // Set flag that user has marked at least one book
            if (!_settingsService.Settings.HasMarkedAnyBookComplete)
            {
                _settingsService.Settings.HasMarkedAnyBookComplete = true;
                _settingsService.SaveSettings();
            }

            SaveData();
        }
        else
        {
            Console.WriteLine("[CompletedBooks] Book was already in completed list");
        }
    }

    public void MarkBookAsIncomplete(string authorRatingKey, string bookRatingKey)
    {
        if (!_isAppDataAccessible) return;

        var data = GetAuthorData(authorRatingKey);
        if (data != null && data.CompletedBookIds.Remove(bookRatingKey))
        {
            SaveData();
        }
    }

    /// <summary>
    /// Mark multiple books as completed in a single batch operation.
    /// Only saves once at the end for better performance.
    /// </summary>
    public void MarkBooksAsCompleted(string authorRatingKey, IEnumerable<string> bookRatingKeys, int authorTotalBooks)
    {
        if (!_isAppDataAccessible) return;

        var data = GetOrCreateAuthorData(authorRatingKey);

        if (data.TotalBooks != authorTotalBooks)
        {
            data.TotalBooks = authorTotalBooks;
        }

        var anyAdded = false;
        foreach (var bookRatingKey in bookRatingKeys)
        {
            if (data.CompletedBookIds.Add(bookRatingKey))
            {
                anyAdded = true;
            }
        }

        if (anyAdded)
        {
            SaveData();
        }
    }

    public int GetTotalCompletedBooks()
    {
        return _data.Libraries.Values.Sum(lib => lib.Authors.Values.Sum(a => a.CompletedBookIds.Count));
    }

    public int GetFullyCompletedAuthorsCount()
    {
        return _data.Libraries.Values.Sum(lib => lib.Authors.Values.Count(a => a.IsFullyCompleted));
    }

    /// <summary>
    /// Remove completed book IDs that no longer exist in Plex.
    /// Call this when loading an author's books to clean up stale data.
    /// </summary>
    public void CleanupStaleBookIds(string authorRatingKey, IEnumerable<string> validBookIds)
    {
        if (!_isAppDataAccessible) return;

        var data = GetAuthorData(authorRatingKey);
        if (data != null)
        {
            var validSet = new HashSet<string>(validBookIds);
            var staleIds = data.CompletedBookIds.Where(id => !validSet.Contains(id)).ToList();

            if (staleIds.Count > 0)
            {
                foreach (var staleId in staleIds)
                {
                    data.CompletedBookIds.Remove(staleId);
                }
                Console.WriteLine($"Cleaned up {staleIds.Count} stale book ID(s) for author {authorRatingKey}");
                SaveData();
            }
        }
    }

    #endregion
}
