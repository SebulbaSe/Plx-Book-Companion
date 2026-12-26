using System.Text.Json;
using PlxBookCompanion.Helpers;

namespace PlxBookCompanion.Services;

/// <summary>
/// Moved books whose Plex metadata is not written yet (see <see cref="MoveFollowUp"/>), kept in the app
/// data folder so that a move interrupted while it waits for Plex is finished next time.
/// </summary>
public class MoveFollowUpStore(SettingsService settings, AudiobookFileService files)
{
    private const string MoveFollowUpsFile = "move-followups.json";
    private const long MaxBytes = 32L * 1024 * 1024;

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private readonly SemaphoreSlim _writeGate = new(1, 1);

    private string DataFolder => settings.Settings.AppDataFolder;

    public async Task<List<MoveFollowUp>> ReadMoveFollowUpsAsync(CancellationToken cancellationToken = default)
        => await ReadAsync<List<MoveFollowUp>>(MoveFollowUpsFile, cancellationToken) ?? new();

    /// <summary>Adds the note for a moved book, replacing an earlier one for the same folder.</summary>
    public async Task AddMoveFollowUpAsync(MoveFollowUp followUp, CancellationToken cancellationToken = default)
    {
        await _writeGate.WaitAsync(cancellationToken);
        try
        {
            var list = await ReadAsync<List<MoveFollowUp>>(MoveFollowUpsFile, cancellationToken) ?? new();
            list.RemoveAll(f => MoveFollowUps.SameFolder(f.Folder, followUp.Folder));
            list.Add(followUp);
            await WriteAsync(MoveFollowUpsFile, list, cancellationToken);
        }
        finally { _writeGate.Release(); }
    }

    /// <summary>Drops the notes for these folders - their metadata is written, or never will be.</summary>
    public async Task RemoveMoveFollowUpsAsync(IReadOnlyCollection<string> folders, CancellationToken cancellationToken = default)
    {
        await _writeGate.WaitAsync(cancellationToken);
        try
        {
            var list = await ReadAsync<List<MoveFollowUp>>(MoveFollowUpsFile, cancellationToken);
            if (list is null) return;
            if (list.RemoveAll(f => folders.Any(done => MoveFollowUps.SameFolder(f.Folder, done))) > 0)
                await WriteAsync(MoveFollowUpsFile, list, cancellationToken);
        }
        finally { _writeGate.Release(); }
    }

    /// <summary>
    /// Null only when the file does not exist. A file that is there but cannot be read throws: an
    /// "empty" answer would have the next write replace the whole history with one record.
    /// </summary>
    private async Task<T?> ReadAsync<T>(string name, CancellationToken cancellationToken) where T : class
    {
        var path = Path.Combine(DataFolder, name);
        // Listed first, so a file not written yet is a plain "none" rather than a read error.
        var entries = await files.ListAsync(DataFolder, cancellationToken)
            ?? throw new IOException($"{DataFolder} could not be read");
        if (!entries.Any(e => !e.IsDirectory && string.Equals(e.Name, name, StringComparison.OrdinalIgnoreCase))) return null;
        var bytes = await files.ReadFileBytesAsync(path, MaxBytes, cancellationToken)
            ?? throw new IOException($"{path} exists but could not be read");
        return bytes.Length == 0 ? null : JsonSerializer.Deserialize<T>(bytes, Json);
    }

    private async Task WriteAsync<T>(string name, T value, CancellationToken cancellationToken)
    {
        await files.CreateFolderAsync(DataFolder, cancellationToken);
        var path = Path.Combine(DataFolder, name);
        if (!await files.WriteFileAsync(path, JsonSerializer.SerializeToUtf8Bytes(value, Json), overwrite: true, cancellationToken))
            throw new IOException($"Could not write {path}");
    }
}
