using System.Net;

namespace PlxBookCompanion.Services;

/// <summary>
/// Local HTTP server for streaming audio to Blazor WebView.
/// Supports both local files and proxying from Plex server.
/// </summary>
public class LocalAudioServerService : IDisposable
{
    private HttpListener? _listener;
    private CancellationTokenSource? _cts;
    private Task? _serverTask;
    private readonly object _lock = new();

    // Current audio source (either local file or Plex URL)
    private string? _currentLocalPath;
    private PlexAudioSource? _currentPlexSource;

    // HTTP client for Plex proxy (allows self-signed certs)
    private static readonly Lazy<HttpClient> _httpClient = new(() =>
    {
        var handler = new HttpClientHandler
        {
            ServerCertificateCustomValidationCallback = (_, _, _, _) => true
        };
        return new HttpClient(handler) { Timeout = TimeSpan.FromMinutes(10) };
    });

    public int Port { get; private set; }
    public bool IsRunning => _listener?.IsListening ?? false;

    public void Start()
    {
        if (_listener != null) return;

        Port = FindAvailablePort();

        _listener = new HttpListener();
        _listener.Prefixes.Add($"http://localhost:{Port}/");
        _listener.Start();

        _cts = new CancellationTokenSource();
        _serverTask = Task.Run(() => HandleRequests(_cts.Token));

        Console.WriteLine($"[AudioServer] Started on port {Port}");
    }

    public void Stop()
    {
        _cts?.Cancel();
        _listener?.Stop();
        _listener?.Close();
        _listener = null;
        _cts = null;
        Console.WriteLine("[AudioServer] Stopped");
    }

    /// <summary>
    /// Get stream URL for a local file
    /// </summary>
    public string GetStreamUrl(string filePath)
    {
        lock (_lock)
        {
            _currentLocalPath = filePath;
            _currentPlexSource = null;
        }

        EnsureRunning();
        return $"http://localhost:{Port}/audio?type=local";
    }

    /// <summary>
    /// Get stream URL for a Plex track (proxied through local server)
    /// </summary>
    public string GetPlexStreamUrl(string plexBaseUrl, string partKey, string token, string container)
    {
        lock (_lock)
        {
            _currentLocalPath = null;
            _currentPlexSource = new PlexAudioSource
            {
                Url = $"{plexBaseUrl}{partKey}",
                Token = token,
                Container = container
            };
        }

        EnsureRunning();
        Console.WriteLine($"[AudioServer] Plex stream ready: {_currentPlexSource.Url}");
        return $"http://localhost:{Port}/audio?type=plex";
    }

    private void EnsureRunning()
    {
        if (!IsRunning) Start();
    }

    private async Task HandleRequests(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && _listener?.IsListening == true)
        {
            try
            {
                var context = await _listener.GetContextAsync().WaitAsync(ct);
                _ = Task.Run(() => ProcessRequestAsync(context, ct), ct);
            }
            catch (OperationCanceledException) { break; }
            catch (HttpListenerException) { break; }
            catch (Exception ex)
            {
                Console.WriteLine($"[AudioServer] Error: {ex.Message}");
            }
        }
    }

    private async Task ProcessRequestAsync(HttpListenerContext context, CancellationToken ct)
    {
        try
        {
            var type = context.Request.QueryString["type"];

            if (type == "plex")
            {
                await ProcessPlexRequestAsync(context, ct);
            }
            else
            {
                ProcessLocalRequest(context);
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[AudioServer] ProcessRequest error: {ex.Message}");
            try { context.Response.Close(); } catch { }
        }
    }

    private void ProcessLocalRequest(HttpListenerContext context)
    {
        var response = context.Response;

        string? filePath;
        lock (_lock) { filePath = _currentLocalPath; }

        if (string.IsNullOrEmpty(filePath) || !File.Exists(filePath))
        {
            response.StatusCode = 404;
            response.Close();
            return;
        }

        var fileInfo = new FileInfo(filePath);
        var fileLength = fileInfo.Length;
        var contentType = GetContentType(Path.GetExtension(filePath));

        // Handle range requests
        var (start, end, isRange) = ParseRangeHeader(context.Request.Headers["Range"], fileLength);
        var length = end - start + 1;

        if (isRange)
        {
            response.StatusCode = 206;
            response.Headers.Add("Content-Range", $"bytes {start}-{end}/{fileLength}");
        }
        else
        {
            response.StatusCode = 200;
        }

        response.ContentType = contentType;
        response.ContentLength64 = length;
        response.Headers.Add("Accept-Ranges", "bytes");
        response.Headers.Add("Access-Control-Allow-Origin", "*");

        // Windows refuses to rename or delete a file that is open, unless the reader allows it.
        using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        fs.Seek(start, SeekOrigin.Begin);
        StreamToResponse(fs, response.OutputStream, length);
        response.Close();
    }

    private async Task ProcessPlexRequestAsync(HttpListenerContext context, CancellationToken ct)
    {
        var response = context.Response;

        PlexAudioSource? source;
        lock (_lock) { source = _currentPlexSource; }

        if (source == null)
        {
            response.StatusCode = 404;
            response.Close();
            return;
        }

        try
        {
            // Create request to Plex
            var request = new HttpRequestMessage(HttpMethod.Get, source.Url);
            request.Headers.Add(source.HeaderName, source.Token);

            // Forward range header if present
            var rangeHeader = context.Request.Headers["Range"];
            if (!string.IsNullOrEmpty(rangeHeader))
            {
                request.Headers.TryAddWithoutValidation("Range", rangeHeader);
            }

            var plexResponse = await _httpClient.Value.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);

            // Copy status and headers
            response.StatusCode = (int)plexResponse.StatusCode;
            response.ContentType = GetContentType(source.Container);

            if (plexResponse.Content.Headers.ContentLength.HasValue)
            {
                response.ContentLength64 = plexResponse.Content.Headers.ContentLength.Value;
            }

            if (plexResponse.Content.Headers.ContentRange != null)
            {
                response.Headers.Add("Content-Range", plexResponse.Content.Headers.ContentRange.ToString());
            }

            response.Headers.Add("Accept-Ranges", "bytes");
            response.Headers.Add("Access-Control-Allow-Origin", "*");

            // Stream the content
            await using var plexStream = await plexResponse.Content.ReadAsStreamAsync(ct);
            await plexStream.CopyToAsync(response.OutputStream, ct);

            response.Close();
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[AudioServer] Plex proxy error: {ex.Message}");
            response.StatusCode = 502;
            response.Close();
        }
    }

    private static (long start, long end, bool isRange) ParseRangeHeader(string? rangeHeader, long fileLength)
    {
        long start = 0;
        long end = fileLength - 1;

        if (string.IsNullOrEmpty(rangeHeader) || !rangeHeader.StartsWith("bytes="))
            return (start, end, false);

        var range = rangeHeader[6..].Split('-');
        if (long.TryParse(range[0], out var rangeStart))
            start = rangeStart;
        if (range.Length > 1 && long.TryParse(range[1], out var rangeEnd))
            end = rangeEnd;

        return (start, end, true);
    }

    private static void StreamToResponse(Stream source, Stream destination, long length)
    {
        var buffer = new byte[64 * 1024];
        var remaining = length;

        while (remaining > 0)
        {
            var toRead = (int)Math.Min(buffer.Length, remaining);
            var read = source.Read(buffer, 0, toRead);
            if (read == 0) break;

            destination.Write(buffer, 0, read);
            remaining -= read;
        }
    }

    private static string GetContentType(string extOrContainer)
    {
        var ext = extOrContainer.TrimStart('.').ToLowerInvariant();
        return ext switch
        {
            "mp3" => "audio/mpeg",
            "m4a" or "m4b" => "audio/mp4",
            "ogg" => "audio/ogg",
            "wav" => "audio/wav",
            "flac" => "audio/flac",
            _ => "audio/mpeg"
        };
    }

    private static int FindAvailablePort()
    {
        var listener = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    public void Dispose() => Stop();

    /// <summary>
    /// A Plex part the player proxies instead of reading a local file.
    /// </summary>
    private class PlexAudioSource
    {
        public required string Url { get; init; }
        public required string Token { get; init; }
        public required string Container { get; init; }
        public string HeaderName { get; init; } = "X-Plex-Token";
    }
}
