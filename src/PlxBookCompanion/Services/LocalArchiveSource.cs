using System.IO;
using System.IO.Compression;

namespace PlxBookCompanion.Services;

/// <summary>
/// Unpacks archives. Entries that point outside the target are refused, macOS resource
/// forks are skipped, and a single wrapping folder inside the archive is stripped so a book does not
/// end up nested twice.
/// </summary>
public class LocalArchiveSource : IArchiveSource
{
    public string DisplayName => "local disk";

    public Task<ArchiveResult> ExtractAsync(
        string absoluteArchivePath,
        string absoluteTargetParent,
        string folderName,
        IProgress<ArchiveProgress>? progress = null,
        CancellationToken cancellationToken = default)
        => Task.Run(() =>
        {
            var result = new ArchiveResult();

            try
            {
                if (!File.Exists(absoluteArchivePath))
                {
                    result.Error = "The archive does not exist";
                    return result;
                }

                if (!Directory.Exists(absoluteTargetParent))
                {
                    result.Error = "The target folder does not exist";
                    return result;
                }

                var targetPath = Path.Combine(absoluteTargetParent, SanitizeFolderName(folderName));
                result.TargetPath = targetPath;

                using var archive = ZipFile.OpenRead(absoluteArchivePath);
                var entries = archive.Entries.Where(e => !string.IsNullOrEmpty(e.Name)).ToList();
                if (entries.Count == 0)
                {
                    result.Error = "The archive holds no files";
                    return result;
                }

                var prefix = CommonTopFolder(entries.Select(e => e.FullName));

                Directory.CreateDirectory(targetPath);
                var targetFull = Path.GetFullPath(targetPath);
                var totalBytes = entries.Sum(e => e.Length);
                long written = 0;
                var extracted = 0;
                var skipped = 0;

                foreach (var entry in entries)
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    var relative = StripPrefix(entry.FullName, prefix);
                    if (string.IsNullOrWhiteSpace(relative) || IsJunk(relative))
                    {
                        skipped++;
                        continue;
                    }

                    var destination = Path.GetFullPath(Path.Combine(targetPath, relative.Replace('/', Path.DirectorySeparatorChar)));
                    if (!destination.StartsWith(targetFull + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                    {
                        Console.WriteLine($"[Archive] Refused '{entry.FullName}': it points outside the target folder");
                        skipped++;
                        continue;
                    }

                    var directory = Path.GetDirectoryName(destination);
                    if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);

                    progress?.Report(new ArchiveProgress
                    {
                        Stage = "Extracting",
                        CurrentFile = Path.GetFileName(destination),
                        BytesTransferred = written,
                        TotalBytes = totalBytes
                    });

                    entry.ExtractToFile(destination, overwrite: true);
                    written += entry.Length;
                    extracted++;
                }

                if (extracted == 0)
                {
                    result.Error = "Nothing in the archive could be extracted";
                    return result;
                }

                result.Success = true;
                result.Summary = $"{extracted} files extracted" + (skipped > 0 ? $", {skipped} entries skipped" : "");
                return result;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (InvalidDataException ex)
            {
                result.Error = $"The file is not a readable zip archive: {ex.Message}";
                return result;
            }
            catch (Exception ex)
            {
                result.Error = ex.Message;
                return result;
            }
        }, cancellationToken);

    // ------------------------------------------------------------------ helpers

    private static string SanitizeFolderName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        return string.Join("", name.Select(c => invalid.Contains(c) ? '_' : c)).Trim();
    }

    private static string? CommonTopFolder(IEnumerable<string> entryNames)
    {
        string? candidate = null;

        foreach (var name in entryNames)
        {
            var normalised = name.Replace('\\', '/');
            if (IsJunk(normalised)) continue;

            var slash = normalised.IndexOf('/');
            if (slash <= 0) return null;

            var top = normalised[..slash];
            if (candidate is null) candidate = top;
            else if (!string.Equals(candidate, top, StringComparison.Ordinal)) return null;
        }

        return candidate;
    }

    private static string StripPrefix(string entryName, string? prefix)
    {
        var normalised = entryName.Replace('\\', '/');
        return prefix is not null && normalised.StartsWith(prefix + "/", StringComparison.Ordinal)
            ? normalised[(prefix.Length + 1)..]
            : normalised;
    }

    private static bool IsJunk(string relativePath)
    {
        var parts = relativePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length == 0 || parts.Any(p => p is "__MACOSX" || p.StartsWith('.') || p.StartsWith('@'));
    }
}
