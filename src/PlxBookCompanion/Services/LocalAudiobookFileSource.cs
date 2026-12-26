namespace PlxBookCompanion.Services;

/// <summary>
/// Reads the mounted folders directly. This is the behaviour the app has always had, lifted out of
/// PrepareAudiobook.ScanDirectory unchanged so the two modes are the same shape - the filters, the
/// deferred counts and the swallowed errors are all deliberate and stay.
/// </summary>
public class LocalAudiobookFileSource(SettingsService settingsService, FolderPickerService folderPicker) : IAudiobookFileSource
{
    /// <summary>What the browse pane treats as an audio file when counting. Matches the page's own list.</summary>
    private static readonly HashSet<string> AudioExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp3", ".m4a", ".m4b", ".flac", ".ogg", ".opus", ".wav", ".aac"
    };

    public string DisplayName => "local disk";

    // Each count is a separate directory read, and over a network share that is the slow part.
    // The pages fill them in afterwards, in the background.
    public bool ListingIncludesCounts => false;

    public Task<bool> CanAccessAsync(string absolutePath, CancellationToken cancellationToken = default)
        => Task.FromResult(folderPicker.CanAccessFolder(absolutePath));

    public Task<List<FileSystemEntry>?> ListAsync(string absolutePath, CancellationToken cancellationToken = default)
        => Task.Run(() => Scan(absolutePath), cancellationToken);

    private List<FileSystemEntry>? Scan(string path)
    {
        var result = new List<FileSystemEntry>();

        if (string.IsNullOrEmpty(path) || !Directory.Exists(path))
        {
            Console.WriteLine($"[FileSource] Directory does not exist: {path}");
            return result;
        }

        try
        {
            var readyFolder = settingsService.Settings.ReadyFolder;

            foreach (var dir in Directory.GetDirectories(path))
            {
                var folderName = Path.GetFileName(dir);

                // Skip the ReadyFolder if it's inside the current browse path
                if (!string.IsNullOrEmpty(readyFolder) && dir.Equals(readyFolder, StringComparison.OrdinalIgnoreCase))
                    continue;

                // Skip hidden folders and Synology metadata folders
                if (folderName.StartsWith(".") || folderName.StartsWith("@"))
                    continue;

                var dirInfo = new DirectoryInfo(dir);
                result.Add(new FileSystemEntry
                {
                    Name = folderName,
                    Path = dir,
                    IsDirectory = true,
                    SubfolderCount = -1,  // Will be loaded in background
                    AudioFileCount = -1,  // Will be loaded in background
                    ModifiedDate = dirInfo.LastWriteTime
                });
            }

            foreach (var file in Directory.GetFiles(path))
            {
                var fileName = Path.GetFileName(file);

                // Skip hidden files
                if (fileName.StartsWith("."))
                    continue;

                try
                {
                    var fileInfo = new FileInfo(file);
                    result.Add(new FileSystemEntry
                    {
                        Name = fileName,
                        Path = file,
                        IsDirectory = false,
                        FileSize = fileInfo.Length
                    });
                }
                catch
                {
                    // Skip files we can't read
                }
            }

            Console.WriteLine($"[FileSource] {path}: {result.Count} entries ({result.Count(e => e.IsDirectory)} folders, {result.Count(e => !e.IsDirectory)} files)");
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[FileSource] Error scanning directory: {ex.Message}");
        }

        return result;
    }

    public Task<(int Subfolders, int AudioFiles)> CountAsync(string absolutePath, CancellationToken cancellationToken = default)
        => Task.Run(() =>
        {
            var subfolders = 0;
            var audioFiles = 0;

            try
            {
                subfolders = Directory.GetDirectories(absolutePath)
                    .Count(d =>
                    {
                        var name = Path.GetFileName(d);
                        return !name.StartsWith(".") && !name.StartsWith("@");
                    });
            }
            catch { /* unreadable folder counts as zero, as it always has */ }

            try
            {
                audioFiles = Directory.GetFiles(absolutePath)
                    .Count(f => AudioExtensions.Contains(Path.GetExtension(f)));
            }
            catch { /* same */ }

            return (subfolders, audioFiles);
        }, cancellationToken);

    public Task<byte[]?> ReadFileBytesAsync(string absolutePath, long maxBytes, CancellationToken cancellationToken = default)
        => Task.Run<byte[]?>(async () =>
        {
            try
            {
                var info = new FileInfo(absolutePath);
                if (!info.Exists || info.Length > maxBytes) return null;
                return await File.ReadAllBytesAsync(absolutePath, cancellationToken);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[FileSource] Could not read {absolutePath}: {ex.Message}");
                return null;
            }
        }, cancellationToken);

    // ------------------------------------------------------------------ writing

    public Task<bool> MoveFileAsync(string fromAbsolutePath, string toAbsolutePath, bool overwrite = false, CancellationToken cancellationToken = default)
        => Task.Run(() =>
        {
            try
            {
                if (!File.Exists(fromAbsolutePath)) return false;
                if (!overwrite && File.Exists(toAbsolutePath)) return false;

                var directory = Path.GetDirectoryName(toAbsolutePath);
                if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);

                // A case-only rename is refused by a plain Move on APFS and SMB shares, so it goes
                // via a temporary name.
                var caseOnly = fromAbsolutePath != toAbsolutePath
                               && string.Equals(fromAbsolutePath, toAbsolutePath, StringComparison.OrdinalIgnoreCase);
                if (caseOnly)
                {
                    var temp = fromAbsolutePath + ".renaming";
                    File.Move(fromAbsolutePath, temp);
                    File.Move(temp, toAbsolutePath);
                }
                else
                {
                    File.Move(fromAbsolutePath, toAbsolutePath, overwrite);
                }

                return true;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[FileSource] Could not move {fromAbsolutePath}: {ex.Message}");
                return false;
            }
        }, cancellationToken);

    public Task<bool> ExistsAsync(string absolutePath, CancellationToken cancellationToken = default)
        => Task.FromResult(Directory.Exists(absolutePath) || File.Exists(absolutePath));

    public Task<bool> WriteFileAsync(string absolutePath, byte[] bytes, bool overwrite = false, CancellationToken cancellationToken = default)
        => Task.Run(async () =>
        {
            try
            {
                if (!overwrite && File.Exists(absolutePath)) return false;

                var directory = Path.GetDirectoryName(absolutePath);
                if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);

                await File.WriteAllBytesAsync(absolutePath, bytes, cancellationToken);
                return true;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[FileSource] Could not write {absolutePath}: {ex.Message}");
                return false;
            }
        }, cancellationToken);

    public Task<bool> CopyFileAsync(string fromAbsolutePath, string toAbsolutePath, bool overwrite = false, CancellationToken cancellationToken = default)
        => Task.Run(() =>
        {
            try
            {
                if (!File.Exists(fromAbsolutePath)) return false;
                if (!overwrite && File.Exists(toAbsolutePath)) return false;

                var directory = Path.GetDirectoryName(toAbsolutePath);
                if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);

                File.Copy(fromAbsolutePath, toAbsolutePath, overwrite);
                return true;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[FileSource] Could not copy {fromAbsolutePath}: {ex.Message}");
                return false;
            }
        }, cancellationToken);

    public Task<bool> MoveFolderAsync(string fromAbsolutePath, string toAbsolutePath, CancellationToken cancellationToken = default)
        => Task.Run(() =>
        {
            try
            {
                if (!Directory.Exists(fromAbsolutePath)) return false;
                if (Directory.Exists(toAbsolutePath) || File.Exists(toAbsolutePath)) return false;

                var parent = Path.GetDirectoryName(toAbsolutePath);
                if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);

                Directory.Move(fromAbsolutePath, toAbsolutePath);
                return true;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[FileSource] Could not move folder {fromAbsolutePath}: {ex.Message}");
                return false;
            }
        }, cancellationToken);

    public Task<bool> DeleteFolderIfEmptyAsync(string absolutePath, CancellationToken cancellationToken = default)
        => Task.Run(() =>
        {
            try
            {
                if (!Directory.Exists(absolutePath)) return false;

                // Hidden leftovers do not count as contents, as they never have.
                var hasVisible = Directory.EnumerateFileSystemEntries(absolutePath)
                    .Any(e => !Path.GetFileName(e).StartsWith('.'));
                if (hasVisible) return false;

                Directory.Delete(absolutePath, recursive: true);
                return true;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[FileSource] Could not remove empty folder {absolutePath}: {ex.Message}");
                return false;
            }
        }, cancellationToken);

    public Task<bool> CreateFolderAsync(string absolutePath, CancellationToken cancellationToken = default)
        => Task.Run(() =>
        {
            try { Directory.CreateDirectory(absolutePath); return true; }
            catch (Exception ex) { Console.WriteLine($"[FileSource] Could not create {absolutePath}: {ex.Message}"); return false; }
        }, cancellationToken);

    public Task<bool> DeleteFolderAsync(string absolutePath, CancellationToken cancellationToken = default)
        => Task.Run(() =>
        {
            try { Directory.Delete(absolutePath, recursive: true); return true; }
            catch (Exception ex) { Console.WriteLine($"[FileSource] Could not delete {absolutePath}: {ex.Message}"); return false; }
        }, cancellationToken);

    public Task<bool> DeleteFileAsync(string absolutePath, CancellationToken cancellationToken = default)
        => Task.Run(() =>
        {
            try { File.Delete(absolutePath); return true; }
            catch (Exception ex) { Console.WriteLine($"[FileSource] Could not delete {absolutePath}: {ex.Message}"); return false; }
        }, cancellationToken);

    public Task<List<FileLockHolder>> GetLockHoldersAsync(string absolutePath, CancellationToken cancellationToken = default)
        => FileLockInspector.WhoHoldsAsync(absolutePath);

    public Task<FolderContentsInfo> GetFolderContentsAsync(string absolutePath, CancellationToken cancellationToken = default)
        => Task.Run(() =>
        {
            var contents = new FolderContentsInfo();
            try
            {
                contents.Folders = Directory.GetDirectories(absolutePath).Select(Path.GetFileName).Select(n => n!).ToList();
                contents.Files = Directory.GetFiles(absolutePath).Select(Path.GetFileName).Select(n => n!).ToList();
                contents.TotalFileCount = CountFilesRecursive(absolutePath);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[FileSource] Could not read {absolutePath}: {ex.Message}");
            }
            return contents;
        }, cancellationToken);

    private static int CountFilesRecursive(string path)
    {
        try
        {
            var count = Directory.GetFiles(path).Length;
            foreach (var dir in Directory.GetDirectories(path))
                count += CountFilesRecursive(dir);
            return count;
        }
        catch
        {
            return 0;
        }
    }

    public Task<(int Moved, List<string> Errors)> MoveFilesToSubfoldersAsync(string absoluteFolder, Models.MediaFileType type, CancellationToken cancellationToken = default)
        => Task.Run(() =>
        {
            var moved = 0;
            var errors = new List<string>();

            if (!Directory.Exists(absoluteFolder))
            {
                errors.Add("Folder does not exist");
                return (moved, errors);
            }

            foreach (var filePath in Directory.GetFiles(absoluteFolder).OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase))
            {
                var fileName = Path.GetFileName(filePath);
                if (fileName.StartsWith('.')) continue;
                if (!Models.MediaFileTypes.Matches(type, fileName)) continue;

                try
                {
                    var newFolderPath = Path.Combine(absoluteFolder, Path.GetFileNameWithoutExtension(fileName));
                    Directory.CreateDirectory(newFolderPath);

                    var newFilePath = Path.Combine(newFolderPath, fileName);
                    if (File.Exists(newFilePath))
                    {
                        errors.Add($"{fileName}: File already exists in target folder");
                        continue;
                    }

                    File.Move(filePath, newFilePath);
                    moved++;
                }
                catch (Exception ex)
                {
                    errors.Add($"{fileName}: {ex.Message}");
                }
            }

            return (moved, errors);
        }, cancellationToken);

    public Task<FlattenOutcome> FlattenAsync(string absoluteFolder, CancellationToken cancellationToken = default)
        => Task.Run(() =>
        {
            var result = new FlattenOutcome();

            if (!Directory.Exists(absoluteFolder))
            {
                result.Error = "Folder does not exist";
                return result;
            }

            // Audio and images move; anything else stays. The subfolder's alphabetical position
            // becomes the disc number, which is what makes a flattened multi-CD book play in order.
            var audio = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
                { ".mp3", ".m4a", ".m4b", ".flac", ".ogg", ".wav", ".aac", ".wma", ".opus", ".ape", ".alac" };
            var images = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
                { ".jpg", ".jpeg", ".png", ".gif", ".bmp", ".webp" };

            try
            {
                uint discNumber = 0;
                foreach (var subdir in Directory.GetDirectories(absoluteFolder).OrderBy(d => d, StringComparer.Ordinal))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    discNumber++;
                    var subdirName = Path.GetFileName(subdir);

                    foreach (var file in Directory.GetFiles(subdir))
                    {
                        var fileName = Path.GetFileName(file);
                        var extension = Path.GetExtension(file);
                        if (!audio.Contains(extension) && !images.Contains(extension)) continue;

                        var newFileName = $"{subdirName} - {fileName}";
                        var targetPath = Path.Combine(absoluteFolder, newFileName);

                        if (File.Exists(targetPath))
                        {
                            var stem = Path.GetFileNameWithoutExtension(newFileName);
                            var counter = 1;
                            while (File.Exists(targetPath))
                            {
                                targetPath = Path.Combine(absoluteFolder, $"{stem} ({counter}){extension}");
                                counter++;
                            }
                        }

                        File.Move(file, targetPath);
                        result.MovedFiles++;

                        if (audio.Contains(extension))
                        {
                            try
                            {
                                using var tagFile = TagLib.File.Create(targetPath);
                                tagFile.Tag.Disc = discNumber;
                                tagFile.Save();
                            }
                            catch (Exception ex)
                            {
                                Console.WriteLine($"[Flatten] Could not set disc tag for {Path.GetFileName(targetPath)}: {ex.Message}");
                            }
                        }
                    }

                    if (Directory.GetFiles(subdir).Length == 0 && Directory.GetDirectories(subdir).Length == 0)
                    {
                        Directory.Delete(subdir);
                        result.DeletedSubfolders++;
                    }
                    else
                    {
                        result.KeptSubfolders.Add(subdir);
                    }
                }

                result.Success = true;
            }
            catch (Exception ex)
            {
                result.Error = ex.Message;
            }

            return result;
        }, cancellationToken);
}
