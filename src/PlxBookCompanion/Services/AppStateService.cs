using PlxBookCompanion.Models;

namespace PlxBookCompanion.Services;

/// <summary>
/// Shared application state service - singleton that persists across page navigation.
/// Handles Plex authentication state and shared data between pages.
/// </summary>
public class AppStateService
{
    private readonly PlexService _plexService;

    public AppStateService(PlexService plexService)
    {
        _plexService = plexService;
    }

    // Authentication state
    public bool IsAuthenticated => _plexService.IsAuthenticated;
    public PlexUser? CurrentUser => _plexService.CurrentUser;

    // Server/Library selection (persisted across pages)
    public List<PlexServer>? Servers { get; set; }
    public PlexServer? SelectedServer { get; private set; }
    public List<Models.Directory>? Libraries { get; set; }
    public Models.Directory? SelectedLibrary { get; private set; }

    // Busy state - blocks tab navigation during file operations
    public bool IsBusy { get; private set; }
    public string? BusyMessage { get; private set; }
    /// <summary>False when the page already shows its own progress, so the header stays quiet while navigation is still blocked.</summary>
    public bool ShowBusyIndicator { get; private set; } = true;

    public void SetBusy(string? message = null, bool showIndicator = true)
    {
        IsBusy = true;
        BusyMessage = message;
        ShowBusyIndicator = showIndicator;
        NotifyStateChanged();
    }

    public void ClearBusy()
    {
        IsBusy = false;
        BusyMessage = null;
        ShowBusyIndicator = true;
        NotifyStateChanged();
    }

    // Events for state changes
    public event Action? OnStateChanged;
    public event Action? OnAuthenticationChanged;

    // Preference keys for persistence
    private const string ServerNameKey = "selected_server_name";
    private const string ServerUrlKey = "selected_server_url";
    private const string ServerTokenKey = "selected_server_token";
    private const string LibraryKeyKey = "selected_library_key";
    private const string LibraryTitleKey = "selected_library_title";

    /// <summary>
    /// Initialize authentication - called on app startup
    /// </summary>
    public async Task InitializeAsync()
    {
        if (!_plexService.IsAuthenticated)
        {
            await _plexService.TryRestoreAuthAsync();
        }

        if (_plexService.IsAuthenticated)
        {
            await LoadServersAsync();
            await TryRestoreSelectionAsync();
        }

        OnAuthenticationChanged?.Invoke();
    }

    /// <summary>
    /// Request a new PIN for authentication
    /// </summary>
    public async Task<PlexPinResponse?> RequestPinAsync()
    {
        return await _plexService.RequestPinAsync();
    }

    /// <summary>
    /// Check if PIN has been authenticated
    /// </summary>
    public async Task<PlexPinAuthResult> CheckPinAuthAsync(int pinId)
    {
        var result = await _plexService.CheckPinAuthAsync(pinId);
        if (result.IsSuccess)
        {
            await LoadServersAsync();
            OnAuthenticationChanged?.Invoke();
        }
        return result;
    }

    /// <summary>
    /// Load available servers
    /// </summary>
    public async Task LoadServersAsync()
    {
        // Retry a few times in case network isn't ready yet
        for (int attempt = 0; attempt < 3; attempt++)
        {
            Servers = await _plexService.GetServersAsync();
            if (Servers?.Count > 0)
                break;
            await Task.Delay((attempt + 1) * 1000);
        }
        NotifyStateChanged();
    }

    /// <summary>
    /// Select a server and load its libraries
    /// </summary>
    public async Task<string?> SelectServerAsync(PlexServer server)
    {
        try
        {
            SelectedServer = server;
            _plexService.ServerAddress = server.GetUrl();

            if (!string.IsNullOrEmpty(server.accessToken))
            {
                _plexService.Token = server.accessToken;
            }

            Libraries = await _plexService.GetLibrariesAsync();
            NotifyStateChanged();
            return null; // Success
        }
        catch (Exception ex)
        {
            SelectedServer = null;
            Libraries = null;
            return ex.Message;
        }
    }

    /// <summary>
    /// Select a library
    /// </summary>
    public void SelectLibrary(Models.Directory library)
    {
        SelectedLibrary = library;
        SaveSelection();
        NotifyStateChanged();
    }

    /// <summary>
    /// Clear server selection
    /// </summary>
    public void ClearServerSelection()
    {
        SelectedServer = null;
        Libraries = null;
        SelectedLibrary = null;
        ClearSavedSelection();
        NotifyStateChanged();
    }

    /// <summary>
    /// Clear library selection
    /// </summary>
    public void ClearLibrarySelection()
    {
        SelectedLibrary = null;
        ClearSavedSelection();
        NotifyStateChanged();
    }

    /// <summary>
    /// Logout and clear all state
    /// </summary>
    public void Logout()
    {
        _plexService.Logout();
        Servers = null;
        SelectedServer = null;
        Libraries = null;
        SelectedLibrary = null;
        ClearSavedSelection();
        OnAuthenticationChanged?.Invoke();
    }

    /// <summary>
    /// Get the Plex service for direct API calls
    /// </summary>
    public PlexService PlexService => _plexService;

    private async Task TryRestoreSelectionAsync()
    {
        try
        {
            var serverName = Preferences.Default.Get<string?>(ServerNameKey, null);
            var serverUrl = Preferences.Default.Get<string?>(ServerUrlKey, null);
            var serverToken = Preferences.Default.Get<string?>(ServerTokenKey, null);
            var libraryKey = Preferences.Default.Get<string?>(LibraryKeyKey, null);

            if (string.IsNullOrEmpty(serverUrl) || string.IsNullOrEmpty(libraryKey))
                return;

            // Restore server connection
            _plexService.ServerAddress = serverUrl;
            if (!string.IsNullOrEmpty(serverToken))
            {
                _plexService.Token = serverToken;
            }

            SelectedServer = new PlexServer
            {
                name = serverName,
                accessToken = serverToken
            };

            // Load libraries and find the saved one
            Libraries = await _plexService.GetLibrariesAsync();
            SelectedLibrary = Libraries?.FirstOrDefault(l => l.Key == libraryKey);

            NotifyStateChanged();
        }
        catch (Exception ex)
        {
            Console.WriteLine($"TryRestoreSelectionAsync error: {ex.Message}");
            ClearSavedSelection();
        }
    }

    private void SaveSelection()
    {
        if (SelectedServer != null && SelectedLibrary != null)
        {
            Preferences.Default.Set(ServerNameKey, SelectedServer.name ?? "");
            Preferences.Default.Set(ServerUrlKey, _plexService.ServerAddress ?? "");
            Preferences.Default.Set(ServerTokenKey, _plexService.Token ?? "");
            Preferences.Default.Set(LibraryKeyKey, SelectedLibrary.Key ?? "");
            Preferences.Default.Set(LibraryTitleKey, SelectedLibrary.Title ?? "");
        }
    }

    private void ClearSavedSelection()
    {
        Preferences.Default.Remove(ServerNameKey);
        Preferences.Default.Remove(ServerUrlKey);
        Preferences.Default.Remove(ServerTokenKey);
        Preferences.Default.Remove(LibraryKeyKey);
        Preferences.Default.Remove(LibraryTitleKey);
    }

    private void NotifyStateChanged() => OnStateChanged?.Invoke();
}
