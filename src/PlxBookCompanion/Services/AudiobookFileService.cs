namespace PlxBookCompanion.Services;

/// <summary>
/// What the pages inject; the work itself is in <see cref="LocalAudiobookFileSource"/>.
/// </summary>
public class AudiobookFileService(LocalAudiobookFileSource local) : IAudiobookFileSource
{
    public string DisplayName => local.DisplayName;

    public bool ListingIncludesCounts => local.ListingIncludesCounts;

    public Task<bool> CanAccessAsync(string absolutePath, CancellationToken cancellationToken = default)
        => local.CanAccessAsync(absolutePath, cancellationToken);

    public Task<List<FileSystemEntry>?> ListAsync(string absolutePath, CancellationToken cancellationToken = default)
        => local.ListAsync(absolutePath, cancellationToken);

    public Task<(int Subfolders, int AudioFiles)> CountAsync(string absolutePath, CancellationToken cancellationToken = default)
        => local.CountAsync(absolutePath, cancellationToken);

    public Task<byte[]?> ReadFileBytesAsync(string absolutePath, long maxBytes, CancellationToken cancellationToken = default)
        => local.ReadFileBytesAsync(absolutePath, maxBytes, cancellationToken);

    public Task<bool> MoveFileAsync(string fromAbsolutePath, string toAbsolutePath, bool overwrite = false, CancellationToken cancellationToken = default)
        => local.MoveFileAsync(fromAbsolutePath, toAbsolutePath, overwrite, cancellationToken);

    public Task<bool> ExistsAsync(string absolutePath, CancellationToken cancellationToken = default)
        => local.ExistsAsync(absolutePath, cancellationToken);

    public Task<bool> WriteFileAsync(string absolutePath, byte[] bytes, bool overwrite = false, CancellationToken cancellationToken = default)
        => local.WriteFileAsync(absolutePath, bytes, overwrite, cancellationToken);

    public Task<bool> CopyFileAsync(string fromAbsolutePath, string toAbsolutePath, bool overwrite = false, CancellationToken cancellationToken = default)
        => local.CopyFileAsync(fromAbsolutePath, toAbsolutePath, overwrite, cancellationToken);

    public Task<bool> MoveFolderAsync(string fromAbsolutePath, string toAbsolutePath, CancellationToken cancellationToken = default)
        => local.MoveFolderAsync(fromAbsolutePath, toAbsolutePath, cancellationToken);

    public Task<bool> DeleteFolderIfEmptyAsync(string absolutePath, CancellationToken cancellationToken = default)
        => local.DeleteFolderIfEmptyAsync(absolutePath, cancellationToken);

    public Task<bool> CreateFolderAsync(string absolutePath, CancellationToken cancellationToken = default)
        => local.CreateFolderAsync(absolutePath, cancellationToken);

    public Task<bool> DeleteFolderAsync(string absolutePath, CancellationToken cancellationToken = default)
        => local.DeleteFolderAsync(absolutePath, cancellationToken);

    public Task<bool> DeleteFileAsync(string absolutePath, CancellationToken cancellationToken = default)
        => local.DeleteFileAsync(absolutePath, cancellationToken);

    public Task<List<FileLockHolder>> GetLockHoldersAsync(string absolutePath, CancellationToken cancellationToken = default)
        => local.GetLockHoldersAsync(absolutePath, cancellationToken);

    public Task<FolderContentsInfo> GetFolderContentsAsync(string absolutePath, CancellationToken cancellationToken = default)
        => local.GetFolderContentsAsync(absolutePath, cancellationToken);

    public Task<(int Moved, List<string> Errors)> MoveFilesToSubfoldersAsync(string absoluteFolder, Models.MediaFileType type, CancellationToken cancellationToken = default)
        => local.MoveFilesToSubfoldersAsync(absoluteFolder, type, cancellationToken);

    public Task<FlattenOutcome> FlattenAsync(string absoluteFolder, CancellationToken cancellationToken = default)
        => local.FlattenAsync(absoluteFolder, cancellationToken);
}
