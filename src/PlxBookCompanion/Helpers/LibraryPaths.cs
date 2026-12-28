namespace PlxBookCompanion.Helpers;

/// <summary>
/// The same book has one path on the Plex server and another on this computer, and the two can be
/// written differently: "/data/audiobooks/English/A" on a NAS is "D:\Audiobooks\English\A" here.
/// Each path is read and written in the style of the root it belongs to.
/// </summary>
public static class LibraryPaths
{
    /// <summary>"D:\Books", "D:/Books" or "\\nas\books". In every other path a backslash is a letter.</summary>
    public static bool IsWindowsPath(string path) =>
        path.StartsWith(@"\\", StringComparison.Ordinal)
        || (path.Length >= 2 && path[1] == ':' && char.IsAsciiLetter(path[0]));

    /// <summary>
    /// The path moved from one root to another; null when it is not the first root or below it.
    /// Whole folder names are compared: "/data/audio" does not hold "/data/audiobooks/A".
    /// </summary>
    public static string? Rebase(string? path, string? fromRoot, string? toRoot)
    {
        if (string.IsNullOrEmpty(toRoot) || Relative(path, fromRoot) is not { } relative) return null;
        return Below(toRoot, relative);
    }

    /// <summary>The part below the root with "/" between the folders, "" for the root itself, null when outside it.</summary>
    public static string? Relative(string? path, string? root)
    {
        if (string.IsNullOrEmpty(path) || string.IsNullOrEmpty(root)) return null;
        var windows = IsWindowsPath(root);
        if (windows != IsWindowsPath(path)) return null;

        var full = windows ? path.Replace('\\', '/') : path;
        var start = Trim(windows ? root.Replace('\\', '/') : root);
        if (!full.StartsWith(start, StringComparison.OrdinalIgnoreCase)) return null;
        if (full.Length == start.Length) return "";
        return full[start.Length] == '/' ? full[(start.Length + 1)..].TrimEnd('/') : null;
    }

    /// <summary>The folder or file below the root, written as the root is. The relative part has "/" between folders.</summary>
    public static string Below(string root, string relative)
    {
        if (relative.Length == 0) return root;
        var separator = IsWindowsPath(root) ? '\\' : '/';
        return $"{Trim(root)}{separator}{(separator == '/' ? relative : relative.Replace('/', separator))}";
    }

    public static bool IsSameOrBelow(string? path, string? root) => Relative(path, root) is not null;

    /// <summary>The last folder's name, whichever system wrote the path.</summary>
    public static string LastFolder(string? path)
    {
        if (string.IsNullOrEmpty(path)) return "";
        var trimmed = Trim(path);
        var cut = IsWindowsPath(path) ? trimmed.LastIndexOfAny(['/', '\\']) : trimmed.LastIndexOf('/');
        return trimmed[(cut + 1)..];
    }

    private static string Trim(string path) => IsWindowsPath(path) ? path.TrimEnd('/', '\\') : path.TrimEnd('/');
}
