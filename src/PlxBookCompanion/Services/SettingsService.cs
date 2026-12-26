using System.Text.Json;
using PlxBookCompanion.Models;

namespace PlxBookCompanion.Services;

/// <summary>
/// Service for managing application settings persistence
/// </summary>
public class SettingsService
{
    private const string SettingsFileName = "settings.json";
    private AppSettings? _settings;
    private readonly string _settingsFilePath;

    /// <summary>
    /// Event fired when settings are saved
    /// </summary>
    public event Action? OnSettingsChanged;

    public SettingsService()
    {
        // Store settings in app's local data folder
        var appDataPath = AppPaths.Data;
        _settingsFilePath = Path.Combine(appDataPath, SettingsFileName);
    }

    /// <summary>
    /// Get current settings (loads from disk if not cached)
    /// </summary>
    public AppSettings Settings => _settings ??= LoadSettings();

    /// <summary>
    /// Check if settings are configured
    /// </summary>
    public bool IsConfigured => Settings.IsConfigured;

    /// <summary>
    /// Load settings from disk
    /// </summary>
    public AppSettings LoadSettings()
    {
        try
        {
            if (File.Exists(_settingsFilePath))
            {
                var json = File.ReadAllText(_settingsFilePath);
                var settings = JsonSerializer.Deserialize<AppSettings>(json);
                if (settings != null)
                {
                    _settings = settings;
                    return settings;
                }
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[SettingsService] Error loading settings: {ex.Message}");
        }

        _settings = new AppSettings();
        return _settings;
    }

    /// <summary>
    /// Whether the last <see cref="SaveSettings"/> actually reached disk. The settings page
    /// shows the failure instead of reporting success.
    /// </summary>
    public bool LastSaveSucceeded { get; private set; } = true;

    /// <summary>Why the last save failed, when it did.</summary>
    public string? LastSaveError { get; private set; }

    public bool SaveSettings()
    {
        try
        {
            var json = JsonSerializer.Serialize(_settings, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(_settingsFilePath, json);

            // Written is not the same as stored. Read it back before claiming anything: a full disk
            // or a revoked directory can make the write look fine and leave nothing behind.
            var readBack = File.ReadAllText(_settingsFilePath);
            if (readBack.Length != json.Length)
                throw new IOException($"Wrote {json.Length} characters but read back {readBack.Length}.");

            LastSaveSucceeded = true;
            LastSaveError = null;
            Console.WriteLine($"[SettingsService] Settings saved to {_settingsFilePath}");
            OnSettingsChanged?.Invoke();
            return true;
        }
        catch (Exception ex)
        {
            LastSaveSucceeded = false;
            LastSaveError = ex.Message;
            Console.WriteLine($"[SettingsService] Error saving settings: {ex.Message}");
            return false;
        }
    }

    /// <summary>
    /// Update settings and save
    /// </summary>
    public void UpdateSettings(AppSettings settings)
    {
        _settings = settings;
        SaveSettings();
    }

    /// <summary>
    /// Get library mapping by Plex library key
    /// </summary>
    public LibraryMapping? GetLibraryMapping(string plexLibraryKey)
    {
        return Settings.LibraryMappings.TryGetValue(plexLibraryKey, out var mapping) ? mapping : null;
    }

    /// <summary>
    /// Get library mapping by Plex library title
    /// </summary>
    public LibraryMapping? GetLibraryMappingByTitle(string plexTitle)
    {
        return Settings.LibraryMappings.Values
            .FirstOrDefault(m => m.PlexLibraryTitle.Equals(plexTitle, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Add or update a library mapping
    /// </summary>
    public void SetLibraryMapping(string plexLibraryKey, string plexLibraryTitle, string localFolderPath)
    {
        Settings.LibraryMappings[plexLibraryKey] = new LibraryMapping
        {
            PlexLibraryKey = plexLibraryKey,
            PlexLibraryTitle = plexLibraryTitle,
            LocalFolderPath = localFolderPath
        };
        SaveSettings();
    }

    /// <summary>
    /// Remove a library mapping
    /// </summary>
    public void RemoveLibraryMapping(string plexLibraryKey)
    {
        if (Settings.LibraryMappings.Remove(plexLibraryKey))
        {
            SaveSettings();
        }
    }

    /// <summary>
    /// Get all configured library folder paths
    /// </summary>
    public IEnumerable<string> GetConfiguredLibraryFolders()
    {
        return Settings.LibraryMappings.Values.Select(m => m.LocalFolderPath);
    }

    /// <summary>
    /// Check if a Plex library has a configured mapping
    /// </summary>
    public bool HasLibraryMapping(string plexLibraryKey)
    {
        return Settings.LibraryMappings.ContainsKey(plexLibraryKey);
    }

    /// <summary>
    /// Check if a Plex library is hidden
    /// </summary>
    public bool IsLibraryHidden(string plexLibraryKey)
    {
        return Settings.HiddenLibraries.Contains(plexLibraryKey);
    }

    /// <summary>
    /// Get visible (non-hidden) library mappings
    /// </summary>
    public IEnumerable<LibraryMapping> GetVisibleLibraryMappings()
    {
        return Settings.LibraryMappings.Values
            .Where(m => !Settings.HiddenLibraries.Contains(m.PlexLibraryKey));
    }

    /// <summary>
    /// Validate that all configured folders are accessible (exist and are writable)
    /// Groups issues by base volume to avoid duplicate warnings for subfolders
    /// </summary>
    /// <returns>List of folder access issues grouped by base volume, empty if all OK</returns>
    public List<FolderAccessIssue> ValidateFolderAccess()
    {
        // Collect all configured paths
        var allPaths = new List<(string path, string name)>();

        if (!string.IsNullOrEmpty(Settings.DownloadFolder))
            allPaths.Add((Settings.DownloadFolder, "Download Folder"));

        if (!string.IsNullOrEmpty(Settings.ReadyFolder))
            allPaths.Add((Settings.ReadyFolder, "Ready Folder"));

        if (!string.IsNullOrEmpty(Settings.NfoFolder))
            allPaths.Add((Settings.NfoFolder, "NFO Folder"));

        if (!string.IsNullOrEmpty(Settings.AppDataFolder))
            allPaths.Add((Settings.AppDataFolder, "App Data Folder"));

        foreach (var mapping in Settings.LibraryMappings.Values)
        {
            if (!string.IsNullOrEmpty(mapping.LocalFolderPath))
                allPaths.Add((mapping.LocalFolderPath, $"Library: {mapping.PlexLibraryTitle}"));
        }

        // Group paths by their base volume (e.g., /Volumes/audiobooks)
        var volumeGroups = new Dictionary<string, List<string>>();
        foreach (var (path, name) in allPaths)
        {
            var baseVolume = GetBaseVolume(path);
            if (!volumeGroups.ContainsKey(baseVolume))
                volumeGroups[baseVolume] = new List<string>();
            volumeGroups[baseVolume].Add(name);
        }

        // Check each base volume once
        var issues = new List<FolderAccessIssue>();
        foreach (var (baseVolume, folderNames) in volumeGroups)
        {
            var issue = CheckFolderAccess(baseVolume, string.Join(", ", folderNames));
            if (issue != null)
            {
                // Update the issue to show the base volume path, not individual folder
                issue.FolderName = $"{folderNames.Count} folders";
                issues.Add(issue);
            }
        }

        return issues;
    }

    /// <summary>
    /// Extract the base volume path from a full path
    /// e.g., "/Volumes/audiobooks/English/subfolder" -> "/Volumes/audiobooks"
    /// </summary>
    private string GetBaseVolume(string path)
    {
        if (string.IsNullOrEmpty(path))
            return path;

        // For /Volumes/xxx/... paths, extract /Volumes/xxx
        if (path.StartsWith("/Volumes/"))
        {
            var parts = path.Split('/');
            if (parts.Length >= 3)
            {
                return $"/Volumes/{parts[2]}";
            }
        }

        // For other paths, return the path itself
        return path;
    }

    private FolderAccessIssue? CheckFolderAccess(string path, string folderName)
    {
        try
        {
            if (!System.IO.Directory.Exists(path))
            {
                // Check if the volume is mounted (for network paths like /Volumes/...)
                if (path.StartsWith("/Volumes/"))
                {
                    var volumeName = path.Split('/').Skip(2).FirstOrDefault();
                    return new FolderAccessIssue
                    {
                        FolderName = folderName,
                        Path = path,
                        Error = $"Volume '{volumeName}' is not mounted"
                    };
                }
                return new FolderAccessIssue
                {
                    FolderName = folderName,
                    Path = path,
                    Error = "Folder does not exist"
                };
            }

            // Try to write a test file to verify write access
            var testFile = Path.Combine(path, $".plxbookcompanion-access-test-{Guid.NewGuid()}.tmp");
            try
            {
                File.WriteAllText(testFile, "test");
                File.Delete(testFile);
            }
            catch (UnauthorizedAccessException)
            {
                return new FolderAccessIssue
                {
                    FolderName = folderName,
                    Path = path,
                    Error = "No write permission"
                };
            }
            catch (IOException ex)
            {
                return new FolderAccessIssue
                {
                    FolderName = folderName,
                    Path = path,
                    Error = ex.Message
                };
            }

            return null; // No issues
        }
        catch (Exception ex)
        {
            return new FolderAccessIssue
            {
                FolderName = folderName,
                Path = path,
                Error = ex.Message
            };
        }
    }
}

/// <summary>
/// Represents a folder access issue
/// </summary>
public class FolderAccessIssue
{
    public string FolderName { get; set; } = "";
    public string Path { get; set; } = "";
    public string Error { get; set; } = "";
}
