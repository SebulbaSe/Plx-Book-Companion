using PlxBookCompanion.Models;

namespace PlxBookCompanion.Services;

/// <summary>
/// Singleton service that caches PrepareAudiobook page state to avoid re-loading
/// when navigating between pages or up/down in folder hierarchy.
/// </summary>
public class PrepareAudiobookStateService
{
    // Cache for directory entries by path
    private readonly Dictionary<string, CachedDirectory> _directoryCache = new();

    // Current navigation state
    public string? CurrentPath { get; set; }

    // Metadata state for current folder (preserved during navigation)
    public MetadataState? CurrentMetadataState { get; set; }

    /// <summary>
    /// Get cached directory entries, or null if not cached
    /// </summary>
    public List<FileSystemEntry>? GetCachedEntries(string path)
    {
        if (_directoryCache.TryGetValue(path, out var cached))
        {
            // Check if cache is still fresh (5 minutes)
            if (DateTime.Now - cached.CachedAt < TimeSpan.FromMinutes(5))
            {
                return cached.Entries;
            }
            // Cache expired, remove it
            _directoryCache.Remove(path);
        }
        return null;
    }

    /// <summary>
    /// Cache directory entries
    /// </summary>
    public void CacheEntries(string path, List<FileSystemEntry> entries)
    {
        _directoryCache[path] = new CachedDirectory
        {
            Entries = entries,
            CachedAt = DateTime.Now
        };
    }

    /// <summary>
    /// Invalidate cache for a specific path (e.g., after file operations)
    /// </summary>
    public void InvalidateCache(string path)
    {
        _directoryCache.Remove(path);
    }

    /// <summary>
    /// Clear all cached data
    /// </summary>
    public void ClearAll()
    {
        _directoryCache.Clear();
        CurrentPath = null;
        CurrentMetadataState = null;
    }

    /// <summary>
    /// Save metadata state for a specific folder
    /// </summary>
    public void SaveMetadataState(string path, MetadataState state)
    {
        state.FolderPath = path;
        CurrentMetadataState = state;
    }

    /// <summary>
    /// Get metadata state if it matches the current path
    /// </summary>
    public MetadataState? GetMetadataState(string path)
    {
        if (CurrentMetadataState?.FolderPath == path)
        {
            return CurrentMetadataState;
        }
        return null;
    }

    /// <summary>
    /// Clear metadata state (when navigating to different folder)
    /// </summary>
    public void ClearMetadataState()
    {
        CurrentMetadataState = null;
    }

    private class CachedDirectory
    {
        public List<FileSystemEntry> Entries { get; set; } = new();
        public DateTime CachedAt { get; set; }
    }
}

/// <summary>
/// Represents a file or folder entry in the browser
/// </summary>
public class FileSystemEntry
{
    public string Name { get; set; } = "";
    public string Path { get; set; } = "";
    public bool IsDirectory { get; set; }
    public int SubfolderCount { get; set; }
    public int AudioFileCount { get; set; }
    public long FileSize { get; set; }
    public DateTime ModifiedDate { get; set; }
    public uint Disc { get; set; }
    public uint Track { get; set; }
}

/// <summary>
/// Saves the metadata search/edit state for a folder
/// </summary>
public class MetadataState
{
    public string? FolderPath { get; set; }

    // Search state. In-progress flags are deliberately not persisted: a restored "searching"
    // flag with no running search behind it would spin forever.
    public bool ShowMetadataForm { get; set; }
    public NfoMetadata? ExtractedMetadata { get; set; }
    public string SearchTitle { get; set; } = "";
    public string SearchAuthor { get; set; } = "";
    public List<StorytelSearchResult>? StorytelResults { get; set; }
    public StorytelSearchResult? SelectedResult { get; set; }

    // Editing fields
    public string EditTitle { get; set; } = "";
    public string EditAuthor { get; set; } = "";
    public string EditNarrators { get; set; } = "";
    public string EditPublisher { get; set; } = "";
    public string EditCollection { get; set; } = "";
    public List<string> EditGenresList { get; set; } = new();
    public string EditDescription { get; set; } = "";
    public string? SaveMessage { get; set; }
    public bool SaveSuccess { get; set; }
}
