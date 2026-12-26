using Flurl.Http;
using Newtonsoft.Json;
using PlxBookCompanion.Helpers;
using PlxBookCompanion.Models;

namespace PlxBookCompanion.Services;

/// <summary>
/// Service for Plex API communication
/// </summary>
public class PlexService
{
    /// <summary>Plex wants an identifier per installation, so one is made up the first time.</summary>
    private static readonly string ClientIdentifier = GetClientIdentifier();

    private static string GetClientIdentifier()
    {
        const string key = "plex_client_identifier";
        var id = Preferences.Default.Get(key, "");
        if (id.Length == 0)
        {
            id = Guid.NewGuid().ToString();
            Preferences.Default.Set(key, id);
        }
        return id;
    }

    private const string ProductName = "PlxBook Companion";
    private const string PlexTvUrl = "https://plex.tv";
    private const string TokenKey = "plex_auth_token";

    // Next to LogService's file.
    private static readonly string LogPath = System.IO.Path.Combine(AppPaths.Logs, "plex-scan.log");

    private static void Log(string message)
    {
        var line = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {message}";
        Console.WriteLine(line);
        try { File.AppendAllText(LogPath, line + Environment.NewLine); } catch { }
    }

    private readonly SettingsService _settingsService;

    public string? ServerAddress { get; set; }
    public string? Token { get; set; }
    public PlexUser? CurrentUser { get; private set; }
    public bool IsAuthenticated => !string.IsNullOrEmpty(Token);

    public PlexService(SettingsService settingsService)
    {
        _settingsService = settingsService;
        Log("=== PlexService started ===");
    }

    // Event for authentication state changes
    public event Action? AuthStateChanged;

    /// <summary>
    /// Try to restore saved authentication on startup
    /// </summary>
    public async Task<bool> TryRestoreAuthAsync()
    {
        try
        {
            var savedToken = Preferences.Default.Get<string>(TokenKey, null);
            if (!string.IsNullOrEmpty(savedToken))
            {
                return await SetTokenAsync(savedToken);
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"TryRestoreAuthAsync error: {ex.Message}");
        }
        return false;
    }

    /// <summary>
    /// Save token to preferences
    /// </summary>
    private void SaveToken(string? token)
    {
        if (!string.IsNullOrEmpty(token))
        {
            Preferences.Default.Set(TokenKey, token);
        }
        else
        {
            Preferences.Default.Remove(TokenKey);
        }
    }

    #region Authentication

    /// <summary>
    /// Request a PIN for authentication via plex.tv/link
    /// </summary>
    public async Task<PlexPinResponse?> RequestPinAsync()
    {
        try
        {
            var pinUrl = $"{PlexTvUrl}/api/v2/pins";

            var response = await pinUrl
                .WithTimeout(10)
                .WithHeader("X-Plex-Product", ProductName)
                .WithHeader("X-Plex-Version", "1.0")
                .WithHeader("X-Plex-Platform", "Desktop")
                .WithHeader("X-Plex-Client-Identifier", ClientIdentifier)
                .WithHeader("Content-Type", "application/json")
                .WithHeader("Accept", "application/json")
                .AllowHttpStatus(201)
                .PostJsonAsync(new { strong = false });

            var rawResponse = await response.GetStringAsync();
            return JsonConvert.DeserializeObject<PlexPinResponse>(rawResponse);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"PIN request error: {ex.Message}");
            return null;
        }
    }

    /// <summary>
    /// Check if PIN has been authenticated and retrieve token
    /// </summary>
    public async Task<PlexPinAuthResult> CheckPinAuthAsync(int pinId)
    {
        try
        {
            var checkUrl = $"{PlexTvUrl}/api/v2/pins/{pinId}";

            var rawResponse = await checkUrl
                .WithTimeout(10)
                .WithHeader("X-Plex-Product", ProductName)
                .WithHeader("X-Plex-Version", "1.0")
                .WithHeader("X-Plex-Platform", "Desktop")
                .WithHeader("X-Plex-Client-Identifier", ClientIdentifier)
                .WithHeader("Accept", "application/json")
                .GetStringAsync();

            var response = JsonConvert.DeserializeObject<PlexPinResponse>(rawResponse);

            if (!string.IsNullOrEmpty(response?.authToken))
            {
                Token = response.authToken;
                SaveToken(response.authToken); // Save token for next session
                CurrentUser = await GetUserInfoAsync(response.authToken);
                AuthStateChanged?.Invoke();

                return new PlexPinAuthResult
                {
                    IsSuccess = true,
                    AuthToken = response.authToken,
                    User = CurrentUser
                };
            }

            return new PlexPinAuthResult
            {
                IsSuccess = false,
                ErrorMessage = "PIN not yet authenticated"
            };
        }
        catch (Exception ex)
        {
            return new PlexPinAuthResult
            {
                IsSuccess = false,
                ErrorMessage = $"Failed to check PIN: {ex.Message}"
            };
        }
    }

    /// <summary>
    /// Get user information using auth token
    /// </summary>
    private async Task<PlexUser?> GetUserInfoAsync(string authToken)
    {
        try
        {
            var userUrl = $"{PlexTvUrl}/users/account.json";
            var response = await userUrl
                .WithTimeout(10)
                .WithHeader("X-Plex-Product", ProductName)
                .WithHeader("X-Plex-Version", "1.0")
                .WithHeader("X-Plex-Platform", "Desktop")
                .WithHeader("X-Plex-Client-Identifier", ClientIdentifier)
                .WithHeader("X-Plex-Token", authToken)
                .WithHeader("Accept", "application/json")
                .GetJsonAsync<dynamic>();

            var user = response.user;
            return new PlexUser
            {
                id = user.id,
                uuid = user.uuid,
                email = user.email,
                username = user.username,
                title = user.title,
                thumb = user.thumb,
                authToken = authToken
            };
        }
        catch
        {
            return new PlexUser { authToken = authToken };
        }
    }

    /// <summary>
    /// Get available servers for the authenticated user
    /// </summary>
    public async Task<List<PlexServer>> GetServersAsync()
    {
        if (!IsAuthenticated)
        {
            Console.WriteLine("GetServersAsync: Not authenticated");
            return new List<PlexServer>();
        }

        try
        {
            var url = $"{PlexTvUrl}/api/v2/resources?includeHttps=1&includeRelay=1";
            Console.WriteLine($"GetServersAsync: Fetching from {url}");

            var rawResponse = await url
                .WithTimeout(10)
                .WithHeader("X-Plex-Product", ProductName)
                .WithHeader("X-Plex-Version", "1.0")
                .WithHeader("X-Plex-Platform", "Desktop")
                .WithHeader("X-Plex-Client-Identifier", ClientIdentifier)
                .WithHeader("X-Plex-Token", Token)
                .WithHeader("Accept", "application/json")
                .GetStringAsync();

            Console.WriteLine($"GetServersAsync: Got response length {rawResponse?.Length ?? 0}");

            // Use JArray instead of dynamic to avoid AOT JIT issues on macOS Catalyst
            var resources = Newtonsoft.Json.Linq.JArray.Parse(rawResponse ?? "[]");
            Console.WriteLine($"GetServersAsync: Parsed {resources.Count} resources");

            var servers = new List<PlexServer>();

            foreach (var resource in resources)
            {
                var provides = resource["provides"]?.ToString() ?? "";
                var name = resource["name"]?.ToString() ?? "unknown";
                var owned = (bool?)resource["owned"] ?? false;
                Console.WriteLine($"GetServersAsync: Resource '{name}' provides='{provides}' owned={owned}");

                if (provides.Contains("server"))
                {
                    var connections = resource["connections"] as Newtonsoft.Json.Linq.JArray;
                    if (connections != null)
                    {
                        foreach (var conn in connections)
                        {
                            var server = new PlexServer
                            {
                                name = resource["name"]?.ToString(),
                                address = conn["address"]?.ToString(),
                                port = (int?)conn["port"] ?? 32400,
                                scheme = conn["protocol"]?.ToString(),
                                machineIdentifier = resource["clientIdentifier"]?.ToString(),
                                owned = owned,
                                accessToken = resource["accessToken"]?.ToString()
                            };
                            Console.WriteLine($"GetServersAsync: Added server {server.name} at {server.GetUrl()} owned={server.owned}");
                            servers.Add(server);
                        }
                    }
                }
            }

            Console.WriteLine($"GetServersAsync: Returning {servers.Count} servers");
            return servers;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"GetServersAsync error: {ex.Message}");
            Console.WriteLine($"GetServersAsync stack: {ex.StackTrace}");
            return new List<PlexServer>();
        }
    }

    /// <summary>
    /// Log out and clear authentication
    /// </summary>
    public void Logout()
    {
        Token = null;
        CurrentUser = null;
        ServerAddress = null;
        SaveToken(null); // Clear saved token
        AuthStateChanged?.Invoke();
    }

    /// <summary>
    /// Set authentication from saved token
    /// </summary>
    public async Task<bool> SetTokenAsync(string token)
    {
        Token = token;
        CurrentUser = await GetUserInfoAsync(token);
        AuthStateChanged?.Invoke();
        return CurrentUser != null;
    }

    #endregion

    public string GetBaseUrl()
    {
        if (string.IsNullOrEmpty(ServerAddress))
            throw new InvalidOperationException("Server address not configured");

        var address = ServerAddress.TrimEnd('/');
        if (!address.StartsWith("http"))
            address = $"http://{address}";
        return address;
    }

    // Lazy-initialized FlurlClient that allows untrusted certificates
    private static readonly Lazy<FlurlClient> _untrustedClient = new(() =>
    {
        var handler = new HttpClientHandler
        {
            ServerCertificateCustomValidationCallback = (_, _, _, _) => true
        };
        var httpClient = new HttpClient(handler);
        return new FlurlClient(httpClient);
    });

    private IFlurlRequest CreateRequest(string url)
    {
        // Use the untrusted client to allow self-signed certificates for local Plex servers
        var request = _untrustedClient.Value.Request(url)
            .WithHeader("Accept", "application/json")
            .WithHeader("X-Plex-Client-Identifier", ClientIdentifier)
            .WithHeader("X-Plex-Product", ProductName)
            .WithHeader("X-Plex-Version", "1.0.0")
            .WithHeader("X-Plex-Platform", "Desktop");

        if (!string.IsNullOrEmpty(Token))
            request = request.WithHeader("X-Plex-Token", Token);

        return request;
    }

    /// <summary>
    /// Test connection to server
    /// </summary>
    public async Task<bool> TestConnectionAsync()
    {
        try
        {
            var url = $"{GetBaseUrl()}/";
            var response = await CreateRequest(url).GetAsync();
            return response.StatusCode == 200;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Get all libraries from server
    /// </summary>
    public async Task<List<Models.Directory>> GetLibrariesAsync()
    {
        var url = $"{GetBaseUrl()}/library/sections";
        var result = await CreateRequest(url).GetJsonAsync<PlexContainer>();
        return result?.MediaContainer?.Directory?.ToList() ?? new List<Models.Directory>();
    }

    /// <summary>
    /// Genre tags Plex knows on the books of a library (album level, type 9). Feeds the genre
    /// autocomplete. Artist-level genres are deliberately left out: they carry the music agent's
    /// noise ("Ambient", "Alternativ musik") rather than what anyone tags an audiobook with.
    /// </summary>
    public async Task<List<string>> GetLibraryGenresAsync(string libraryKey)
    {
        try
        {
            var url = $"{GetBaseUrl()}/library/sections/{libraryKey}/genre?type=9";
            var result = await CreateRequest(url).GetJsonAsync<PlexContainer>();
            return result?.MediaContainer?.Directory?
                .Select(d => d.Title)
                .Where(t => !string.IsNullOrWhiteSpace(t))
                .Select(t => t!)
                .Distinct(StringComparer.CurrentCultureIgnoreCase)
                .ToList() ?? new List<string>();
        }
        catch (Exception ex)
        {
            Console.WriteLine($"GetLibraryGenresAsync({libraryKey}) error: {ex.Message}");
            return new List<string>();
        }
    }

    /// <summary>
    /// Narrator tags Plex knows on the books of a library. Narrators are stored as style tags on the
    /// album (see UpdateBookNarratorsAsync), so that is where the autocomplete reads them from.
    /// </summary>
    public Task<List<string>> GetLibraryNarratorsAsync(string libraryKey) => GetLibraryTagsAsync(libraryKey, "style");

    /// <summary>Collection tags Plex knows on the books of a library. A book's series is a collection.</summary>
    public Task<List<string>> GetLibraryCollectionsAsync(string libraryKey) => GetLibraryTagsAsync(libraryKey, "collection");

    /// <summary>One of Plex's tag lists for a library, at album level.</summary>
    private async Task<List<string>> GetLibraryTagsAsync(string libraryKey, string tag)
    {
        try
        {
            var url = $"{GetBaseUrl()}/library/sections/{libraryKey}/{tag}?type=9";
            var result = await CreateRequest(url).GetJsonAsync<PlexContainer>();
            return result?.MediaContainer?.Directory?
                .Select(d => d.Title)
                .Where(t => !string.IsNullOrWhiteSpace(t))
                .Select(t => t!)
                .Distinct(StringComparer.CurrentCultureIgnoreCase)
                .ToList() ?? new List<string>();
        }
        catch (Exception ex)
        {
            Console.WriteLine($"GetLibraryTagsAsync({libraryKey}, {tag}) error: {ex.Message}");
            return new List<string>();
        }
    }

    /// <summary>
    /// Get all authors (artists) from a library
    /// </summary>
    public async Task<List<Metadata>> GetAuthorsAsync(string libraryKey)
    {
        var url = $"{GetBaseUrl()}/library/sections/{libraryKey}/all?type=8";
        var result = await CreateRequest(url).GetJsonAsync<PlexContainer>();
        return result?.MediaContainer?.Metadata?.ToList() ?? new List<Metadata>();
    }

    /// <summary>
    /// Get all books from a library
    /// </summary>
    public async Task<List<Metadata>> GetBooksAsync(string libraryKey)
    {
        var url = $"{GetBaseUrl()}/library/sections/{libraryKey}/all?type=9";
        var result = await CreateRequest(url).GetJsonAsync<PlexContainer>();
        return result?.MediaContainer?.Metadata?.ToList() ?? new List<Metadata>();
    }

    /// <summary>
    /// Get track counts per book (by fetching all tracks and grouping by parent)
    /// Returns a dictionary of bookRatingKey -> trackCount
    /// </summary>
    public async Task<Dictionary<string, int>> GetBookTrackCountsAsync(string libraryKey)
    {
        try
        {
            // Get all tracks (type=10) - more efficient than calling /children for each book
            var url = $"{GetBaseUrl()}/library/sections/{libraryKey}/all?type=10";
            var result = await CreateRequest(url).GetJsonAsync<PlexContainer>();
            var tracks = result?.MediaContainer?.Metadata?.ToList() ?? new List<Metadata>();

            // Group by parent (book) and count
            return tracks
                .Where(t => !string.IsNullOrEmpty(t.ParentRatingKey))
                .GroupBy(t => t.ParentRatingKey!)
                .ToDictionary(g => g.Key, g => g.Count());
        }
        catch (Exception ex)
        {
            Console.WriteLine($"GetBookTrackCountsAsync error: {ex.Message}");
            return new Dictionary<string, int>();
        }
    }

    /// <summary>
    /// Get all books by a specific author
    /// </summary>
    public async Task<List<Metadata>> GetBooksByAuthorAsync(string authorRatingKey)
    {
        var url = $"{GetBaseUrl()}/library/metadata/{authorRatingKey}/children";
        var result = await CreateRequest(url).GetJsonAsync<PlexContainer>();
        return result?.MediaContainer?.Metadata?.ToList() ?? new List<Metadata>();
    }

    /// <summary>
    /// Get detailed metadata for a book
    /// </summary>
    public async Task<Metadata?> GetBookDetailsAsync(string ratingKey)
    {
        try
        {
            var url = $"{GetBaseUrl()}/library/metadata/{ratingKey}";
            var result = await CreateRequest(url).GetJsonAsync<PlexContainer>();
            return result?.MediaContainer?.Metadata?.FirstOrDefault();
        }
        catch (Exception ex)
        {
            Console.WriteLine($"GetBookDetailsAsync error: {ex.Message}");
            return null;
        }
    }

    /// <summary>
    /// Get tracks (chapters) for a book
    /// </summary>
    public async Task<List<Metadata>> GetBookTracksAsync(string bookRatingKey)
    {
        try
        {
            var url = $"{GetBaseUrl()}/library/metadata/{bookRatingKey}/children";
            var result = await CreateRequest(url).GetJsonAsync<PlexContainer>();
            return result?.MediaContainer?.Metadata?.ToList() ?? new List<Metadata>();
        }
        catch (Exception ex)
        {
            Console.WriteLine($"GetBookTracksAsync error: {ex.Message}");
            return new List<Metadata>();
        }
    }

    /// <summary>
    /// Get the streaming URL for a track
    /// </summary>
    public string GetTrackStreamUrl(Metadata track)
    {
        var partKey = track.Media?.FirstOrDefault()?.Part?.FirstOrDefault()?.Key;
        if (string.IsNullOrEmpty(partKey)) return "";

        var baseUrl = GetBaseUrl();
        return $"{baseUrl}{partKey}?X-Plex-Token={Token}";
    }

    /// <summary>
    /// Get image as base64 data URL (bypasses certificate issues in WebView)
    /// </summary>
    public async Task<string?> GetImageAsBase64Async(string thumbPath, int? width = null, int? height = null)
    {
        try
        {
            if (string.IsNullOrEmpty(thumbPath)) return null;

            string url;
            if (width.HasValue || height.HasValue)
            {
                // Use Plex photo transcode endpoint to get a resized image
                var w = width ?? height ?? 600;
                var h = height ?? width ?? 600;
                var encodedUrl = Uri.EscapeDataString($"{GetBaseUrl()}{thumbPath}");
                url = $"{GetBaseUrl()}/photo/:/transcode?width={w}&height={h}&minSize=1&upscale=1&url={encodedUrl}";
            }
            else
            {
                url = $"{GetBaseUrl()}{thumbPath}";
            }

            var bytes = await _untrustedClient.Value.Request(url)
                .WithHeader("X-Plex-Token", Token)
                .GetBytesAsync();

            var base64 = Convert.ToBase64String(bytes);
            return $"data:image/jpeg;base64,{base64}";
        }
        catch (Exception ex)
        {
            Console.WriteLine($"GetImageAsBase64Async error: {ex.Message}");
            return null;
        }
    }

    /// <summary>
    /// Get image as raw bytes (for saving to file)
    /// </summary>
    public async Task<byte[]?> GetImageAsBytesAsync(string thumbPath)
    {
        try
        {
            if (string.IsNullOrEmpty(thumbPath)) return null;

            var url = $"{GetBaseUrl()}{thumbPath}";
            var bytes = await _untrustedClient.Value.Request(url)
                .WithHeader("X-Plex-Token", Token)
                .GetBytesAsync();

            return bytes;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"GetImageAsBytesAsync error: {ex.Message}");
            return null;
        }
    }

    /// <summary>
    /// Get audio track as base64 data URL (bypasses certificate issues in WebView)
    /// </summary>
    public async Task<string?> GetTrackAsBase64Async(Metadata track)
    {
        try
        {
            var partKey = track.Media?.FirstOrDefault()?.Part?.FirstOrDefault()?.Key;
            if (string.IsNullOrEmpty(partKey)) return null;

            var url = $"{GetBaseUrl()}{partKey}";
            var bytes = await _untrustedClient.Value.Request(url)
                .WithHeader("X-Plex-Token", Token)
                .WithTimeout(60) // Longer timeout for audio files
                .GetBytesAsync();

            var base64 = Convert.ToBase64String(bytes);
            var container = track.Media?.FirstOrDefault()?.Container ?? "mp3";
            var mimeType = container switch
            {
                "mp3" => "audio/mpeg",
                "m4a" => "audio/mp4",
                "m4b" => "audio/mp4",
                "flac" => "audio/flac",
                "ogg" => "audio/ogg",
                _ => "audio/mpeg"
            };
            return $"data:{mimeType};base64,{base64}";
        }
        catch (Exception ex)
        {
            Console.WriteLine($"GetTrackAsBase64Async error: {ex.Message}");
            return null;
        }
    }

    /// <summary>
    /// Update book genres
    /// </summary>
    public async Task<bool> UpdateBookGenresAsync(string ratingKey, List<string> genres)
    {
        try
        {
            var url = $"{GetBaseUrl()}/library/metadata/{ratingKey}?type=9";

            // Clear existing genres and add new ones
            // Plex uses genre%5B%5D.tag.tag for array notation
            foreach (var genre in genres)
            {
                url += $"&genre%5B%5D.tag.tag={Uri.EscapeDataString(genre)}";
            }

            var response = await CreateRequest(url).PutAsync();
            return response.StatusCode == 200;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Update book narrators (style tags)
    /// </summary>
    public async Task<bool> UpdateBookNarratorsAsync(string ratingKey, List<string> narrators)
    {
        try
        {
            var url = $"{GetBaseUrl()}/library/metadata/{ratingKey}?type=9";

            foreach (var narrator in narrators)
            {
                url += $"&style%5B%5D.tag.tag={Uri.EscapeDataString(narrator)}";
            }

            var response = await CreateRequest(url).PutAsync();
            return response.StatusCode == 200;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Update book summary/description
    /// </summary>
    public async Task<bool> UpdateBookSummaryAsync(string ratingKey, string summary)
    {
        try
        {
            var url = $"{GetBaseUrl()}/library/metadata/{ratingKey}?type=9";
            url += $"&summary.value={Uri.EscapeDataString(TextCleanupService.CleanDescription(summary))}";

            var response = await CreateRequest(url).PutAsync();
            return response.StatusCode == 200;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Update book publisher (studio)
    /// </summary>
    public async Task<bool> UpdateBookPublisherAsync(string ratingKey, string publisher)
    {
        try
        {
            var url = $"{GetBaseUrl()}/library/metadata/{ratingKey}?type=9";
            url += $"&studio.value={Uri.EscapeDataString(publisher)}";

            var response = await CreateRequest(url).PutAsync();
            return response.StatusCode == 200;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Update multiple metadata fields at once
    /// </summary>
    public async Task<bool> UpdateBookMetadataAsync(
        string ratingKey,
        List<string>? newGenres = null,
        List<string>? existingGenres = null,
        List<string>? narrators = null,
        string? summary = null,
        string? publisher = null,
        string? title = null,
        List<string>? collections = null,
        int? originalYear = null,
        List<string>? authors = null,
        string? releaseDate = null)
    {
        try
        {
            var url = $"{GetBaseUrl()}/library/metadata/{ratingKey}?type=9";

            // Combine existing and new genres - we must send ALL genres to Plex
            var allGenres = new List<string>();
            if (existingGenres != null)
                allGenres.AddRange(existingGenres.Where(g => !string.IsNullOrWhiteSpace(g)));
            if (newGenres != null)
                allGenres.AddRange(newGenres.Where(g => !string.IsNullOrWhiteSpace(g)));

            if (allGenres.Count > 0)
            {
                foreach (var genre in allGenres.Distinct())
                {
                    url += $"&genre%5B%5D.tag.tag={Uri.EscapeDataString(genre)}";
                }
                url += "&genre.locked=1";
            }

            if (narrators != null && narrators.Count > 0)
            {
                foreach (var narrator in narrators)
                {
                    url += $"&style%5B%5D.tag.tag={Uri.EscapeDataString(narrator)}";
                }
                url += "&style.locked=1";
            }

            if (authors != null && authors.Count > 0)
            {
                foreach (var author in authors)
                {
                    url += $"&writer%5B%5D.tag.tag={Uri.EscapeDataString(author)}";
                }
                url += "&writer.locked=1";
            }

            if (!string.IsNullOrEmpty(summary))
            {
                url += $"&summary.value={Uri.EscapeDataString(TextCleanupService.CleanDescription(summary))}&summary.locked=1";
            }

            if (!string.IsNullOrEmpty(publisher))
            {
                url += $"&studio.value={Uri.EscapeDataString(publisher)}&studio.locked=1";
            }

            if (!string.IsNullOrEmpty(title))
            {
                url += $"&title.value={Uri.EscapeDataString(title)}&title.locked=1";
            }

            if (collections != null && collections.Count > 0)
            {
                foreach (var collection in collections)
                {
                    url += $"&collection%5B%5D.tag.tag={Uri.EscapeDataString(collection)}";
                }
                url += "&collection.locked=1";
            }

            if (originalYear != null)
            {
                // Plex has two year fields: "year" (displayed) and "originallyAvailableAt" (in edit dialog)
                // Set both to keep them in sync.
                // year MUST use .value and .locked like every other field here. It used to be sent
                // as a bare "&year=..." parameter: Plex accepted the value, but an unlocked field is
                // wiped by the next "Refresh metadata" while the locked originallyAvailableAt
                // survives. The book then lost its displayed year and sorted to the wrong end of
                // every list.
                // originallyAvailableAt is what an author's books sort by: releaseDate when it lies
                // in the year, else 1 January - see ReleaseDates.
                url += $"&year.value={originalYear}&year.locked=1" +
                       $"&originallyAvailableAt.value={ReleaseDates.For(originalYear.Value, editionDate: releaseDate)}&originallyAvailableAt.locked=1";
            }

            Log($"=== UpdateBookMetadataAsync ===");
            Log($"RatingKey: {ratingKey}");
            Log($"URL: {url}");

            var response = await CreateRequest(url).PutAsync();
            Log($"Response status: {response.StatusCode}");

            if (response.StatusCode != 200)
            {
                var body = await response.GetStringAsync();
                Log($"Response body: {body}");
            }

            return response.StatusCode == 200;
        }
        catch (Exception ex)
        {
            Log($"UpdateBookMetadataAsync ERROR: {ex.Message}");
            return false;
        }
    }

    /// <summary>
    /// Take a genre off a book. Plex takes a tag away only when told to with "tag.tag-" on the
    /// section's edit endpoint ; one request
    /// per genre, since Plex splits that value at commas. The genre field stays locked, so a later
    /// scan of the files' tags does not bring it back.
    /// </summary>
    public async Task<bool> RemoveBookGenreAsync(string sectionKey, string ratingKey, string genre)
    {
        try
        {
            var url = $"{GetBaseUrl()}/library/sections/{sectionKey}/all?type=9&id={ratingKey}" +
                      $"&genre%5B%5D.tag.tag-={Uri.EscapeDataString(genre)}&genre.locked=1";
            Log($"RemoveBookGenreAsync: {ratingKey} '{genre}'");

            var response = await CreateRequest(url).PutAsync();
            if (response.StatusCode != 200)
                Log($"RemoveBookGenreAsync: status {response.StatusCode}");
            return response.StatusCode == 200;
        }
        catch (Exception ex)
        {
            Log($"RemoveBookGenreAsync ERROR: {ex.Message}");
            return false;
        }
    }

    /// <summary>
    /// Set a book's "added" date. After a single-track split Plex creates a NEW album with today's
    /// date, so the book surfaces as recently added. Writing the saved value back keeps its place in
    /// the library's history.
    ///
    /// This MUST go through the section's /all endpoint - the one Plex Web uses for edits - with the
    /// value as epoch seconds. The per-item /library/metadata/{id} endpoint returns 200 and silently
    /// ignores addedAt in every format; the section endpoint applies it.
    /// </summary>
    public async Task<bool> UpdateBookAddedAtAsync(string libraryKey, string ratingKey, int addedAtUnixSeconds)
    {
        try
        {
            var url = $"{GetBaseUrl()}/library/sections/{libraryKey}/all?type=9&id={ratingKey}"
                      + $"&addedAt.value={addedAtUnixSeconds}&addedAt.locked=1";
            Log($"=== UpdateBookAddedAtAsync === {ratingKey} -> {addedAtUnixSeconds}");
            var response = await CreateRequest(url).PutAsync();
            if (response.StatusCode != 200)
            {
                Log($"Response status: {response.StatusCode} body: {await response.GetStringAsync()}");
            }
            return response.StatusCode == 200;
        }
        catch (Exception ex)
        {
            Log($"UpdateBookAddedAtAsync ERROR: {ex.Message}");
            return false;
        }
    }

    /// <summary>
    /// Lock all metadata fields on a book without changing values.
    /// Prevents Plex from overwriting manually-set metadata on refresh.
    /// </summary>
    public async Task<bool> LockAllFieldsAsync(string ratingKey)
    {
        try
        {
            var url = $"{GetBaseUrl()}/library/metadata/{ratingKey}?type=9" +
                "&title.locked=1" +
                "&summary.locked=1" +
                "&genre.locked=1" +
                "&collection.locked=1" +
                "&writer.locked=1" +
                "&style.locked=1" +
                "&studio.locked=1" +
                "&originallyAvailableAt.locked=1";

            var response = await CreateRequest(url).PutAsync();
            return response.StatusCode == 200;
        }
        catch (Exception ex)
        {
            Log($"LockAllFieldsAsync ERROR for {ratingKey}: {ex.Message}");
            return false;
        }
    }

    /// <summary>
    /// Lock all metadata fields on every book in a library.
    /// </summary>
    public async Task<(int success, int failed)> LockAllFieldsInLibraryAsync(
        string libraryKey, IProgress<(int current, int total)>? progress = null)
    {
        var books = await GetBooksAsync(libraryKey);
        int success = 0, failed = 0;

        for (int i = 0; i < books.Count; i++)
        {
            if (await LockAllFieldsAsync(books[i].RatingKey))
                success++;
            else
                failed++;

            progress?.Report((i + 1, books.Count));
        }

        return (success, failed);
    }

    /// <summary>
    /// Update summary/biography on an author (type=8) and lock the field
    /// </summary>
    public async Task<bool> UpdateAuthorSummaryAsync(string ratingKey, string summary)
    {
        try
        {
            var url = $"{GetBaseUrl()}/library/metadata/{ratingKey}?type=8" +
                $"&summary.value={Uri.EscapeDataString(summary)}&summary.locked=1";

            Log($"UpdateAuthorSummaryAsync: {ratingKey}");
            var response = await CreateRequest(url).PutAsync();
            return response.StatusCode == 200;
        }
        catch (Exception ex)
        {
            Log($"UpdateAuthorSummaryAsync ERROR: {ex.Message}");
            return false;
        }
    }


    /// <summary>
    /// Update the poster/cover image for a book using an external URL
    /// </summary>
    public async Task<bool> UpdatePosterFromUrlAsync(string ratingKey, string imageUrl)
    {
        try
        {
            // Plex API: POST /library/metadata/{ratingKey}/posters?url={imageUrl}
            var url = $"{GetBaseUrl()}/library/metadata/{ratingKey}/posters?url={Uri.EscapeDataString(imageUrl)}";
            Log($"UpdatePosterFromUrlAsync: {url}");

            var response = await CreateRequest(url).PostAsync();
            Log($"UpdatePosterFromUrlAsync response: {response.StatusCode}");

            return response.StatusCode == 200;
        }
        catch (Exception ex)
        {
            Log($"UpdatePosterFromUrlAsync ERROR: {ex.Message}");
            return false;
        }
    }


    /// <summary>
    /// Get statistics about books missing authors (artist/parentTitle) in a library
    /// In Plex audiobooks, the author is stored as the artist (parentTitle field)
    /// </summary>
    public async Task<(int total, int missingAuthors, List<Metadata> booksWithoutAuthors)> GetBooksWithoutAuthorsAsync(string libraryKey)
    {
        try
        {
            // Get all books with full metadata
            var url = $"{GetBaseUrl()}/library/sections/{libraryKey}/all?type=9";
            var result = await CreateRequest(url).GetJsonAsync<PlexContainer>();
            var allBooks = result?.MediaContainer?.Metadata?.ToList() ?? new List<Metadata>();

            // Filter books without authors (parentTitle is the artist/author in Plex audiobooks)
            var booksWithoutAuthors = allBooks
                .Where(b => string.IsNullOrWhiteSpace(b.ParentTitle))
                .ToList();

            return (allBooks.Count, booksWithoutAuthors.Count, booksWithoutAuthors);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"GetBooksWithoutAuthorsAsync error: {ex.Message}");
            return (0, 0, new List<Metadata>());
        }
    }

    public async Task<List<Metadata>> GetBooksWithoutGenresAsync(string libraryKey)
    {
        try
        {
            var url = $"{GetBaseUrl()}/library/sections/{libraryKey}/all?type=9";
            var result = await CreateRequest(url).GetJsonAsync<PlexContainer>();
            var allBooks = result?.MediaContainer?.Metadata?.ToList() ?? new List<Metadata>();

            return allBooks
                .Where(b => b.Genre == null || b.Genre.Length == 0)
                .ToList();
        }
        catch (Exception ex)
        {
            Console.WriteLine($"GetBooksWithoutGenresAsync error: {ex.Message}");
            return new List<Metadata>();
        }
    }

    /// <summary>
    /// Books with no description. Plex calls the field "summary"; the section listing already
    /// returns it, so this needs no per-book request.
    /// </summary>
    public async Task<List<Metadata>> GetBooksWithoutSummaryAsync(string libraryKey)
    {
        try
        {
            var url = $"{GetBaseUrl()}/library/sections/{libraryKey}/all?type=9";
            var result = await CreateRequest(url).GetJsonAsync<PlexContainer>();
            var allBooks = result?.MediaContainer?.Metadata?.ToList() ?? new List<Metadata>();

            return allBooks
                .Where(b => string.IsNullOrWhiteSpace(b.Summary))
                .ToList();
        }
        catch (Exception ex)
        {
            Console.WriteLine($"GetBooksWithoutSummaryAsync error: {ex.Message}");
            return new List<Metadata>();
        }
    }

    #region Library Scanning

    /// <summary>
    /// Force refresh metadata for a specific item (book/album)
    /// This re-reads metadata from the files
    /// </summary>
    public async Task<bool> RefreshMetadataAsync(string ratingKey, bool force = true)
    {
        try
        {
            Console.WriteLine($"RefreshMetadataAsync: Refreshing metadata for item {ratingKey} (force={force})");

            var forceParam = force ? "&force=1" : "";
            var url = $"{GetBaseUrl()}/library/metadata/{ratingKey}/refresh?X-Plex-Token={Token}{forceParam}";
            var response = await CreateRequest(url).PutAsync();

            Console.WriteLine($"RefreshMetadataAsync: Response status {response.StatusCode}");
            return response.StatusCode == 200;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"RefreshMetadataAsync error: {ex.Message}");
            return false;
        }
    }

    /// <summary>
    /// Analyze media files for a specific item (re-reads file metadata like track info)
    /// </summary>
    public async Task<bool> AnalyzeMediaAsync(string ratingKey)
    {
        try
        {
            Console.WriteLine($"AnalyzeMediaAsync: Analyzing media for item {ratingKey}");

            var url = $"{GetBaseUrl()}/library/metadata/{ratingKey}/analyze?X-Plex-Token={Token}";
            var response = await CreateRequest(url).PutAsync();

            Console.WriteLine($"AnalyzeMediaAsync: Response status {response.StatusCode}");
            return response.StatusCode == 200;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"AnalyzeMediaAsync error: {ex.Message}");
            return false;
        }
    }

    /// <summary>
    /// Trigger a partial library scan for a specific folder path
    /// </summary>
    public async Task<(bool success, string url)> RefreshLibraryPathAsync(string libraryKey, string folderPath)
    {
        string url = "";
        try
        {
            // Normalize to NFC (composed form) - macOS uses NFD (decomposed) but Plex expects NFC
            var normalizedPath = folderPath.Normalize(System.Text.NormalizationForm.FormC);

            // Use percent encoding that preserves forward slashes
            // Encode each path segment separately
            var segments = normalizedPath.Split('/');
            var encodedSegments = segments.Select(s => Uri.EscapeDataString(s));
            var encodedPath = string.Join("/", encodedSegments);

            url = $"{GetBaseUrl()}/library/sections/{libraryKey}/refresh?path={encodedPath}";

            Log($"=== RefreshLibraryPathAsync ===");
            Log($"Library key: {libraryKey}");
            Log($"Folder path: {folderPath}");
            Log($"Encoded path: {encodedPath}");
            Log($"Full URL: {url}");

            var response = await CreateRequest(url).GetAsync();
            Log($"Response status: {response.StatusCode}");
            return (response.StatusCode == 200, url);
        }
        catch (Exception ex)
        {
            Log($"RefreshLibraryPathAsync ERROR: {ex.Message}");
            return (false, url);
        }
    }

    /// <summary>
    /// Get the library scan queue size to check if scan is complete
    /// Returns 0 when scan is complete
    /// </summary>
    public async Task<int> GetLibraryScanQueueSizeAsync(string libraryKey)
    {
        try
        {
            var url = $"{GetBaseUrl()}/library/sections/{libraryKey}/timeline";
            var result = await CreateRequest(url).GetJsonAsync<dynamic>();

            // The timeline response contains updateQueueSize
            var queueSize = result?.MediaContainer?.updateQueueSize;
            return queueSize != null ? (int)queueSize : 0;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"GetLibraryScanQueueSizeAsync error: {ex.Message}");
            return 0; // Assume complete if we can't check
        }
    }

    /// <summary>
    /// Get recently added books (albums) from a library
    /// </summary>
    public async Task<List<Metadata>> GetRecentlyAddedBooksAsync(string libraryKey, int limit = 10)
    {
        try
        {
            var url = $"{GetBaseUrl()}/library/sections/{libraryKey}/recentlyAdded?type=9&X-Plex-Container-Size={limit}";
            var result = await CreateRequest(url).GetJsonAsync<PlexContainer>();
            return result?.MediaContainer?.Metadata?.ToList() ?? new List<Metadata>();
        }
        catch (Exception ex)
        {
            Console.WriteLine($"GetRecentlyAddedBooksAsync error: {ex.Message}");
            return new List<Metadata>();
        }
    }

    /// <summary>
    /// Search for books (albums) by title in a library
    /// </summary>
    public async Task<List<Metadata>> SearchBooksAsync(string libraryKey, string title)
    {
        try
        {
            var encodedTitle = Uri.EscapeDataString(title);
            var url = $"{GetBaseUrl()}/library/sections/{libraryKey}/search?type=9&query={encodedTitle}";
            var result = await CreateRequest(url).GetJsonAsync<PlexContainer>();
            return result?.MediaContainer?.Metadata?.ToList() ?? new List<Metadata>();
        }
        catch (Exception ex)
        {
            Console.WriteLine($"SearchBooksAsync error: {ex.Message}");
            return new List<Metadata>();
        }
    }

    /// <summary>
    /// Delete a book (album) from the Plex library by its rating key
    /// </summary>
    public async Task<bool> DeleteBookFromPlexAsync(string ratingKey)
    {
        try
        {
            var url = $"{GetBaseUrl()}/library/metadata/{ratingKey}";
            Log($"DeleteBookFromPlexAsync: DELETE {url}");
            var response = await CreateRequest(url).DeleteAsync();
            Log($"DeleteBookFromPlexAsync: Response {response.StatusCode}");
            return response.StatusCode == 200;
        }
        catch (Exception ex)
        {
            Log($"DeleteBookFromPlexAsync error: {ex.Message}");
            return false;
        }
    }

    #endregion
}
