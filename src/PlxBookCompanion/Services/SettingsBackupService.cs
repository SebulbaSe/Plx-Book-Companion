using System.Text.Json;
using PlxBookCompanion.Models;

namespace PlxBookCompanion.Services;

/// <summary>
/// Writes the whole settings object out as one file and reads it back.
///
/// Why this exists: the settings live in a JSON file inside the app's own storage, so they die with
/// the app. An uninstall — whoever or whatever performs it — costs a full re-entry of server
/// addresses, API keys and passwords. A backup file the user keeps turns that into two taps.
///
/// The file holds the keys and passwords in clear text, because a backup that leaves them out would
/// not spare anyone the retyping. It belongs wherever the user keeps other secrets.
/// </summary>
public class SettingsBackupService(SettingsService settingsService, LogService logger)
{
    /// <summary>
    /// The backup's own extension, so the file can be tapped open and land straight in the app.
    /// A plain .json would be claimed by every text editor on the device and by nothing that could
    /// actually restore it.
    /// </summary>
    public const string Extension = ".plxbookcompanion";

    /// <summary>Uniform Type Identifier for the same thing on Apple platforms.</summary>
    public const string UniformTypeIdentifier = "se.fabriken.plxbookcompanion.settings";

    public static string FileName(DateTime now) => $"plxbookcompanion-settings-{now:yyyy-MM-dd}{Extension}";

    private static readonly JsonSerializerOptions WriteOptions = new() { WriteIndented = true };

    /// <summary>
    /// Writes the current settings to a file and hands it to the system share sheet, which is the
    /// one save-as that exists on all four platforms.
    /// </summary>
    public async Task<(bool Success, string Message)> ExportAsync()
    {
        try
        {
            var json = JsonSerializer.Serialize(settingsService.Settings, WriteOptions);

            // The cache directory is writable everywhere and the share sheet copies the file out of
            // it, so nothing is left lying around that matters.
            var path = Path.Combine(FileSystem.CacheDirectory, FileName(DateTime.Now));
            await File.WriteAllTextAsync(path, json);

            await Share.Default.RequestAsync(new ShareFileRequest
            {
                Title = "PlxBookCompanion settings",
                File = new ShareFile(path)
            });

            logger.Info("Settings", $"Exported settings ({json.Length} characters)");
            return (true, "Settings exported. Keep the file somewhere safe — it contains your keys and passwords.");
        }
        catch (Exception ex)
        {
            logger.Info("Settings", $"Export failed: {ex.Message}");
            return (false, $"Could not export the settings: {ex.Message}");
        }
    }

    /// <summary>
    /// Puts the settings on the clipboard as text. For pasting into a
    /// password manager or a note.
    /// </summary>
    public async Task<(bool Success, string Message)> CopyToClipboardAsync()
    {
        try
        {
            var json = JsonSerializer.Serialize(settingsService.Settings, WriteOptions);
            await Clipboard.Default.SetTextAsync(json);
            logger.Info("Settings", "Copied settings to the clipboard");
            return (true, "Settings copied. Paste them into a secure note — they include your keys and passwords.");
        }
        catch (Exception ex)
        {
            logger.Info("Settings", $"Copy failed: {ex.Message}");
            return (false, $"Could not copy the settings: {ex.Message}");
        }
    }

    /// <summary>Restores from whatever text is on the clipboard, the other half of the note round trip.</summary>
    public async Task<(bool Success, string Message)> PasteFromClipboardAsync()
    {
        try
        {
            var text = await Clipboard.Default.GetTextAsync();
            if (string.IsNullOrWhiteSpace(text))
                return (false, "The clipboard is empty.");

            return Apply(text, "the clipboard");
        }
        catch (JsonException)
        {
            return (false, "The clipboard does not contain PlxBookCompanion settings.");
        }
        catch (Exception ex)
        {
            logger.Info("Settings", $"Paste failed: {ex.Message}");
            return (false, $"Could not read the clipboard: {ex.Message}");
        }
    }

    /// <summary>
    /// Replaces every setting with the contents of a previously exported file. All or nothing: a
    /// half-applied import would be worse than none, since the user could not tell which half.
    /// </summary>
    public async Task<(bool Success, string Message)> ImportAsync()
    {
        try
        {
            var options = new PickOptions
            {
                PickerTitle = "Choose a PlxBookCompanion settings file",
                FileTypes = new FilePickerFileType(new Dictionary<DevicePlatform, IEnumerable<string>>
                {
                    { DevicePlatform.iOS, new[] { UniformTypeIdentifier, "public.json", "public.text" } },
                    { DevicePlatform.macOS, new[] { "plxbookcompanion", "json", "txt" } },
                    { DevicePlatform.MacCatalyst, new[] { UniformTypeIdentifier, "public.json", "public.text" } },
                    { DevicePlatform.WinUI, new[] { Extension, ".json" } }
                })
            };

            var picked = await FilePicker.Default.PickAsync(options);
            if (picked == null)
                return (false, "");   // cancelled — say nothing

            await using var stream = await picked.OpenReadAsync();
            using var reader = new StreamReader(stream);
            var json = await reader.ReadToEndAsync();

            return Apply(json, picked.FileName);
        }
        catch (JsonException ex)
        {
            return (false, $"That file is not a valid settings file: {ex.Message}");
        }
        catch (Exception ex)
        {
            logger.Info("Settings", $"Import failed: {ex.Message}");
            return (false, $"Could not import the settings: {ex.Message}");
        }
    }

    /// <summary>
    /// Restores from the contents of a backup, whoever handed it over: the file picker, or the
    /// platform opening a tapped .plxbookcompanion file.
    /// </summary>
    public (bool Success, string Message) Apply(string json, string sourceName)
    {
        var imported = JsonSerializer.Deserialize<AppSettings>(json);
        if (imported == null)
            return (false, "That file does not contain any settings.");

        settingsService.UpdateSettings(imported);

        // A failed write used to pass silently, so confirm the file really landed before telling
        // the user their settings are back.
        if (!settingsService.LastSaveSucceeded)
            return (false, $"The settings were read but could not be stored: {settingsService.LastSaveError}");

        logger.Info("Settings", $"Imported settings from {sourceName}");
        Imported?.Invoke();
        return (true, $"Settings imported from {sourceName}.");
    }

    /// <summary>Raised after a successful import so an open settings page can redraw itself.</summary>
    public event Action? Imported;

    /// <summary>
    /// Entry point for a .plxbookcompanion file the operating system opened with this app. May be
    /// called off the UI thread, so the alert is marshalled back.
    /// </summary>
    public async Task HandleOpenedFileAsync(Stream stream, string sourceName)
    {
        string title, message;
        try
        {
            using var reader = new StreamReader(stream);
            var json = await reader.ReadToEndAsync();
            var (ok, text) = Apply(json, sourceName);
            title = ok ? "Settings restored" : "Could not restore the settings";
            message = text;
        }
        catch (Exception ex)
        {
            logger.Info("Settings", $"Opening {sourceName} failed: {ex.Message}");
            title = "Could not restore the settings";
            message = ex.Message;
        }

        var page = Application.Current?.Windows.FirstOrDefault()?.Page;
        if (page != null)
            await MainThread.InvokeOnMainThreadAsync(() => page.DisplayAlertAsync(title, message, "OK"));
    }
}
